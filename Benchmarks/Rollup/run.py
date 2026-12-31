"""Generate, check and capture fresh processes for the DuckDB rollup."""
import argparse
import csv
import fcntl
import hashlib
import importlib.util
import json
import os
import platform
import random
import re
import statistics
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path("Benchmarks/Rollup")
WORK = Path("tmp/rollup")
RAW = WORK / "provenance.json"
MORE = Path("tmp/more.json")
HEADER = b"bucket,status,quantity,cents\n"
CONTROLS = dict(LC_ALL="C", DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")
ENV = os.environ | CONTROLS
COMMANDS = {"ref": [sys.executable, "-I", "-B", str(HERE / "reference.py")],
            "jit": [str(WORK / "jit/Rollup")], "aot": [str(WORK / "aot/Rollup")]}
CASES = ("four-partitions", "empty-partition")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def output(cmd):
    return subprocess.check_output(cmd, env=ENV, timeout=60)


def oracle(paths):
    """Separate CSV decoder and arbitrary-precision fold over the actual inputs."""
    groups = {}
    rows = 0
    digest = hashlib.sha256()
    for path in paths:
        data = path.read_bytes()
        digest.update(len(data).to_bytes(8, "big"))
        digest.update(data)
        with path.open(newline="", encoding="ascii") as source:
            reader = csv.reader(source)
            require(next(reader) == ["bucket", "status", "quantity", "cents"], "header mismatch")
            for row in reader:
                key, status, quantity, cents = map(int, row)
                rows += 1
                if status == 1:
                    count, amount = groups.get(key, (0, 0))
                    groups[key] = count + 1, amount + quantity * cents
    expected = "".join(f"{k},{n},{v}\n" for k, (n, v) in sorted(groups.items()))
    work = dict(partitions=4, rows=rows, accepted=sum(n for n, _ in groups.values()),
                groups=len(groups), revenue_cents=sum(v for _, v in groups.values()))
    return dict(paths=list(map(str, paths)), input_sha256=digest.hexdigest(), work=work, stdout=expected)


def fixtures(verify=False):
    rng = random.Random(3528)
    files = [WORK / f"part{i}.csv" for i in range(4)] + [WORK / "empty.csv"]
    for index, path in enumerate(files):
        data = bytearray(HEADER)
        for _ in range(16384 if index < 4 else 0):
            row = rng.randrange(16), rng.randrange(2), rng.randint(1, 8), rng.randint(1, 1000)
            data.extend(("%d,%d,%d,%d\n" % row).encode("ascii"))
        if verify:
            require(path.read_bytes() == data, f"changed input {path}")
        else:
            path.write_bytes(data)
    return {CASES[0]: oracle(files[:4]), CASES[1]: oracle(files[:3] + files[4:])}


def pins():
    api = json.loads((WORK / "api.json").read_bytes())
    graphs = {e["name"]: e["graph"]["nodes"] for e in api["exports"] if not e["clrImports"]}
    require(any(n["op"] == "Mul" and n["guards"] for n in graphs["Revenue"])
            and graphs["Revenue"][-1]["op"] == "Select" and graphs["Merge"][-1]["op"] == "Add",
            "expected conditional product and integer merge")
    files = [HERE / name for name in ("Orders.msf", "Orders.msproj.json", "Program.cs", "Rollup.csproj",
                                      "publish.sh", "reference.py", "run.py")]
    files += [WORK / name for name in ("api.json", "jit/Rollup", "aot/Rollup", "jit/Rollup.dll",
                                      "jit/libcoreclr.dylib", "compiler/bin/Library/release/Monad.Library.dll")]
    for folder in ("jit", "build-aot/bin/Rollup/release_osx-arm64"):
        for name, key in (("OrderRules", "assemblySha256"), ("Monad.Runtime", "runtimeSha256")):
            path = WORK / folder / (name + ".dll")
            require(sha(path.read_bytes()) == api[key].lower(), f"assembly mismatch: {path}")
            files.append(path)
    runtime = {"ref": output([*COMMANDS["ref"], "--runtime"]).decode().strip()}
    require(runtime["ref"] == "2.0.1 1 244.1 MiB", "expected DuckDB 2.0.1, one thread and 256 MB")
    for engine in ("jit", "aot"):
        runtime[engine] = output([*COMMANDS[engine], "--runtime"]).decode().strip()
        require(runtime[engine] == f"10.0.16 1 {engine == 'jit'}", "runtime mismatch")
    files.append(HERE.parent / "ScoreCapture/packages.json")
    commands = COMMANDS | {"ref": ["python", *COMMANDS["ref"][1:]]}
    return dict(runtime=runtime, python=platform.python_version(), commands=commands,
                python_sha256=sha(Path(sys.executable).read_bytes()),
                extension_sha256=sha(Path(importlib.util.find_spec("_duckdb").origin).read_bytes()),
                platform=platform.platform(), cpu=output(["sysctl", "-n", "machdep.cpu.brand_string"]).decode().strip(),
                sdk=output(["dotnet", "--version"]).decode().strip(), controls=CONTROLS,
                files={str(p): sha(p.read_bytes()) for p in files})


def check(cases):
    for engine in ("jit", "aot"):
        output([*COMMANDS[engine], "--check"])
    tiny = WORK / "tiny.csv"
    empty = WORK / "empty.csv"
    tiny.write_bytes(HEADER + b"15,1,8,1000\n0,1,1,1\n7,0,8,1000\n")
    for test in [*cases.values(), oracle([tiny, empty, empty, empty]), oracle([empty] * 4)]:
        for engine, cmd in COMMANDS.items():
            require(output([*cmd, *test["paths"]]) == test["stdout"].encode(), f"wrong output: {engine}")
    for invalid in (b"16,1,1,1", b"3,2,1,1", b"1,1,0,1", b"1,1,1,1001", b"0,1", b"0,1,1,1\n" * 16385):
        tiny.write_bytes(HEADER + invalid)
        for engine in ("jit", "aot"):
            p = subprocess.run([*COMMANDS[engine], empty, empty, empty, tiny], capture_output=True, timeout=30)
            require(p.returncode == 1 and not p.stdout, "accepted malformed input")
    print("Checked both published rules, four exact-output cases and six invalid partitions.")


def schedule():
    rng = random.Random(3529)
    for case in CASES:
        for block in range(-1, 9):
            engines = list(COMMANDS)
            rng.shuffle(engines)
            for engine in engines:
                yield case, block, engine


def summarize(raw, cases):
    require(re.fullmatch("[0-9a-f]{40}", raw["revision"]), "invalid revision")
    require(raw["cases"] == cases and raw["pins"] == pins(), "input or build changed")
    samples = {case: {engine: [] for engine in COMMANDS} for case in CASES}
    for trial, key in zip(raw["launches"], schedule(), strict=True):
        case, block, engine = key
        require((trial["case"], trial["block"], trial["engine"]) == key, "wrong order")
        require(trial["stdout"] == cases[case]["stdout"], "unexpected output")
        require(type(trial["ns"]) is int and trial["ns"] > 0, "invalid process clock")
        if block >= 0:
            samples[case][engine].append(trial["ns"] / 1e6)
    rows = [dict(family="duckdb-rollup", case=case, clock="Process", workers=1,
                 reference="DuckDB 2.0.1 (Python)",
                 note="Cold Python import and SQL vs C# streaming CSV and buckets with Give row and merge rules.",
                 input_sha256=test["input_sha256"], work=test["work"], **samples[case])
            for case, test in cases.items()]
    return dict(schema="give.more.v1", revision=raw["revision"], cpu=raw["pins"]["cpu"], rows=rows)


def capture(revision, cases):
    raw = dict(revision=revision, pins=pins(), cases=cases, launches=[],
               start=datetime.now(timezone.utc).isoformat(), load=os.getloadavg())
    for case, block, engine in schedule():
        cmd = [*COMMANDS[engine], *cases[case]["paths"]]
        start = time.perf_counter_ns()
        result = output(cmd)
        ns = time.perf_counter_ns() - start
        require(result == cases[case]["stdout"].encode(), f"{case} block {block} {engine} failed")
        raw["launches"].append(dict(case=case, block=block, engine=engine, ns=ns, stdout=result.decode()))
    raw["end"] = datetime.now(timezone.utc).isoformat()
    report = summarize(raw, fixtures(verify=True))
    RAW.write_text(json.dumps(raw, indent=2) + "\n")
    MORE.write_text(json.dumps(report, separators=(",", ":")) + "\n")


def main():
    os.chdir(ROOT)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("check", "measure", "verify"))
    parser.add_argument("--revision")
    parser.add_argument("--lock", type=Path, default=Path("tmp/measure.lock"))
    args = parser.parse_args()
    if args.action == "measure":
        if not re.fullmatch("[0-9a-f]{40}", args.revision or ""):
            parser.error("measure requires --revision with the full source revision")
        with args.lock.open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            capture(args.revision, fixtures())
    elif args.action == "check":
        pins()
        return check(fixtures())
    report = summarize(json.loads(RAW.read_bytes()), fixtures(verify=True))
    require(report == json.loads(MORE.read_bytes()), "summary mismatch")
    for row in report["rows"]:
        print(row["case"], row["work"], {k: statistics.median(row[k]) for k in COMMANDS})


if __name__ == "__main__":
    main()
