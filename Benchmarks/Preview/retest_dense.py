"""Compare a later integer emitter with the captured Preview on the same Dense plan."""
import argparse
from datetime import datetime, timezone
import gzip
from hashlib import sha256
import json
import os
from pathlib import Path
import random
import re
import shutil
from statistics import median
import subprocess
from time import perf_counter_ns

from capture import revision
from diagnose import COUNTS, ENV, HERE, dense, digest, validate
from extras import verify
from resources import observe, require

RULE = "NativeRules.dll"
RUNTIME = "Monad.Runtime.dll"
AOT_INPUT = "build-Dense-aot/bin/Dense/release_osx-arm64/"
SOURCE = ["ScoreMore/" + name for name in ("Dense.cs", "Dense.csproj", "Common.props", "Deployment.cs", "publish.sh")]
SOURCE.extend(["Native/Rules.msf", "Native/Rules.msproj.json", "Native/run.py"])
SEEDS = {"preview-a": 731, "preview-b": 732}
ENGINES = ("ref", "old-jit", "old-aot", "new-jit", "new-aot")


def order(seed):
    rng = random.Random(seed)
    cases = [(str(n), arm) for n in COUNTS for arm in ENGINES]
    for block in range(-1, 9):
        rng.shuffle(cases)
        for case, arm in cases:
            yield block, case, arm


def read_api(rules):
    api = json.loads((rules / "api.json").read_bytes())
    require(api.pop("assemblySha256").lower() == digest(rules / RULE) and
            api["runtimeSha256"].lower() == digest(rules / RUNTIME), "Manifest differs from deployment")
    return api


