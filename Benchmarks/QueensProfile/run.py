"""Profile one unmodified Queens traversal and two counter-removal controls."""
import argparse
import json
import os
import platform
import re
import statistics
import subprocess
import sys
from datetime import datetime, timezone
from functools import cache
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WORK = ROOT / "tmp/queens-profile"
SOURCE = HERE.parent / "Queens"
DLL = WORK / "build/bin/QueensProfile/release/QueensProfile.dll"
sys.dont_write_bytecode = True
sys.path.insert(0, str(SOURCE))
from compare import oracle, require, digest


def build():
    (WORK / "feed").mkdir(parents=True, exist_ok=True)
    text = (SOURCE / "Program.cs").read_text()
    # Extract declarations only, so the original CLI does not run. Keep the
    # generic traversal byte-for-byte and create controls by deleting increments.
    declarations = text[text.index("enum ActionCode"):]
    search = declarations[declarations.index("static class Search"):]
    for name in ("Pairs", "Candidates", "Rejected"):
        require(search.count(f"counts.{name}++;") == 1, "review upstream traversal before profiling")
    placement = search.replace("counts.Pairs++;", "")
    none = placement.replace("counts.Candidates++;", "").replace("counts.Rejected++;", "")
    generated = WORK / "Traversal.g.cs"
    generated.write_text("#nullable enable\nusing System.Runtime.CompilerServices;\n"
                         "using Monad.Runtime;\nusing Queens;\n" + declarations +
                         placement.replace("class Search", "class NoPairs") +
                         none.replace("class Search", "class NoCounters"))
    subprocess.run(["dotnet", "build", "Benchmarks/QueensProfile", "-c", "Release", "-m:2",
                    "--source", "tmp/queens-profile/feed", "--artifacts-path", "tmp/queens-profile/build",
                    "--nologo", "-v:q"], cwd=ROOT, env=os.environ | {"DOTNET_PROCESSOR_COUNT": "2"}, check=True)


RULES = ("original", "bridge", "delta", "cil")
COUNTERS = ("all", "placement", "none")


@cache
def per_prefix(n):
    # Columns in ascending bit order match the DFS frontier. No traversal
    # code or collision predicate from the managed engines is used here.
    full = (1 << n) - 1
    result = []

    def visit(depth, cols, left, right):
        if depth == n:
            return 1
        count = 0
        free = full & ~(cols | left | right)
        while free:
            bit = free & -free
            free ^= bit
            count += visit(depth + 1, cols | bit, (left | bit) << 1, (right | bit) >> 1)
        if depth == 3:
            result.append(count)
        return count

    require(visit(0, 0, 0, 0) == oracle(n)[0][-1], "independent solver mismatch")
    return result


def valid_ticks(ticks, correctness_only):
    # The N=1 and N=2 correctness searches can start and finish in one clock quantum.
    return type(ticks) is int and (ticks > 0 or (correctness_only and ticks == 0))


def launch(n, workers, rounds, seed, extra=None, *, correctness_only=False):
    env = dict(DOTNET_TieredCompilation="0", DOTNET_PROCESSOR_COUNT=str(workers))
    cmd = ["dotnet", str(DLL.relative_to(ROOT)), *map(str, [n, workers, rounds, seed])]
    data = json.loads(subprocess.check_output(cmd, cwd=ROOT, env=os.environ | env | (extra or {}),
                                              text=True, timeout=180))
    require((data["n"], data["cutoff"], data["workers"], data["rounds"], data["seed"]) ==
            (n, 3, workers, rounds, seed), "unexpected run parameters")
    prefixes = per_prefix(n)
    require(data["byPrefix"] == prefixes, "subtree counts differ")
    counts, pairs = oracle(n)
    candidates = n * sum(counts[:-1])
    rejected = candidates - sum(counts[1:])
    missing = {(i, r, c) for i in range(rounds + 1) for r in RULES for c in COUNTERS}
    for row in data["samples"]:
        key = row["trial"], row["rule"], row["counters"]
        require(key in missing, "unexpected or repeated configuration")
        missing.remove(key)
        require(valid_ticks(row["ticks"], correctness_only), f"invalid duration for N={n} {key}: {row['ticks']}")
        require(row["solutions"] == counts[-1] and
                row["frontier"] == len(prefixes) and
                int(bool(prefixes)) <= row["participants"] <= min(workers, len(prefixes)),
                f"invalid work for N={n} {key}: {row}")
        observed = (row["pairs"], row["candidates"], row["rejected"])
        expected = {"all": (pairs, candidates, rejected), "placement": (0, candidates, rejected),
                    "none": (0, 0, 0)}[row["counters"]]
        require(observed == expected, f"unexpected counters for {key}")
    require(not missing, "incomplete matrix")
    data.update(command=cmd, controls=env)
    return data


