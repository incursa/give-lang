"""Whole-process literal existence search on generated logs. Run from the archive root."""
import argparse
from datetime import datetime, timezone
import fcntl
import hashlib
import json
import os
from pathlib import Path
import platform
import random
import shutil
import statistics
import subprocess
import time

HERE = Path("Benchmarks/Ripgrep")
WORK = Path("tmp/ripgrep")
RAW = WORK / "evidence.json"
MORE = Path("tmp/more.json")
REVISION = "8e79f30821d87d2a5a21a5753bf69c027c257e27"
CASES = ("first", "last", "missing")
ENGINES = ("ref", "jit", "aot", "jit-direct", "aot-direct")
MARKER = "ALERT-7fa34"
CONTROLS = {"DOTNET_PROCESSOR_COUNT": "1", "LC_ALL": "C"}
FILES, HALF, SEED = 128, 32768, 3521


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def pin(path):
    return sha(path.read_bytes())


def fixture(i, case):
    line = f"2026-01-01 INFO node={i:03d} request completed ".encode().ljust(127, b".") + b"\n"
    data = bytearray(line * 512)
    if case != "missing":
        start = 0 if case == "first" else len(data) - len(line)
        data[start:start + len(MARKER)] = MARKER.encode()
    return bytes(data)


def tree(case, create=False):
    folder = WORK / "trees" / case
    files, paths = {}, []
    for i in range(FILES):
        name = f"group-{i % 8}/log-{i:03d}.txt"
        path = folder / name
        require(not path.is_symlink() and not path.parent.is_symlink() and not folder.is_symlink(),
                "Unexpected link in generated tree")
        data = fixture(i, case)
        if create and not path.exists():
            path.parent.mkdir(parents=True, exist_ok=True)
            with path.open("xb") as out:
                out.write(data)
        require(path.read_bytes() == data, f"Input mismatch: {name}")
        files[name] = sha(data)
        if case != "missing":
            paths.append(os.fsencode(path))
    actual = {p.relative_to(folder).as_posix() for p in folder.rglob("*") if p.is_file() or p.is_symlink()}
    require(actual == files.keys(), "Unexpected files")
    return folder, sorted(paths), sha(json.dumps(files, sort_keys=True, separators=(",", ":")).encode())


def command(engine, folder):
    if engine == "ref":
        return ["rg", "--no-config", "--no-ignore", "-j1", "-F", "-l", "-0", "--", MARKER, str(folder)]
    return [str(WORK / engine.split("-")[0] / "ExistsHost"), MARKER, str(folder)] + (
        ["--direct"] if engine.endswith("-direct") else [])


def launch(argv):
    env = os.environ | CONTROLS
    start = time.perf_counter_ns()
    result = subprocess.run(argv, env=env, capture_output=True, stdin=subprocess.DEVNULL, timeout=30)
    elapsed = time.perf_counter_ns() - start
    return result, elapsed


def validate(result, paths, audit=None):
    require(result.returncode == (0 if paths else 1), f"Unexpected exit {result.returncode}: {result.stderr!r}")
    require(result.stderr == (b"" if audit is None else (" ".join(map(str, audit)) + "\n").encode()),
            f"Unexpected diagnostic or work: {result.stderr!r}")
    records = result.stdout.split(b"\0")
    require(records[-1] == b"" and sorted(records[:-1]) == paths, "Incorrect NUL-delimited paths")


def check_work(cases):
    checks = {}
    for case, (folder, paths, _) in cases.items():
        second = 0 if case == "first" else FILES
        counts = [FILES, FILES, second, (FILES + second) * HALF, len(paths)]
        for engine in ENGINES[1:]:
            validate(launch(command(engine, folder) + ["--audit"])[0], paths, counts)
        checks[case] = counts
    return checks


def pins():
    api = json.loads((WORK / "rules/api.json").read_bytes())
    plan = json.loads((WORK / "plan.json").read_bytes())
    find = [s for s in plan["exports"][0]["plan"]["steps"] if s["activity"]["name"] == "host.Find"]
    require(len(find) == 2 and not find[0]["activity"]["guards"] and find[1]["activity"]["guards"]
            and find[1]["previous"] == find[0]["activity"]["id"], "Missing guarded second admission")
    files = [*sorted(p for p in HERE.iterdir() if p.suffix in (".msf", ".cs", ".csproj", ".py", ".sh", ".json")),
             HERE.parent / "ScoreCapture/packages.json", WORK / "plan.json", WORK / "rules/api.json",
             WORK / "jit/ExistsHost", WORK / "jit/ExistsHost.dll", WORK / "jit/libcoreclr.dylib",
             WORK / "jit/libclrjit.dylib", WORK / "aot/ExistsHost"]
    for name, key in [("ExistsRules.dll", "assemblySha256"), ("Monad.Runtime.dll", "runtimeSha256")]:
        copies = [WORK / d / name for d in ("rules", "jit", "build-aot/bin/ExistsHost/release_osx-arm64")]
        require(all(pin(p) == api[key].lower() for p in copies), f"Different {name} inputs")
        files.extend(copies)
    return {str(p): pin(p) for p in files} | {"rg": pin(Path(shutil.which("rg")))}


