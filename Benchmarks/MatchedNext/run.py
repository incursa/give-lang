"""Build from a local source archive, check both paths, then take a serialized capture."""
import argparse
import datetime
import fcntl
import gzip
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys
import tarfile

from fixtures import cases, oracle

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/matched/next"
LOCK = ROOT / "tmp/give-preview/measure.lock"
RUNTIMES = ("jit", "aot")
ARMS = ("give", "cs")
CONTROLS = {"DOTNET_PROCESSOR_COUNT": "1", "DOTNET_TieredCompilation": "0"}
PROTOCOL = "52644d1e949dd2109292685ec4f229ce9834f6cf097a72d844b72c27fc47424f"


def require(test, reason):
    if not test:
        raise ValueError(reason)


def encode(data):
    return json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def sha(data):
    return hashlib.sha256(data).hexdigest()


def digest(path):
    return sha(path.read_bytes())


def write(path, payload):
    with path.open("xb") as f:
        f.write(encode(payload) + b"\n")


def load(path):
    return json.loads(path.read_bytes())


def origin(path):
    with tarfile.open(path) as f:
        revision = f.pax_headers["comment"]
    require(re.fullmatch("[0-9a-f]{40}", revision), "need a full revision")
    return dict(revision=revision, archive=digest(path))


def harness():
    return {p.name: digest(p) for p in sorted(HERE.iterdir()) if p.name in
            {"Protocol.md", "run.py", "fixtures.py", "Driver.cs", "Driver.csproj", "compile.sh"}
            or p.name.endswith((".gv", ".gv.json"))}


def identity(work, archive, inputs):
    def info(*args):
        return subprocess.check_output(args, text=True).strip()

    host = dict(cpu=info("sysctl", "-n", "machdep.cpu.brand_string"), os=info("sw_vers", "-productVersion"),
                build=info("sw_vers", "-buildVersion"), arch=platform.machine(),
                sdk=info("dotnet", "--version"), runtime="10.0.16")
    selected = [work / "bcl/RecordBcl.dll"]
    selected += list((work / "build/bin/Library/release").glob("*.dll"))
    selected += list((work / "src/Benchmarks/StreamPilot/Rules").glob("Latency.*"))
    for family in sorted(set(case.family for case in inputs)):
        top = work / family
        if family != "Dispatch":
            selected.append(top / "plan.json")
        for folder in ("lib", *RUNTIMES):
            files = [p for p in (top / folder).iterdir() if p.is_file() and p.suffix != ".pdb"]
            require(any(p.name == ("api.json" if folder == "lib" else "Driver") for p in files), folder)
            selected += files
    binaries = {str(p.relative_to(work)): digest(p) for p in sorted(selected)}
    fixtures = {}
    for case, expected in inputs.items():
        require(digest(work / "inputs" / case.file) == case.sha, case.file)
        fixtures[case.file] = dict(sha=case.sha, oracle=sha(encode(expected)), queries=case.queries, bytes=len(case.data))
    return dict(source=origin(archive), host=host, controls=CONTROLS, harness=harness(),
                fixtures=fixtures, binaries=binaries)


def schedule(inputs, phase):
    selected = [(case, runtime) for case in inputs if phase == "check" or case.queries for runtime in RUNTIMES]
    reverse = phase == "B"
    for case, runtime in selected[::-1] if reverse else selected:
        for arm in reversed(ARMS) if reverse else ARMS:
            yield case, runtime, arm


def command(case, runtime, arm, phase):
    return [f"{case.family}/{runtime}/Driver", arm, "inputs/" + case.file, case.name,
            str(0 if phase == "check" else case.queries)]


