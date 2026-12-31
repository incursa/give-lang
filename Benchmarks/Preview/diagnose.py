"""Isolate the UTS branching rule and scale Dense without changing the captured executables."""
import argparse
from datetime import datetime, timezone
from functools import lru_cache
import gzip
from hashlib import sha256
import importlib.util
import json
import os
from pathlib import Path
import random
import shutil
from statistics import median
import struct
import subprocess
from time import perf_counter_ns

from resources import observe, require

HERE = Path(__file__).resolve().parent
TREES = {"T1": "4130071 3305118 10 1b0607dd20722ac1", "T3": "4112897 3599034 1572 30cc16e1abec82e3"}
COUNTS = (1, 65536, 4194304)
ENV = dict(LC_ALL="C", DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0", FCLONES_VERIFY_TRACE="0")
SOURCES = ["ScoreMore/" + name for name in ("UTS.csproj", "Common.props", "UTS.cs", "Deployment.cs", "publish.sh")]
SOURCES.extend(["UTS/Tree.cs", "UTS/Search.cs", "Native/run.py"])


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def build(source, scratch):
    for file in SOURCES:
        src, dst = source / "Benchmarks" / file, scratch / "Benchmarks" / file
        require(digest(src) == digest(HERE.parent / file), "Unexpected source " + file)
        dst.parent.mkdir(exist_ok=True, parents=True)
        shutil.copyfile(src, dst)
    host = scratch / "Benchmarks/ScoreMore/UTS.cs"
    text = host.read_text()
    require(text.count("Engine.MonadCil") == 1, "Expected one branching policy")
    host.write_text(text.replace("Engine.MonadCil", "Engine.CSharp"))
    shutil.copytree(source / "tmp/native-aot-packages", scratch / "tmp/native-aot-packages")
    library = source / "tmp/uts-build/bin/UTS/release"
    for filename in ("UtsRules.dll", "Monad.Runtime.dll"):
        require(digest(library / filename) == digest(source / "tmp/more/UTS-jit" / filename), "Wrong UTS build")
    subprocess.run(["sh", "Benchmarks/ScoreMore/publish.sh", "UTS", library],
                   cwd=scratch, check=True, env=os.environ | {"NuGetAudit": "false"})


@lru_cache(maxsize=1)
def dense():
    """Use the original independent Python oracle once per unique row."""
    spec = importlib.util.spec_from_file_location("native", HERE.parent / "Native/run.py")
    native = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(native)
    rng = random.Random(152026)
    data = b"".join(struct.pack("<II", rng.getrandbits(32), rng.getrandbits(32)) for _ in range(65536))
    require(sha256(data).hexdigest() == "422d06f2c2049d6fd9c388aa8e7f5cd7b4c79368b6b42a92e40cc4e1bcac34d4",
            "Changed Dense input")
    results = [native.dense(*args) for args in struct.iter_unpack("<II", data)]
    expected = {}
    value = 2166136261
    for i in range(1, COUNTS[-1] + 1):
        value = (value ^ results[(i-1) % len(results)]) * 16777619 & 0xffffffff
        if i in COUNTS:
            expected[str(i)] = {"rows": i, "digest": value}
    require(expected["65536"]["digest"] == 4105621761, "Changed Dense oracle")
    return data, expected


def order(seed):
    rng = random.Random(seed)
    cases = [(tree, arm) for tree in TREES for arm in ("jit", "cs-jit", "aot", "cs-aot")]
    cases.extend((str(n), arm) for n in COUNTS for arm in ("ref", "jit", "aot"))
    for block in range(-1, 9):
        rng.shuffle(cases)
        for case, arm in cases:
            yield block, case, arm


def measure(arm, scratch, label):
    source = arm / "lab/ScoreMore"
    old, new = source / "tmp/more", scratch / "tmp/more"
    meta = json.loads((arm / "campaign.json").read_bytes())
    build(source, scratch)
    files = {}
    for n in COUNTS:
        p = scratch / (str(n) + ".bin")
        p.write_bytes((dense()[0] * max(1, n // 65536))[:n*8])
        files[str(n)] = p
    require(files["65536"].read_bytes() == (old / "dense/records.bin").read_bytes(), "Different Dense fixture")
    binaries = {"dense-ref": old / "dense/native"}
    for engine in ("jit", "aot"):
        binaries["dense-" + engine] = old / ("Dense-" + engine) / "Dense"
        binaries["uts-" + engine] = old / ("UTS-" + engine) / "UTS"
        binaries["uts-cs-" + engine] = new / ("UTS-" + engine) / "UTS"
    inputs = json.loads((old / "verified.json").read_bytes())["inputs"]
    originals = {k: v for k, v in inputs.items() if k.startswith(("tmp/more/Dense-jit/", "tmp/more/UTS-jit/"))}

    def pins():
        require({k: digest(source / k) for k in originals} == originals, "JIT assemblies changed")
        return {k: digest(p) for k, p in binaries.items()} | {"control-dll": digest(new / "UTS-jit/UTS.dll")}
    seed = 426 if label == "preview-a" else 427
    result = dict(schema="give.preview.attribution.v1", revision=meta["revision"], archive=meta["archive"],
                  arm=label, env=ENV, seed=seed, files=pins(), assemblies=originals,
                  sources={f: digest(HERE.parent / f) for f in SOURCES},
                  started=datetime.now(timezone.utc).isoformat(), samples=[])
    for block, case, engine in order(seed):
        if case in TREES:
            cmd = [binaries["uts-" + engine], engine.removeprefix("cs-"), case]
        else:
            args = ["batch", "cpp"] if engine == "ref" else [engine]
            cmd = [binaries["dense-" + engine], *args, files[case]]
        with observe() as usage:
            before = perf_counter_ns()
            proc = subprocess.run(cmd, check=True, capture_output=True, env=os.environ | ENV, timeout=60)
            ns = perf_counter_ns() - before
        require(not proc.stderr, "Unexpected diagnostic")
        row = dict(block=block, case=case, engine=engine, ns=ns, result=proc.stdout.decode().strip(), **usage[0])
        validate(row)
        result["samples"].append(row)
    result["finished"] = datetime.now(timezone.utc).isoformat()
    require(result["files"] == pins(), "Deployment changed")
    return result


def validate(row):
    case, value = row["case"], row["result"]
    expected = TREES[case] == value if case in TREES else dense()[1][case] == json.loads(value)
    require(expected and all(row[k] > 0 for k in ("ns", "cpuMs", "peakBytes")), "Wrong answer or timer")


def check(doc, evidence):
    name = doc["arm"]
    require(name in ("preview-a", "preview-b") and doc["schema"] == "give.preview.attribution.v1" and
            doc["env"] == ENV and doc["seed"] == (426 if name == "preview-a" else 427), "Different controls")
    original = json.loads(gzip.decompress((evidence / "launches" / (name + ".json.gz")).read_bytes()))
    require(doc["revision"] == original["revision"] and doc["archive"] == original["archive"] and
            doc["sources"] == {f: digest(HERE.parent / f) for f in SOURCES}, "Unrelated attribution")
    inputs = original["files"]["ScoreMore/tmp/more/verified.json"]["inputs"]
    require(doc["assemblies"] == {k: v for k, v in inputs.items()
                                  if k.startswith(("tmp/more/Dense-jit/", "tmp/more/UTS-jit/"))}
            and len(doc["assemblies"]) >= 6 and doc["files"]["control-dll"] != inputs["tmp/more/UTS-jit/UTS.dll"],
            "Missing or mismatched managed assemblies")
    for key, source in (("uts", "T1"), ("uts", "T3"), ("dense", "dense-65536")):
        data = original["files"][f"ScoreMore/tmp/more/{source}.json"]
        for engine in (("ref", "jit", "aot") if key == "dense" else ("jit", "aot")):
            require(doc["files"][key + "-" + engine] == data["files"][engine], "Different captured executable")
    samples = {}
    for key, row in zip(order(doc["seed"]), doc["samples"], strict=True):
        require(key == (row["block"], row["case"], row["engine"]), "Unexpected arm or position")
        validate(row)
        if row["block"] >= 0:
            samples.setdefault(row["case"], {}).setdefault(row["engine"], []).append(row["ns"] / 1e6)
    return {case: {arm: round(median(values), 4) for arm, values in groups.items()} for case, groups in samples.items()}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("arm", choices=["preview-a", "preview-b"])
    cli.add_argument("work", type=Path, help="The original unmodified campaign directory for this arm")
    cli.add_argument("scratch", type=Path, help="A new directory for the C# control and inputs")
    cli.add_argument("evidence", type=Path, help="Directory containing launches/")
    args = cli.parse_args()
    args.scratch.mkdir(parents=True)
    capture = measure(args.work.resolve(), args.scratch.resolve(), args.arm)
    print(check(capture, args.evidence))
    output = args.evidence / ("diagnosis-" + args.arm + ".json.gz")
    with output.open("xb") as dest:
        dest.write(gzip.compress(json.dumps(capture, allow_nan=False).encode(), mtime=0))
