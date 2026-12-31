"""Run checked full-search Queens comparisons against the existing BOTS pin."""
import argparse
import hashlib
import json
import os
import platform
import random
import resource
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone
from functools import cache
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WORK = ROOT / "tmp" / "queens"
BUILD = WORK / "build"
APP = BUILD / "bin" / "Queens" / "release"
DLL = APP / "Queens.dll"
ENGINES = ("host", "call", "cil", "direct")
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parent / "BOTS"))
import run as bots
import audit


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build():
    feed = WORK / "feed"
    feed.mkdir(parents=True, exist_ok=True)
    cmd = ["dotnet", "build", "Benchmarks/Queens/Queens.csproj", "-c", "Release", "-m:2",
           "--nologo", "-v:q", "--source", "tmp/queens/feed", "--artifacts-path", "tmp/queens/build"]
    subprocess.run(cmd, cwd=ROOT, env=os.environ | {"DOTNET_PROCESSOR_COUNT": "2"}, check=True)
    api = json.loads((BUILD / "obj/Queens/release/MonadSharp/Queens.csproj/compiled/api.json").read_text())
    require(digest(APP / "QueensRules.dll") == api["assemblySha256"].lower(), "stale rule assembly")
    require(digest(APP / "Monad.Runtime.dll") == api["runtimeSha256"].lower(), "stale runtime")
    meta = BUILD / "obj/Queens/release/MonadSharp/Queens.csproj"
    search = json.loads((meta / "search/api.json").read_bytes())
    require(digest(APP / "PrefixSearch.dll") == search["assemblySha256"] and
            digest(APP / "Monad.Runtime.dll") == search["runtimeSha256"] and
            digest(meta / "search.json") == search["planSha256"], "stale search artifacts")
    exports = {}
    for export in api["exports"]:
        nodes = export["graph"]["nodes"]
        require(not export["clrImports"] and any(n["op"] == "Select" for n in nodes), "unexpected plan")
        exports[export["name"]] = dict(nodes=len(nodes), cpu=export["cpu"])
    require(set(exports) == {"Attacks", "Decide"}, "missing Queens exports")
    bots.OUT.mkdir(parents=True, exist_ok=True)
    src = bots.source()
    return dict(managed=cmd, exports=exports, native=bots.build(src, False),
                diagnostic=bots.build(src, True), upstream=bots.URL, sha256=bots.SHA)


@cache
def oracle(n):
    # Count pair tests in aggregate. At row i, every candidate still alive
    # pays for all pairs (i,j) through the new queen, the last j in this row.
    full = (1 << n) - 1
    counts = [0] * (n + 1)
    pairs = 0

    def visit(board):
        nonlocal pairs
        d = len(board)
        counts[d] += 1
        if d == n:
            return
        free = full
        for i, bit in enumerate(board):
            gap = d - i
            pairs += gap * free.bit_count()
            free &= ~(bit | bit << gap | bit >> gap)
        while free:
            bit = free & -free
            free ^= bit
            visit(board + (bit,))

    visit(())
    require(counts == audit.queens(n), "inconsistent bitmask prefix counts")
    return counts, pairs


def expected(n, cutoff, engine):
    counts, pairs = oracle(n)
    candidates = n * sum(counts[:-1])
    return dict(solutions=counts[-1], candidates=candidates, pairs=pairs,
                rejected=candidates - sum(counts[1:]), mapCalls=1,
                frontier=counts[cutoff] if cutoff < n else 0,
                cilAttacks=pairs if engine in ("cil", "direct") else 0,
                cilDecide=candidates if engine in ("cil", "direct") else 0)


def invoke(cmd, env):
    before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    output = subprocess.check_output(cmd, cwd=ROOT, env=env, timeout=60, text=True)
    wall = time.perf_counter_ns() - start
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    return output.strip(), dict(B_process_ns=wall, B_user_s=after.ru_utime - before.ru_utime,
                                B_system_s=after.ru_stime - before.ru_stime)