def order():
    rng = random.Random(SEED)
    for block in range(-1, 9):
        cells = [(case, engine) for case in CASES for engine in ENGINES]
        rng.shuffle(cells)
        for case, engine in cells:
            yield block, case, engine


def runtime():
    result = {}
    for engine in ("jit", "aot"):
        p, _ = launch([str(WORK / engine / "ExistsHost"), "--runtime"])
        require(p.returncode == 0 and not p.stderr and p.stdout.decode().strip() ==
                f"10.0.16 1 {engine == 'jit'}", "Wrong deployment")
        result[engine] = p.stdout.decode().strip()
    return result


def summarize(raw, cases):
    require(raw["pins"] == pins() and raw["controls"] == CONTROLS and raw["seed"] == SEED,
            "Changed artifacts, controls or order")
    require(raw["runtime"] == runtime() and raw["audit"] == check_work(cases), "Deployment or audit mismatch")
    require(raw["reference"] == subprocess.check_output(["rg", "--version"], text=True).splitlines()[0],
            "Reference version changed")
    values = {case: {engine: [] for engine in ENGINES} for case in CASES}
    for record, key in zip(raw["launches"], order(), strict=True):
        block, case, engine = key
        folder, paths, _ = cases[case]
        require((record["block"], record["case"], record["engine"]) == key and
                record["argv"] == command(engine, folder), "Changed launch order or command")
        output = subprocess.CompletedProcess(record["argv"], record["exit"], record["stdout"].encode(), b"")
        validate(output, paths)
        ns = record["ns"]
        require(type(ns) is int and ns > 0, "Invalid process clock")
        if block >= 0:
            values[case][engine].append(ns / 1e6)

    rows = []
    for case, (_, _, digest) in cases.items():
        require(digest == raw["inputs"][case], "Changed input")
        _, first, second, read, hits = raw["audit"][case]
        work = dict(files=FILES, input_bytes=FILES * 2 * HALF, matches=hits, give_first=first,
                    give_second=second, give_skipped=FILES - second, give_bytes_read=read)
        rows.append(dict(family="ripgrep-exists", case=case, clock="Process", workers=1,
                         reference="ripgrep", input_sha256=digest, work=work,
                         note="rg -j1 -F -l vs Give guarded 32 KiB reads and C# literal search. "
                              "Only Give read counts are known. Warm filesystem, fresh processes.",
                         **{engine: values[case][engine] for engine in ENGINES[:3]}))
    return rows, {case: {k: v for k, v in times.items() if k.endswith("-direct")}
                  for case, times in values.items()}


def capture(cases):
    raw = dict(schema="give.ripgrep.v1", revision=REVISION, seed=SEED, controls=CONTROLS, pins=pins(),
               host=platform.platform(), python=platform.python_version(),
               cpu=subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip(),
               sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
               reference=subprocess.check_output(["rg", "--version"], text=True).splitlines()[0],
               inputs={k: v[2] for k, v in cases.items()}, runtime=runtime(), launches=[],
               started=datetime.now(timezone.utc).isoformat(), load_before=os.getloadavg())
    for block, case, engine in order():
        folder, paths, _ = cases[case]
        argv = command(engine, folder)
        result, ns = launch(argv)
        validate(result, paths)
        raw["launches"].append(dict(block=block, case=case, engine=engine, argv=argv, ns=ns,
                                    exit=result.returncode, stdout=result.stdout.decode()))
    raw.update(load_after=os.getloadavg(), ended=datetime.now(timezone.utc).isoformat(), audit=check_work(cases))
    require(cases == {k: tree(k) for k in CASES}, "Input changed")
    return raw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", action="store_true")
    parser.add_argument("--lock", type=Path, default=WORK / "measure.lock")
    args = parser.parse_args()
    cases = {k: tree(k, create=not args.verify) for k in CASES}
    with args.lock.open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        raw = json.loads(RAW.read_bytes()) if args.verify else capture(cases)
        rows, direct = summarize(raw, cases)
        require(raw["revision"] == REVISION and raw["schema"] == "give.ripgrep.v1", "Invalid capture")
        if not args.verify:
            RAW.write_text(json.dumps(raw, indent=2) + "\n")
        report = dict(schema="give.more.v1", revision=REVISION, cpu=raw["cpu"], rows=rows,
                      provenance=dict(raw=str(RAW), raw_sha256=pin(RAW), sdk=raw["sdk"],
                                      runtime=raw["runtime"], reference=raw["reference"], seed=SEED,
                                      direct_control_ms=direct))
        if args.verify:
            require(report == json.loads(MORE.read_bytes()), "Summary mismatch")
        else:
            MORE.write_text(json.dumps(report, indent=2) + "\n")
        for row in rows:
            print(row["case"], {k: statistics.median(row[k]) for k in ENGINES[:3]})


if __name__ == "__main__":
    main()
