"""Capture or replay the R35 matched process matrix in an isolated, clean archive."""
import argparse
import json
import os
from pathlib import Path
import platform
import shutil
import statistics
import subprocess
import sys
import tarfile

import cases
import lab
from lab import HERE, ROOT, TMP, WORK, REVISION, ARMS, require, sha, save, uts

CARD = TMP / "more.json"
CHECKS = WORK / "verified.json"
PACKAGES = HERE.parent / "ScoreCapture/packages.json"
LIBRARIES = {
    "UTS": (TMP / "uts-build/bin/UTS/release", "UtsRules", TMP / "uts-build/obj/UTS/release/MonadSharp/UTS.csproj/compiled"),
    "Files": (TMP / "fclones/app", "DuplicateRules", TMP / "fclones/build/obj/Fclones/release/MonadSharp/Fclones.csproj/compiled"),
    "Dense": (WORK / "dense/rules", "NativeRules", WORK / "dense/rules"),
}


def source(archive):
    checked = set()
    with tarfile.open(archive) as tar:
        require(tar.pax_headers.get("comment") == REVISION, "wrong source revision")
        for item in tar:
            if not item.isfile():
                continue
            target = (ROOT / item.name).resolve()
            require(target.is_relative_to(ROOT) and target.read_bytes() == tar.extractfile(item).read(),
                    "source changed " + item.name)
            checked.add(item.name)
    require({"Benchmarks/UTS/Tree.cs", "Benchmarks/Fclones/Bucket.cs", "Benchmarks/Native/direct.cpp",
             "Benchmarks/ScoreCapture/packages.json"} <= checked, "missing source files")
    return dict(revision=REVISION, archive_sha256=sha(archive), files_checked=len(checked))


def packages():
    cache = TMP / "native-aot-packages"
    expected = json.loads(PACKAGES.read_bytes())
    actual = {f.name: sha(f) for f in cache.glob("*/10.0.16/*.nupkg")}
    require(actual == expected, "different .NET package cache")
    return actual


def stage(cache):
    require(not WORK.exists() and not CARD.exists(), "use a fresh archive")
    WORK.mkdir(parents=True)
    for name in ("native-aot-packages", "uts-benchmark-code.zip", "fclones-reference/build.json",
                 "fclones-reference/target/release/fclones"):
        src, dst = cache / name, TMP / name
        require(src.exists() and not dst.exists(), f"expected a clean destination and a cached {name}")
        dst.parent.mkdir(parents=True, exist_ok=True)
        (shutil.copytree if src.is_dir() else shutil.copy2)(src, dst)
    packages()
    cases.check_files()
    require(sha(TMP / "uts-benchmark-code.zip") == uts.SHA256, "UTS archive digest")