def paired_host(compiler, folder):
    # Keep the managed consumer and runtime byte-identical. Only replace the
    # rules assembly. Require identical verified graph metadata as well.
    out = folder / "compiled"
    subprocess.run(["dotnet", compiler, "build", HERE / "Rules/Queens.msproj.json", out],
                   cwd=ROOT, check=True, timeout=60)
    current = json.loads((BUILD / "obj/Queens/release/MonadSharp/Queens.csproj/compiled/api.json").read_bytes())
    prior = json.loads((out / "api.json").read_bytes())
    rules = "QueensRules.dll"
    require(prior["exports"] == current["exports"], "different baseline program or graphs")
    require(digest(out / rules) == prior["assemblySha256"].lower(), "baseline digest mismatch")
    for name in ("Queens.deps.json", "Queens.runtimeconfig.json", "Queens.dll", "Monad.Runtime.dll", "PrefixSearch.dll", rules):
        source = (out if name == rules else APP) / name
        shutil.copyfile(source, folder / name)
        require(digest(folder / name) == digest(source), "copy mismatch")
    baseline = folder / DLL.name
    rules_test = json.loads(subprocess.check_output(["dotnet", baseline, "--check"], text=True))
    require(rules_test == {"attacks": 1584, "decisions": 624}, "baseline decision sweep")
    return baseline


def managed(n, cutoff, engine, workers, dll=DLL):
    cmd = ["dotnet", str(dll.relative_to(ROOT)), engine, str(n), str(cutoff), str(workers)]
    controls = dict(DOTNET_PROCESSOR_COUNT=str(workers), DOTNET_TieredCompilation="0")
    raw, sample = invoke(cmd, os.environ | controls)
    row = json.loads(raw)
    checks = expected(n, cutoff, engine) | dict(size=n, cutoff=cutoff, engine=engine,
                                                 workers=workers, processors=workers)
    for field, value in checks.items():
        require(row[field] == value and type(row[field]) is type(value), f"{field} mismatch: {row}")
    require((1 if row["frontier"] else 0) <= row["mapThreads"] <= min(workers, row["frontier"]),
            "invalid map participation")
    require(row["frequency"] > 0 and row["ticks"] > 0, "invalid timer")
    return dict(command=cmd, env=controls, output=row, **sample,
                A_ms=row["ticks"] * 1000 / row["frequency"])


def native(n, depth, workers, probe):
    case = bots.Case("nqueens", n, depth if workers else 0, workers)
    cmd = case.command(probe)
    cmd[0] = str((bots.OUT / cmd[0]).relative_to(ROOT))
    row, sample = invoke(cmd, bots.environment(case, probe))
    if probe:
        observed = audit.inspect(case, row)
        require(observed["actual"] == oracle(n)[0][-1], "native solution count mismatch")
        return dict(command=cmd, env=case.env(True), observed=observed)
    return dict(command=cmd, env=case.env(False), row=row, **sample,
                A_ms=case.parse(row) / 1000)


def check():
    rules = json.loads(subprocess.check_output(["dotnet", DLL, "--check"], text=True))
    require(rules == {"attacks": 1584, "decisions": 624}, "incomplete decision sweep")
    invalid = [["other", 8, 3, 1], ["cil", 0, 3, 1], ["host", 13, 3, 1],
               ["cil", 8, 0, 1], ["cil", 8, 5, 1], ["cil", 8, 3, 0], ["cil", 8, 3, 257]]
    for args in invalid:
        test = subprocess.run(["dotnet", DLL, *map(str, args)], capture_output=True, timeout=10)
        require(test.returncode == 2 and not test.stdout, f"invalid arguments accepted: {args}")
    cases = [(1, 1, 2), (2, 3, 1), (3, 1, 2), (4, 4, 2),
             (8, 1, 1), (8, 3, 2), (8, 4, 4), (12, 3, 2)]
    runs = [managed(n, depth, engine, workers)["output"]
            for n, depth, workers in cases for engine in ENGINES]
    probes = [native(n, depth, width, True)
              for n, depth, workers in cases for width in (0, workers)]
    return dict(rules=rules, rejected=invalid, runs=runs, probes=probes)