def build(archive, source, root):
    subprocess.run(["tar", "-xf", archive], check=True, cwd=root)
    verify(root, archive)
    old, new = source / "tmp/more", root / "tmp/more"
    for name in SOURCE:
        require(digest(root / "Benchmarks" / name) == digest(source / "Benchmarks" / name) ==
                digest(HERE.parent / name), "Different workload " + name)
    shutil.copytree(source / "tmp/native-aot-packages", root / "tmp/native-aot-packages")
    tmp, artifacts = root / "tmp", new / "dense/artifacts"
    # Match ScoreMore's build environment, including its Roslyn server policy.
    env = os.environ | dict(TMPDIR=str(tmp) + "/", DOTNET_CLI_HOME=str(tmp / "cli"),
                            NUGET_PACKAGES=str(tmp / "native-aot-packages"), DOTNET_PROCESSOR_COUNT="2",
                            DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
                            DOTNET_NOLOGO="true", NuGetAudit="false", PYTHONDONTWRITEBYTECODE="1",
                            MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false")
    subprocess.run(["dotnet", "build", "Experiments/Library", "-c", "Release", "-m:1",
                    "--artifacts-path", artifacts], cwd=root, check=True, env=env)
    tool = ["dotnet", artifacts / "bin/Library/release/Monad.Library.dll"]
    manifest = "Benchmarks/Native/Rules.msproj.json"
    rules = new / "dense/rules"
    rules.parent.mkdir(parents=True, exist_ok=True)
    plan = subprocess.check_output([*tool, "plan", manifest], cwd=root, env=env)
    require(plan == (old / "dense/plan.json").read_bytes(), "Computation plan changed")
    (new / "dense/plan.json").write_bytes(plan)
    subprocess.run([*tool, "build", manifest, rules], cwd=root, check=True, env=env)
    require(read_api(rules) == read_api(old / "dense/rules"), "API, runtime or effects changed")
    subprocess.run(["sh", "Benchmarks/ScoreMore/publish.sh", "Dense", rules], cwd=root, check=True, env=env)
    # Use the captured JIT host byte for byte, including framework binaries.
    # Replace exactly one DLL. The AOT image necessarily requires a relink.
    shutil.copytree(old / "Dense-jit", new / "jit")
    shutil.copyfile(rules / RULE, new / "jit" / RULE)
    require({p.name for p in (new / "jit").iterdir()} == {p.name for p in (old / "Dense-jit").iterdir()},
            "Different installed files")
    for path in (new / "jit").iterdir():
        if path.name != RULE and path.is_file():
            require(digest(path) == digest(old / "Dense-jit" / path.name), "Different JIT host")
    verify(root, archive)


def fingerprints(old, new):
    keys = ["Dense-jit/" + k for k in ("Dense", "Dense.dll", RULE, RUNTIME, "libclrjit.dylib", "libcoreclr.dylib")]
    keys.extend(AOT_INPUT + name for name in ("Dense.dll", RULE, RUNTIME))
    keys.extend(["Dense-aot/Dense", "dense/plan.json", "dense/rules/api.json", "dense/rules/" + RULE,
                 "dense/rules/" + RUNTIME])
    return dict(old={k: digest(old / k) for k in keys + ["dense/native"]},
                new={k: digest(new / k.replace("Dense-jit/", "jit/")) for k in keys},
                bytes={k: (p / "dense/rules" / RULE).stat().st_size for k, p in (("old", old), ("new", new))})


def launch(block, case, engine, command):
    with observe() as usage:
        start = perf_counter_ns()
        proc = subprocess.run(command, env=os.environ | ENV, capture_output=True, check=True, timeout=60)
        ns = perf_counter_ns() - start
    require(not proc.stderr, "Unexpected diagnostic")
    row = dict(block=block, case=case, engine=engine, ns=ns, result=proc.stdout.decode().strip(), **usage[0])
    validate(row)
    return row


def measure(arm, archive, work, root):
    source = work / "lab/ScoreMore"
    old, new = source / "tmp/more", root / "tmp/more"
    meta = json.loads((work / "campaign.json").read_bytes())
    build(archive, source, root)
    files = {}
    for n in COUNTS:
        path = root / "tmp" / (str(n) + ".bin")
        path.write_bytes((dense()[0] * max(1, n // 65536))[:n * 8])
        files[str(n)] = path
    require(files["65536"].read_bytes() == (old / "dense/records.bin").read_bytes(), "Different Dense fixture")
    commands = {"ref": [old / "dense/native", "batch", "cpp"],
                "old-jit": [old / "Dense-jit/Dense", "jit"], "new-jit": [new / "jit/Dense", "jit"],
                "old-aot": [old / "Dense-aot/Dense", "aot"], "new-aot": [new / "Dense-aot/Dense", "aot"]}
    result = dict(schema="give.preview.dense.v1", arm=arm, env=ENV, seed=SEEDS[arm], revision=revision(archive),
                  archive=digest(archive), original=meta["revision"], originalArchive=meta["archive"],
                  sources={k: digest(HERE.parent / k) for k in SOURCE}, files=fingerprints(old, new),
                  fixtures={k: digest(p) for k, p in files.items()},
                  started=datetime.now(timezone.utc).isoformat(), samples=[])
    for block, case, engine in order(SEEDS[arm]):
        result["samples"].append(launch(block, case, engine, [*commands[engine], files[case]]))
    result["finished"] = datetime.now(timezone.utc).isoformat()
    require(fingerprints(old, new) == result["files"] and {k: digest(p) for k, p in files.items()} ==
            result["fixtures"], "Inputs changed during measurement")
    return result


def check(doc, evidence):
    arm = doc["arm"]
    require(arm in SEEDS and doc["schema"] == "give.preview.dense.v1" and doc["env"] == ENV and
            doc["seed"] == SEEDS[arm], "Different timing policy")
    original = json.loads(gzip.decompress((evidence / "launches" / (arm + ".json.gz")).read_bytes()))
    require(doc["original"] == original["revision"] and doc["originalArchive"] == original["archive"] and
            doc["revision"] != doc["original"] and re.fullmatch("[0-9a-f]{40}", doc["revision"]) and
            re.fullmatch("[0-9a-f]{64}", doc["archive"]), "Different revision or archive")
    require(doc["sources"] == {k: digest(HERE.parent / k) for k in SOURCE}, "Different source")
    require(doc["fixtures"] == {str(n): sha256((dense()[0] * max(1, n // 65536))[:n*8]).hexdigest()
                                for n in COUNTS}, "Different records")
    pins = original["files"]["ScoreMore/tmp/more/verified.json"]["inputs"]
    old, new = doc["files"]["old"], doc["files"]["new"]
    require(set(old) == set(new) | {"dense/native"} and len(new) == 14 and
            all(pins["tmp/more/" + k] == v for k, v in old.items()), "Different original")
    for key in ("dense/plan.json", "Dense-jit/Dense", "Dense-jit/Dense.dll", "Dense-jit/libclrjit.dylib",
                "Dense-jit/libcoreclr.dylib", "Dense-jit/" + RUNTIME):
        require(new[key] == old[key], "Different plan or JIT host")
    for files in (old, new):
        for name in (RULE, RUNTIME):
            require(files["Dense-jit/" + name] == files[AOT_INPUT + name] == files["dense/rules/" + name],
                    "JIT and AOT used different assemblies")
    require(new["Dense-jit/" + RULE] != old["Dense-jit/" + RULE] and
            new["Dense-aot/Dense"] != old["Dense-aot/Dense"], "No code change")
    times = {}
    for key, row in zip(order(doc["seed"]), doc["samples"], strict=True):
        require(key == (row["block"], row["case"], row["engine"]), "Different run order")
        validate(row)
        if row["block"] >= 0:
            times.setdefault(row["case"], {}).setdefault(row["engine"], []).append(row["ns"] / 1e6)
    return {case: {arm: round(median(v), 4) for arm, v in groups.items()} for case, groups in times.items()}


def pairs(arm):
    # Exclude four complete pairs, then balance first position exactly.
    order = ("old-aot", "new-aot") if arm == "preview-a" else ("new-aot", "old-aot")
    for block in range(-4, 100):
        for engine in (order if block % 2 == 0 else reversed(order)):
            yield block, engine


def startup(doc, work, root):
    old, new = work / "lab/ScoreMore/tmp/more", root / "tmp/more"
    paths = {"old-aot": old / "Dense-aot/Dense", "new-aot": new / "Dense-aot/Dense"}
    data = root / "tmp/1.bin"

    def inputs():
        require(fingerprints(old, new) == doc["files"] and digest(data) == doc["fixtures"]["1"],
                "Changed Dense deployment or one-pair input")

    inputs()
    arm = doc["arm"]
    result = dict(schema="give.preview.dense-startup.v1", arm=arm, env=ENV,
                  binaries={k: digest(p) for k, p in paths.items()}, input=digest(data),
                  started=datetime.now(timezone.utc).isoformat())
    result["samples"] = [launch(block, "1", engine, [paths[engine], "aot", data]) for block, engine in pairs(arm)]
    result["finished"] = datetime.now(timezone.utc).isoformat()
    inputs()
    return result


def check_startup(doc, original):
    arm = original["arm"]
    binaries = {k + "-aot": original["files"][k]["Dense-aot/Dense"] for k in ("old", "new")}
    times = {engine: [] for engine in binaries}
    require(doc["schema"] == "give.preview.dense-startup.v1" and doc["arm"] == arm and doc["env"] == ENV and
            doc["input"] == original["fixtures"]["1"] and doc["binaries"] == binaries and
            datetime.fromisoformat(original["finished"]) < datetime.fromisoformat(doc["started"])
            < datetime.fromisoformat(doc["finished"]), "Unrelated Dense startup evidence")
    for key, row in zip(pairs(arm), doc["samples"], strict=True):
        require(key == (row["block"], row["engine"]) and row["case"] == "1", "Different startup order or length")
        validate(row)
        if row["block"] >= 0:
            times[row["engine"]].append(row["ns"] / 1e6)
    return {engine: median(values) for engine, values in times.items()}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("arm", choices=SEEDS)
    cli.add_argument("archive", type=Path, help="Trusted local git archive for the later revision")
    cli.add_argument("work", type=Path, help="Original campaign for this arm")
    cli.add_argument("scratch", type=Path, help="New directory or original Dense build with --startup")
    cli.add_argument("--startup", action="store_true", help="Repeat one-pair Native AOT on the retained binaries")
    cli.add_argument("evidence", type=Path)
    args = cli.parse_args()
    import fcntl
    with (args.work.resolve().parent / "measure.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        if args.startup:
            original = json.loads(gzip.decompress((args.evidence / ("dense-" + args.arm + ".json.gz")).read_bytes()))
            check(original, args.evidence)
            require(original["arm"] == args.arm and original["archive"] == digest(args.archive), "Wrong repeat")
            capture = startup(original, args.work.resolve(), args.scratch.resolve())
            print(args.arm, "one-pair AOT, ms", check_startup(capture, original))
        else:
            args.scratch.mkdir(parents=True)
            capture = measure(args.arm, args.archive.resolve(), args.work.resolve(), args.scratch.resolve())
            print(capture["revision"], capture["files"]["bytes"], check(capture, args.evidence))
    prefix = "startup-" if args.startup else "dense-"
    path = args.evidence / (prefix + args.arm + ".json.gz")
    with path.open("xb") as stream:
        stream.write(gzip.compress(json.dumps(capture, allow_nan=False).encode(), mtime=0))
