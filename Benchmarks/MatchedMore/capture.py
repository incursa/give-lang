"""Standalone builds with the MatchedNext balanced launch and validation protocol."""
import argparse
import fcntl
import gzip
from pathlib import Path
import platform
import subprocess
import sys
import tarfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "MatchedNext"))
import run
import model

ROOT = run.ROOT
OUT = ROOT / "tmp/matched/more"
PROTOCOL = "80af25d7b55c43bc86139c504a7132b96440b1ed646b0326fc50a84fe9294543"


def harness():
    files = ("Protocol.md", "compile.sh", "capture.py", "model.py", "Driver.cs", "Driver.csproj",
             "Flows.msf", "Flows.msproj.json", "../MatchedNext/run.py", "../MatchedNext/fixtures.py")
    return {name: run.digest(HERE / name) for name in files}


def fixtures(inputs):
    return {c.file: dict(sha=c.sha, queries=c.queries, bytes=len(c.data), oracle=run.sha(run.encode(value)))
            for c, value in inputs.items()}


def pins(archive, work, inputs):
    def info(*args):
        return subprocess.check_output(args, text=True).strip()

    host = dict(cpu=info("sysctl", "-n", "machdep.cpu.brand_string"), arch=platform.machine(),
                os=info("sw_vers", "-productVersion"), build=info("sw_vers", "-buildVersion"),
                sdk=info("dotnet", "--version"), runtime="10.0.16")
    files = [p for p in (work / "Flows").glob("*/*") if p.is_file() and p.suffix != ".pdb"]
    files.extend((work / "build/bin/Library/release").glob("*.dll"))
    binaries = {str(p.relative_to(work)): run.digest(p) for p in sorted(files)}
    api = run.load(work / "Flows/lib/api.json")
    run.require([x["name"] for x in api["exports"]] == ["Directory", "Balance", "Labels"], "wrong exports")
    for key, name in [("assemblySha256", "MatchedFlows.dll"), ("runtimeSha256", "Monad.Runtime.dll")]:
        run.require(api[key].lower() == binaries["Flows/lib/" + name] == binaries["Flows/jit/" + name],
                    "wrong " + name)
    for case in inputs:
        run.require(run.digest(work / "inputs" / case.file) == case.sha, "input drift")
    return dict(source=run.origin(archive), controls=run.CONTROLS, host=host, harness=harness(),
                fixtures=fixtures(inputs), binaries=binaries)


def prepare(archive, work):
    work.mkdir(parents=True)
    with tarfile.open(archive) as package:
        package.extractall(work / "src", filter="data")
    for step in ("generate", "publish"):
        with (work / (step + ".log")).open("xb") as log:
            subprocess.run(["sh", HERE / "compile.sh", work, step], check=True, cwd=ROOT,
                           stdout=log, stderr=subprocess.STDOUT)


def main():
    cli = argparse.ArgumentParser()
    cli.add_argument("action", choices=("build", "check", "measure", "verify"))
    cli.add_argument("archive", type=Path)
    args = cli.parse_args()
    run.require(run.digest(HERE / "Protocol.md") == PROTOCOL, "changed protocol")
    work = OUT / run.origin(args.archive)["revision"][:7]
    if args.action == "build":
        return prepare(args.archive, work)
    inputs = {c: model.oracle(c) for c in model.cases()}
    if args.action == "check":
        (work / "inputs").mkdir()
        for c in inputs:
            (work / "inputs" / c.file).write_bytes(c.data)
        run.write(work / "pins.json", pins(args.archive, work, inputs))
        run.collect(work, "check", inputs)
        return
    fixed = run.load(work / "pins.json")
    run.require(fixed == pins(args.archive, work, inputs), "changed pins")
    run.validate(run.read_rows(work, "check"), "check", inputs)
    if args.action == "measure":
        run.LOCK.parent.mkdir(parents=True, exist_ok=True)
        print("waiting for", run.LOCK, flush=True)
        with run.LOCK.open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            for phase in ("A", "B"):
                run.collect(work, phase, inputs)
        run.require(fixed == pins(args.archive, work, inputs), "changed during measurement")
    raw = dict(pins=fixed)
    for phase in ("check", "A", "B"):
        raw[phase] = run.read_rows(work, phase)
        run.validate(raw[phase], phase, inputs)
    bundle = work / "evidence.json.gz"
    if args.action == "measure":
        with bundle.open("xb") as stream:
            stream.write(gzip.compress(run.encode(raw), mtime=0))
    run.require(gzip.decompress(bundle.read_bytes()) == run.encode(raw), "bundle drift")
    print("PASS", work.name, run.sha(run.encode(raw)))


if __name__ == "__main__":
    main()