def measure(n, depth, repeat, baseline=None):
    cases = [("serial", 1)] + [(engine, w) for engine in ("omp", *ENGINES) for w in (1, 2)]
    if baseline:
        cases += [('baseline', w) for w in (1, 2)]
    records = []
    for engine, workers in cases:
        entry = dict(engine=engine, workers=workers, samples=[])
        if engine in ("serial", "omp"):
            entry["probe"] = native(n, depth, workers if engine == "omp" else 0, True)
        records.append(entry)
    order = list(range(len(cases)))
    random.Random(28).shuffle(order)
    for trial in range(repeat + 1):
        for position, i in enumerate(order):
            engine, workers = cases[i]
            if engine in ("serial", "omp"):
                sample = native(n, depth, workers if engine == "omp" else 0, False)
            elif engine == "baseline":
                sample = managed(n, depth, "cil", workers, baseline)
            else:
                sample = managed(n, depth, engine, workers)
            sample.update(trial=trial, position=position)
            if trial:
                records[i]["samples"].append(sample)
            else:
                records[i]["warmup"] = sample
        order.reverse()
    for entry in records:
        samples = entry["samples"]
        entry["A_median_ms"] = statistics.median(x["A_ms"] for x in samples)
        entry["B_median_ms"] = statistics.median(x["B_process_ns"] for x in samples) / 1e6
        print(n, entry["engine"], entry["workers"], round(entry["A_median_ms"], 3),
              round(entry["B_median_ms"], 3))
    return dict(size=n, cutoff=depth, valid=oracle(n)[0], pairs=oracle(n)[1], cases=records)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true")
    mode.add_argument("--baseline-compiler", type=Path, help="trusted earlier Monad.Library.dll for a paired run")
    parser.add_argument("--repeat", type=int, default=3)
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("repeat must be positive")
    report = dict(build=build(), platform=platform.platform(), processors=os.cpu_count(),
                  cpu=(subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
                       if sys.platform == "darwin" else platform.machine()),
                  dotnet=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                  utc=datetime.now(timezone.utc).isoformat(), arguments=sys.argv[1:],
                  hashes={str(p.relative_to(ROOT)): digest(p) for p in [
                      HERE / "Queens.csproj", HERE / "Program.cs", HERE / "Rules/Queens.msf",
                      HERE / "Rules/Queens.msproj.json", HERE / "compare.py",
                      bots.HERE / "run.py", bots.HERE / "audit.py", bots.HERE / "probe.c", DLL,
                      APP / "QueensRules.dll", APP / "PrefixSearch.dll", APP / "Monad.Runtime.dll"]})
    if args.check:
        name = "checks.json"
        report["checks"] = check()
    else:
        name = "evidence.json"
        report["status"] = "Exploratory shared host. Fresh processes. A full search, B launch through exit."
        with tempfile.TemporaryDirectory(dir=WORK) as folder:
            baseline = None
            if args.baseline_compiler:
                compiler = args.baseline_compiler.resolve(strict=True)
                baseline = paired_host(compiler, Path(folder))
                report["baseline"] = dict(compiler_sha256=digest(compiler),
                                          rules_sha256=digest(baseline.with_name("QueensRules.dll")))
            report["boards"] = [measure(n, 3, args.repeat, baseline) for n in (10, 12)]
    path = WORK / name
    with tempfile.NamedTemporaryFile(mode="w", dir=WORK, delete=False) as output:
        json.dump(report, output, indent=2, allow_nan=False)
    Path(output.name).replace(path)
    print(path.relative_to(ROOT))


if __name__ == "__main__":
    main()