def inspect_jit(workers):
    # Use a separate process so diagnostics do not affect timed trials.
    path = WORK / f"jit-{workers}.txt"
    path.write_text("")
    methods = " ".join(f"{name}:{op}*" for name in ("Search", "NoPairs", "NoCounters")
                       for op in ("Visit", "Conflict"))
    launch(8, workers, 1, 28, dict(DOTNET_JitDisasm=methods, DOTNET_JitDisasmDiffable="1",
                             DOTNET_JitStdOutFile=str(path)))
    result = {}
    for block in path.read_text().split("; Assembly listing for method ")[1:]:
        name = block.split("(")[0]
        size = re.search(r"Total bytes of code (\d+)", block)
        if not size:
            continue
        details = dict(bytes=int(size[1]))
        if platform.machine().lower() in ("arm64", "aarch64"):
            details["blrSites"] = len(re.findall(r"^\s*blr\s", block, re.M))
            # ARM64 diagnostic for the first (bounds-check-hoisted) pair loop.
            # Keep the raw listing as the authority if future JITs change shape.
            if ":Conflict[" in name:
                loop = re.search(r"^ +ldrb .*?^ +ble +G_", block, re.M | re.S)
                if loop:
                    details["firstLoop"] = re.findall(r"^ +([a-z0-9.]+) +", loop[0], re.M)
        result[name] = details
    require(result, "JIT listings unavailable (needs CoreCLR with DOTNET_JitDisasm)")
    return dict(file=path.name, methods=result, sha256=digest(path))


def summarize(runs):
    for mode in COUNTERS:
        for rule in RULES:
            cells = [[s["ticks"] * 1000 / data["frequency"] for s in data["samples"]
                      if s["trial"] > 0 and s["rule"] == rule and s["counters"] == mode]
                     for data in runs]
            medians = [statistics.median(c) for c in cells]
            ms = statistics.median(x for cell in cells for x in cell)
            print(f"{mode:10} {rule:9} {ms:8.3f} ms  batches", *(round(m, 3) for m in medians))
            yield dict(rule=rule, counters=mode, median_ms=ms, batch_medians_ms=medians)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--workers", type=int, choices=(1, 2), default=1)
    parser.add_argument("--rounds", type=int, default=4)
    parser.add_argument("--batches", type=int, default=3)
    args = parser.parse_args()
    if not (1 <= args.rounds <= 100 and 1 <= args.batches <= 20):
        parser.error("expected 1..100 rounds and 1..20 batches")
    build()
    plan = json.loads((WORK / "build/obj/QueensProfile/release/MonadSharp/QueensProfile.csproj/compiled/api.json").read_text())
    require(plan["assemblySha256"].lower() == digest(DLL.parent / "QueensRules.dll"), "stale rules")
    require(plan["runtimeSha256"].lower() == digest(DLL.parent / "Monad.Runtime.dll"), "stale runtime")
    require({e["name"] for e in plan["exports"]} == {"Attacks", "Decide"} and
            all(not e["clrImports"] for e in plan["exports"]), "unexpected Queens exports")
    rules = json.loads(subprocess.check_output(["dotnet", DLL, "--rules"], text=True, timeout=30))
    require((rules["triples"], rules["decisions"]) == (1584, 624), "incomplete rule sweep")
    report = dict(started=datetime.now(timezone.utc).isoformat(), arguments=sys.argv[1:],
                  platform=platform.platform(), processors=os.cpu_count(),
                  cpu=(subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
                       if sys.platform == "darwin" else platform.machine()),
                  dotnet=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                  rules=rules, hashes={str(p.relative_to(ROOT)): digest(p) for p in [
                      HERE / "Program.cs", HERE / "run.py", HERE / "QueensProfile.csproj",
                      SOURCE / "Program.cs", SOURCE / "Rules/Queens.msf", SOURCE / "Rules/Queens.msproj.json",
                      SOURCE / "compare.py", HERE.parent / "BOTS/audit.py",
                      WORK / "Traversal.g.cs", DLL, DLL.parent / "QueensRules.dll", DLL.parent / "Monad.Runtime.dll",
                      ROOT / "Experiments/Library/Cil.Integer.cs"]})
    if args.check:
        require(valid_ticks(0, True) and not valid_ticks(0, False) and not valid_ticks(-1, True),
                "invalid clock-resolution policy")
        report["checks"] = [launch(n, w, 1, 28, correctness_only=True)
                            for n, w in [(1, 1), (2, 2), (3, 1), (4, 2), (8, 1), (12, 2)]]
        name = "checks.json"
    else:
        report["jit"] = inspect_jit(args.workers)
        report["scope"] = "Warm full Search.Run, shared host, exploratory, no startup or verification"
        runs = [launch(12, args.workers, args.rounds, 28 + i) for i in range(args.batches)]
        report.update(runs=runs, summary=list(summarize(runs)))
        name = f"profile-{args.workers}.json"
    (WORK / name).write_text(json.dumps(report, indent=2, allow_nan=False) + "\n")
    print((WORK / name).relative_to(ROOT))


if __name__ == "__main__":
    main()