def build():
    os.environ.update(TMPDIR=str(TMP) + "/", DOTNET_CLI_HOME=str(TMP / "cli"),
                      NUGET_PACKAGES=str(TMP / "native-aot-packages"), DOTNET_PROCESSOR_COUNT="2",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
                      DOTNET_NOLOGO="true", NuGetAudit="false", PYTHONDONTWRITEBYTECODE="1",
                      MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false")
    (WORK / "uts-path").write_text(str(uts.build()))
    subprocess.run(["sh", "Benchmarks/Fclones/run.sh", "build"], check=True)
    subprocess.run([sys.executable, "-B", HERE / "bucket.py"], check=True)
    dense = WORK / "dense"
    dense.mkdir()
    cases.native.build(dense)
    _, oracle = cases.native.records(dense)
    require(oracle == dict(rows=65536, digest=4105621761), "dense work drift")
    for name, (lib, _, _) in LIBRARIES.items():
        subprocess.run(["sh", HERE / "publish.sh", name, lib], check=True)
    artifacts()


def artifacts():
    paths = [p for p in HERE.iterdir() if p.suffix in (".cs", ".csproj", ".props", ".py", ".sh")]
    paths += [WORK / "Bucket.cs", WORK / "dense/plan.json", WORK / "dense/plan.ll", WORK / "dense/native",
              WORK / "uts-path", Path((WORK / "uts-path").read_text()), TMP / "uts-benchmark-code.zip",
              cases.files.WORK / "build.json", cases.files.WORK / "target/release/fclones"]
    source_bucket = (HERE.parent / "Fclones/Bucket.cs").read_text()
    omitted = "return VerifyTrace ? MapPlan.Read(Encoding.UTF8.GetBytes(plan.Write())) : plan;"
    require(source_bucket.count(omitted) == 1 and source_bucket.replace(omitted, "return plan;") ==
            (WORK / "Bucket.cs").read_text(), "unexpected fclones adapter")
    for name, (library, rules, generated) in LIBRARIES.items():
        api = generated / "api.json"
        meta = json.loads(api.read_bytes())
        require(meta["assembly"] == rules, "wrong generated API")
        paths.append(api)
        jit, aot = WORK / f"{name}-jit", WORK / f"{name}-aot"
        il = WORK / f"build-{name}-aot/bin/{name}/release_osx-arm64"
        paths.extend([jit / name, aot / name, jit / (name + ".dll"), il / (name + ".dll"),
                      jit / "libclrjit.dylib", jit / "libcoreclr.dylib"])
        hashes = {rules: meta["assemblySha256"].lower(), "Monad.Runtime": meta["runtimeSha256"].lower()}
        if name == "Files":
            for dep in ("Monad.Computation", "Monad.MapExecution"):
                hashes[dep] = sha(library / (dep + ".dll"))
        for dep, expected in hashes.items():
            copies = [folder / (dep + ".dll") for folder in (library, jit, il)]
            require(all(sha(copy) == expected for copy in copies), "mismatched inputs " + dep)
            paths.extend(copies)
    return {str(path.relative_to(ROOT)): sha(path) for path in sorted(paths)}


def matrix(prepare):
    yield lab.tree("T1")
    yield lab.tree("T3")
    yield cases.discovery("small", prepare)
    yield cases.dense()
    for scale in ("mixed", "medium"):
        yield cases.discovery(scale, prepare)


def stats(v):
    med = statistics.median(v)
    cv = statistics.stdev(v) / statistics.mean(v)
    return dict(n=len(v), median=med, min=min(v), max=max(v), cv=cv,
                variable=cv > .10 or max(v)-min(v) > .25 * med)


def verify(archive):
    doc = json.loads(CARD.read_bytes())
    model = subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
    require(doc["schema"] == "give.more.v1" and doc["revision"] == REVISION and doc["cpu"] == model
            and doc["runtime"] == "10.0.16", "incorrect card metadata")
    raw = [WORK / (scale + "-probe.json") for scale in cases.SCALES]
    summary = {}
    for (spec, validate), row in zip(matrix(False), doc["rows"], strict=True):
        path = WORK / (spec["case"] + ".json")
        raw.append(path)
        replay = lab.replay(json.loads(path.read_bytes()), spec, validate)
        require(row == replay, "changed score row " + spec["case"])
        summary[spec["case"]] = {arm: stats(row[arm]) for arm in ARMS}
    return dict(**source(archive), cpu=model, cpus=os.cpu_count(), host=platform.platform(),
                sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                compiler=subprocess.check_output(["cc", "--version"], text=True).splitlines()[0],
                uts=dict(revision=uts.REVISION, archive=uts.SHA256, build=uts.BUILD),
                fclones=dict(revision=cases.files.REVISION, archive=cases.files.ARCHIVE),
                packages=packages(), inputs=artifacts(), card_sha256=sha(CARD),
                raw={path.name: sha(path) for path in raw}, summary_ms=summary)


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("archive", type=Path)
    cli.add_argument("--lock", type=Path, help="shared timing lock for the whole lab")
    group = cli.add_mutually_exclusive_group(required=True)
    group.add_argument("--cache", type=Path, help="trusted, populated R33 lab tmp directory")
    group.add_argument("--verify", action="store_true", help="replay without launching benchmark binaries")
    group.add_argument("--audit", action="store_true", help="create initial manifest for an existing raw capture")
    args = cli.parse_args()
    os.chdir(ROOT)
    if args.cache:
        if not args.lock:
            cli.error("provide the shared timing lock with --lock")
        os.environ["SCORE_LOCK"] = str(args.lock.resolve())
        source(args.archive)
        stage(args.cache)
        build()
        rows = []
        for spec, validate in matrix(True):
            row = lab.measure(spec, validate)
            if spec["family"] == "fclones":
                require(cases.discovery(spec["case"])[0] == spec, "changed file corpus")
            rows.append(row)
            lab.publish(rows)
    verified = verify(args.archive)
    if args.verify:
        require(json.loads(CHECKS.read_bytes()) == verified, "changed manifest or raw evidence")
    else:
        require(not CHECKS.exists(), "manifest already exists")
        save(CHECKS, verified)
    print("PASS", len(verified["summary_ms"]), "cases", verified["card_sha256"])


if __name__ == "__main__":
    main()
