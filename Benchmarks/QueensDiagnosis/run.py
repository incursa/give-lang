"""Compare the current prefix emitter, four C# loops and local C controls."""
import argparse
import json
import os
import platform
import re
import statistics
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/queens-diagnosis"
DLL = "tmp/queens-diagnosis/build/bin/QueensDiagnosis/release/QueensDiagnosis.dll"
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parent / "Queens"))
from compare import digest, oracle, require


def execute(cmd, **extra):
    env = os.environ | dict(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0") | extra
    return subprocess.check_output(cmd, text=True, env=env, cwd=ROOT, timeout=90)


def expected(n, variant):
    if variant == "Repeated":
        # A valid depth-d prefix has exactly d blocked symbols. Each of
        # those fails on its own row's last pair during the prefix scan.
        counts, pairs = [1], 0
        for d in range(n):
            pairs += counts[-1] * sum((d - i) * (n - i) for i in range(d))
            counts.append(counts[-1] * (n - d))
    else:
        counts, pairs = oracle(n)
    attempts = n * sum(counts[:-1])
    frontier = counts[3] if n > 3 else 0
    return dict(Solutions=counts[-1], Candidates=attempts, Pairs=pairs,
                Rejected=attempts-sum(counts[1:]), Frontier=frontier, MapThreads=int(frontier > 0))


def managed(n, variant, rounds, *, correctness_only=False, **env):
    row = json.loads(execute(["dotnet", DLL, variant, str(n), str(rounds)], **env))
    require(row["variant"] == variant and row["n"] == n and row["checks"] == 2915
            and row["result"] == expected(n, variant), f"Incorrect {variant} search")
    samples = row["samples"]
    require(len(samples) == 5 * (rounds + 1), "incomplete trial")
    row["medianMs"] = {}
    for engine in ("cil", "bottom", "guard", "hoist", "batch"):
        cells = [s for s in samples if s["engine"] == engine]
        require([s["trial"] for s in cells] == list(range(rounds + 1)), "invalid schedule")
        # On an empty/tiny tree a correctness check can finish within one timer tick.
        # Never include a zero interval in a performance result.
        require(all(s["ticks"] >= 0 for s in cells), "negative duration")
        if correctness_only and any(s["ticks"] == 0 for s in cells):
            row["medianMs"][engine] = None
            continue
        require(all(s["ticks"] > 0 for s in cells), "invalid duration")
        row["medianMs"][engine] = statistics.median(s["ticks"] for s in cells[1:]) * 1000 / row["frequency"]
    return row


def inspect(variant):
    path = OUT / f"{variant}.txt"
    path.write_text("")
    managed(8, variant, 1, DOTNET_JitDisasm="Monad.Generated.PrefixSearch:Visit Control:Visit*",
            DOTNET_JitDisasmDiffable="1", DOTNET_JitStdOutFile=str(path))
    methods = {}
    for section in path.read_text().split("; Assembly listing for method ")[1:]:
        name = section.split("(")[0]
        size = int(re.search(r"Total bytes of code (\d+)", section)[1])
        loop = re.search(r"^ +ldrb .*?^ +ble +G_", section, re.M | re.S)
        methods[name] = dict(bytes=size, firstArm64Loop=(
            re.findall(r"^ +([a-z0-9.]+) +", loop[0], re.M) if loop else None))
    require(len(methods) == 5, "expected five Visit JIT listings")
    return dict(file=path.name, sha256=digest(path), methods=methods)


def native(n, offset, count, rounds):
    name = f"c-{offset}-{count}"
    cmd = ["clang", "-O3", "-std=c11", f"-DOFFSET={offset}", f"-DCOUNT={count}",
           "Benchmarks/QueensDiagnosis/control.c"]
    execute([*cmd, "-o", OUT / name])
    execute([*cmd, "-S", "-o", OUT / (name + ".s")])
    goal = expected(n, "Attacks")
    totals = [goal["Solutions"], count * goal["Candidates"], count * goal["Rejected"], count * goal["Pairs"]]
    values = []
    for line in execute([OUT / name, str(n), str(rounds)]).splitlines():
        *result, ns = map(int, line.split())
        require(result == totals and ns > 0, f"failed local C control {name}")
        values.append(ns)
    require(len(values) == rounds + 1, "missing native samples")
    return dict(command=cmd, n=n, totals=totals, ns=values, medianMs=statistics.median(values[1:])/1e6)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    (OUT / "feed").mkdir(parents=True, exist_ok=True)
    subprocess.run(["dotnet", "build", "Benchmarks/QueensDiagnosis", "-c", "Release", "-m:2",
                    "--source", "tmp/queens-diagnosis/feed", "--artifacts-path", "tmp/queens-diagnosis/build",
                    "--nologo", "-v:q"], cwd=ROOT, env=os.environ | {"DOTNET_PROCESSOR_COUNT": "2"}, check=True)
    variants = ("Attacks", "Offset", "Repeated")
    paths = [HERE / p for p in ("Program.cs", "control.c", "Variants.msf", "QueensDiagnosis.csproj", "run.py")]
    paths += [HERE.parent / "Queens/Rules/Queens.msf", ROOT / "Experiments/Library/Cil.Search.cs",
              ROOT / "Experiments/Library/Cil.Integer.cs", ROOT / DLL]
    data = dict(platform=platform.platform(), processors=os.cpu_count(), sdk=execute(["dotnet", "--version"]).strip(),
                clang=execute(["clang", "--version"]).splitlines()[0], tiering=False, workers=1,
                hashes={str(p.relative_to(ROOT)): digest(p) for p in paths})
    if args.check:
        data["cases"] = [managed(n, v, 1, correctness_only=True) for v in variants for n in [1, 2, 3, 4, 8, 9 if v == "Repeated" else 12]]
    else:
        data["jit"] = {v: inspect(v) for v in variants}
        data["cases"] = [managed(9 if v == "Repeated" else 12, v, 5)
                         for v in (*variants, *reversed(variants))]
    data["native"] = [native(8 if args.check else 12, offset, count, 1 if args.check else 6)
                      for offset in (0, 1) for count in (1, 0)]
    if not args.check:
        data["medians"] = {v: {engine: statistics.median(
            s["ticks"] * 1000 / row["frequency"] for row in data["cases"] if row["variant"] == v
            for s in row["samples"] if s["trial"] and s["engine"] == engine)
            for engine in data["cases"][0]["medianMs"]} for v in variants}
    name = "checks.json" if args.check else "evidence.json"
    (OUT / name).write_text(json.dumps(data, indent=2, allow_nan=False) + "\n")
    for row in data["cases"]:
        print(row["variant"], row["n"], row["medianMs"])
    for row in data["native"]:
        print(row["command"][3:5], row["medianMs"])
    print((OUT / name).relative_to(ROOT))


if __name__ == "__main__":
    main()