def parse(row, case, runtime, arm, phase, expected):
    require(row["command"] == command(case, runtime, arm, phase), "wrong job or order")
    require(row["exit"] == 0 and not row["stderr"], str(row["stderr"])[:300])
    lines = row["stdout"].splitlines()
    check = phase == "check"
    require(len(lines) == (4 if check else 16), "unexpected output length")
    require(lines[0] == f"10.0.16|{runtime == 'jit'}|1|1000000000", "wrong runtime")
    first, actual = lines[1].split("|", 1)
    require(int(first) > 0 and actual == expected[0], f"expected {expected[0]}, got {actual}")
    require(lines[2] == (expected[1] if check else ""), "wrong output trace")
    require(lines[-1] == case.sha, "changed input")
    samples = []
    for line in lines[3:-1]:
        ns, allocated, count = map(int, line.split("|"))
        require(ns > 0 and allocated >= 0 and count == case.queries, "bad sample")
        samples.append((ns / count, allocated / count))
    if not check:
        require(actual.startswith("ok|") and len(samples) == 12, "failed timing")
    return int(first), samples[3:]


def collect(work, phase, inputs):
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(CONTROLS)
    env["TMPDIR"] = str(work / "temp") + "/"
    failures = []
    with (work / (phase + ".jsonl")).open("xb") as raw:
        for case, runtime, arm in schedule(inputs, phase):
            cmd = command(case, runtime, arm, phase)
            row = dict(command=cmd, utc=datetime.datetime.now(datetime.timezone.utc).isoformat())
            try:
                proc = subprocess.run(cmd, cwd=work, env=env, text=True, capture_output=True, timeout=45)
                row.update(exit=proc.returncode, stdout=proc.stdout, stderr=proc.stderr)
                parse(row, case, runtime, arm, phase, inputs[case])
            except Exception as exc:
                row["failure"] = repr(exc)
                failures.append((cmd, repr(exc)))
                print("FAIL", cmd, exc, flush=True)
            raw.write(encode(row) + b"\n")
            raw.flush()
    require(not failures, f"{len(failures)} failures in {phase}")
    print("PASS", phase, sum(1 for _ in schedule(inputs, phase)), flush=True)


def read_rows(work, phase):
    return [json.loads(line) for line in (work / (phase + ".jsonl")).read_bytes().splitlines()]


def validate(rows, phase, inputs):
    jobs = list(schedule(inputs, phase))
    require(len(rows) == len(jobs), "incomplete " + phase)
    observations = {}
    for row, (case, runtime, arm) in zip(rows, jobs):
        require("failure" not in row, "failed job")
        observations[(case, runtime, arm)] = parse(row, case, runtime, arm, phase, inputs[case])
    return observations


def prepare(archive, work):
    work.mkdir(parents=True)
    with tarfile.open(archive) as package:
        package.extractall(work / "src", filter="data")
    for step in ("generate", "publish"):
        with (work / (step + ".log")).open("xb") as log:
            subprocess.run(["sh", HERE / "compile.sh", work, step], cwd=ROOT,
                           stdout=log, stderr=subprocess.STDOUT, check=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=["build", "check", "measure", "verify"])
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    require(digest(HERE / "Protocol.md") == PROTOCOL, "protocol changed")
    work = OUT / origin(args.archive)["revision"][:7]
    if args.action == "build":
        return prepare(args.archive, work)
    inputs = {case: oracle(case) for case in cases()}
    if args.action == "check":
        (work / "inputs").mkdir()
        for case in inputs:
            (work / "inputs" / case.file).write_bytes(case.data)
        write(work / "pins.json", identity(work, args.archive, inputs))
        collect(work, "check", inputs)
        return
    pins = load(work / "pins.json")
    require(pins == identity(work, args.archive, inputs), "pins changed")
    validate(read_rows(work, "check"), "check", inputs)
    if args.action == "measure":
        print("waiting for", LOCK, flush=True)
        LOCK.parent.mkdir(parents=True, exist_ok=True)
        with LOCK.open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            for phase in ("A", "B"):
                collect(work, phase, inputs)
        require(pins == identity(work, args.archive, inputs), "changed during measurement")
    raw = dict(pins=pins)
    for phase in ("check", "A", "B"):
        raw[phase] = read_rows(work, phase)
        validate(raw[phase], phase, inputs)
    archive = work / "evidence.json.gz"
    if args.action == "measure":
        with archive.open("xb") as output:
            output.write(gzip.compress(encode(raw), mtime=0))
    require(gzip.decompress(archive.read_bytes()) == encode(raw), "evidence changed")
    print("PASS", work.name, sha(encode(raw)))


if __name__ == "__main__":
    main()
