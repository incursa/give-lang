"""Build with the .NET 10 SDK, cross-check answers and capture local exploratory timings."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/dynamic"
DLL = OUT / "build/bin/Dynamic/release/Dynamic.dll"
MASK = (1 << 32) - 1
# (rounds, left, right). Generated independently by the masked recurrence below.
VECTORS = [(0, 123456789, 987654321), (1, 2714967881, 248404469),
           (1000, 352297027, 1525081141), (100000, 2034735925, 1608041322),
           (1000000, 1600093042, 2279854461), (8000000, 2190678960, 728102442)]


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def mix(x, n):
    for _ in range(n):
        x ^= (x << 13) & MASK
        x ^= x >> 17
        x ^= (x << 5) & MASK
    return x


def oracle(depth):
    # Independent scalar traversal with arbitrary-precision integer totals.
    todo = [(42, 0, 1)]
    nodes = leaves = work = total = fingerprint = 0
    while todo:
        seed, level, path = todo.pop()
        n = 64 << ((seed >> 13) & 3)
        h = mix(seed, n)
        nodes += 1
        work += n
        total += h
        fingerprint ^= path * h
        if level < depth and h % 4:
            for i in (0, 1):
                todo.append(((2*h + i + 1) & MASK, level + 1, 2*path + i))
        else:
            leaves += 1
    return dict(total=total, nodes=nodes, leaves=leaves, iterations=work, fingerprint=fingerprint)


def invoke(expected, error=None, **options):
    cmd = ["dotnet", str(DLL)]
    for key, value in options.items():
        cmd.extend(["--" + key, str(value)])
    env = dict(os.environ, DOTNET_TieredCompilation="0", DOTNET_PROCESSOR_COUNT=str(options["workers"]))
    result = subprocess.run(cmd, cwd=ROOT, env=env, timeout=90, capture_output=True, text=True)
    if error:
        require(result.returncode == 1 and not result.stdout and error in result.stderr,
                (options, result.stdout, result.stderr))
        return
    require(result.returncode == 0, (options, result.stderr))
    row = json.loads(result.stdout)
    require(all(row[key] == val for key, val in expected.items()), (expected, row))
    require(1 <= row["metrics"]["peak"] <= options["workers"], row)
    require(len(row["evidence"]["samplesNs"]) == options["repeats"], row)
    counts = row["evidence"]["counters"]
    if options["case"] == "pair" and options["mode"] == "plan":
        require(counts["executed"] == 5 and counts["skipped"] == 0, row)
    if options["case"] == "tree" and options["mode"] in ("fresh", "plan"):
        require(counts["executed"] == row["nodes"] * 5 + counts["batches"] and
                counts["skipped"] == row["nodes"] and counts["maxSteps"] == 6*counts["peakBatch"] + 1 and
                counts["peakPending"] <= row["capacity"] and counts["peakBatch"] <= row["width"], row)
        if options["mode"] == "fresh":
            require(counts["plansBuilt"] == counts["batches"], row)
        else:
            require(1 <= counts["plansBuilt"] <= row["width"], row)
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="one sample per case, recompute kernel vectors")
    args = parser.parse_args()
    repeats = 1 if args.check else 5
    OUT.mkdir(exist_ok=True, parents=True)
    subprocess.run(["dotnet", "build", "Benchmarks/Dynamic", "-c", "Release", "-m:2",
                    "--artifacts-path", str(OUT / "build")], check=True, cwd=ROOT, timeout=180)
    rows = []
    variants = [("direct", 1), ("batch", 1), ("batch", 2), ("plan", 1), ("plan", 2)]
    for n, left, right in VECTORS:
        if args.check:
            require((left, right) == (mix(123456789, n), mix(987654321, n)), n)
        expected = dict(rounds=n, left=left, right=right, pair=(left + right) & MASK)
        for mode, workers in variants:
            rows.append(invoke(expected, case="pair", mode=mode, workers=workers, rounds=n, repeats=repeats))

    expected = oracle(20)
    require(expected["total"] > MASK, expected)
    for mode, workers in variants + [("fresh", 1), ("fresh", 2)]:
        rows.append(invoke(expected, case="tree", mode=mode, workers=workers, repeats=repeats))
    for width in (1, 8, 42):
        rows.append(invoke(expected, case="tree", mode="plan", workers=2, width=width, repeats=repeats))

    # Validate exact and over-budget admission, single-lane reuse and partial batches.
    tests = [invoke(expected, case="tree", mode="plan", workers=2, limit=expected["nodes"],
                    width=32, pending=280, repeats=1)]
    for depth, width in [(0, 1), (9, 1), (10, 7), (14, 42)]:
        ref = oracle(depth)
        tests.append(invoke(ref, case="tree", mode="plan", workers=2, depth=depth, width=width,
                            limit=ref["nodes"], repeats=1))
    rejected = [("pending", 1, "Pending capacity"), ("limit", expected["nodes"]-1, "Node budget"),
                ("width", 43, "--width"), ("workers", 3, "--workers"), ("depth", 23, "--depth"),
                ("pending", 279, "Pending capacity")]
    for key, value, message in rejected:
        options = dict(case="tree", workers=1, mode="plan", repeats=1)
        options[key] = value
        invoke({}, error=message, **options)

    files = [*HERE.glob("*.cs"), HERE / "Dynamic.csproj", Path(__file__).resolve(),
             ROOT / "Experiments/Computation/Plan.cs"]
    report = dict(schema="dynamic.experiment.v1", source="original synthetic workload; no upstream data",
                  sha256={str(p.relative_to(ROOT)): hashlib.sha256(p.read_bytes()).hexdigest() for p in files},
                  platform=platform.platform(), sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                  exploratory=True, check=args.check, treeOracle=expected, cases=rows, extraChecks=tests, rejected=rejected)
    dest = OUT / ("checks.json" if args.check else "evidence.json")
    dest.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"PASS {len(rows)} cases, {len(tests)} boundary trees, {len(rejected)} rejections. {dest.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
