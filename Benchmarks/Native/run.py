#!/usr/bin/env python3
"""Compile one source via CIL and LLVM, verify, then measure synthetic workloads."""
import argparse
from copy import deepcopy
from functools import lru_cache
import hashlib
import json
import os
from pathlib import Path
import platform
import random
from statistics import median
import struct
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
SRC = Path("Benchmarks/Native")
OUT = Path("tmp/native")
MASK = 0xffffffff
SEEDS = (123456789, 987654321)
SWEEP = {0: 512, 1: 512, 1000: 256, 100000: 32, 1000000: 8, 8000000: 5}
VARIANTS = ["llvm", "cpp", "llvm2", "cpp2"]


def require(ok, message):
    if not ok:
        raise ValueError(message)


def run(*cmd, data=None, status=0):
    proc = subprocess.run(list(map(str, cmd)), text=True, input=data, capture_output=True, timeout=120)
    require(proc.returncode == status, f"{cmd}: exit {proc.returncode}\n{proc.stdout[-1600:]}{proc.stderr[-1600:]}")
    return proc.stdout


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build(work):
    out = work / "artifacts"
    def project(path, *extra):
        run("dotnet", "build", path, "-c", "Release", "-m:1", "--artifacts-path", out.resolve(), *extra)
    project("Experiments/Library")
    project(SRC / "Emitter")
    manifest = SRC / "Rules.msproj.json"
    tool = ["dotnet", out / "bin/Library/release/Monad.Library.dll"]
    plan = work / "plan.json"
    plan.write_text(run(*tool, "plan", manifest))
    run(*tool, "build", manifest, work / "rules")
    project(SRC / "Cil", "-p:RulesDir=" + str((work / "rules").resolve()))
    emitter = ["dotnet", out / "bin/Emitter/release/Emitter.dll", "emit"]
    ll = work / "plan.ll"
    run(*emitter, plan, ll, "--spin-xorshift32")
    run("clang", "-O3", "-Wno-override-module", "-c", ll, "-o", work / "plan.o")
    # Separate translation units and no LTO keep repeated calls opaque to the driver.
    run("clang++", "-std=c++17", "-O3", "-Wall", "-Wextra", "-Werror", "-pthread",
        SRC / "runner.cpp", SRC / "direct.cpp", work / "plan.o", "-o", work / "native")
    return emitter, out / "bin/Cil/release/Cil.dll"


@lru_cache(None)
def spin(x, n):
    for _ in range(n):
        x ^= x << 13 & MASK
        x ^= x >> 17
        x ^= x << 5 & MASK
    return x


def dense(x, key):
    for _ in range(16):
        y = (x * 1664525 + key) & MASK
        x = (y * (y - 17) + 1013904223) & MASK
    return x


def verify(work, emitter, cil):
    plan = json.loads((work / "plan.json").read_text())
    slots = {e["name"]: len(e["plan"]["steps"]) for e in plan["exports"]}
    # Compile the pure exports alone, with no host binding or external calls.
    pure = {**plan, "exports": plan["exports"][:2]}
    selected = work / "pure.json"
    selected.write_text(json.dumps(pure))
    run(*emitter, selected, work / "pure.ll")
    require("call " not in (work / "pure.ll").read_text(), "pure export unexpectedly calls out")
    run("clang", "-O3", "-Wno-override-module", "-c", work / "pure.ll", "-o", work / "pure.o")
    ir = (work / "plan.ll").read_text()
    for name, count in [("Pair", 2), ("Shared", 1), ("Unused", 0)]:
        body = ir.split("define i32 @ms_" + name + "(")[1].split("}")[0]
        require(body.count("call i32 @kernel_spin") == count, "wrong call count for " + name)
    require(ir.count("define i32 @fork_") == 1 and "@fork_Pair(" in ir, "wrong fork target")
    # A legal chain of two kernels is sequential even when the result is their sum.
    chained = deepcopy(plan)
    exports = {e["name"]: e["plan"] for e in chained["exports"]}
    exports["Pair"]["steps"][4]["activity"]["inputs"][0] = 4
    path = work / "chained.json"
    path.write_text(json.dumps(chained))
    run(*emitter, path, work / "chained.ll", "--spin-xorshift32")
    require("@fork_" not in (work / "chained.ll").read_text(), "dependent pair forked")

    rejected = work / "invalid.ll"
    run(*emitter, work / "plan.json", rejected, status=1)  # no implicit Spin mapping
    mutations = [
        ("Dense", 4, {"name": "Div"}), ("Dense", 4, {"effect": "read"}),
        ("Dense", 4, {"type": "text"}), ("Dense", 4, {"after": [1]}),
        ("Dense", 4, {"inputs": [1]}), ("Unused", 3, {"guards": [1]}),
        ("Unused", 3, {"name": "host.Other"}), ("Pair", 0, {"roots": [6, 5]}),
        ("Pick", 6, {"inputs": [5, 5, 3]}),
    ]
    for name, slot, changes in mutations:
        doc = deepcopy(plan)
        target = next(e["plan"] for e in doc["exports"] if e["name"] == name)
        if slot:
            target = target["steps"][slot - 1]["activity"]
        target.update(changes)
        invalid = work / "invalid.json"
        invalid.write_text(json.dumps(doc))
        run(*emitter, invalid, rejected, "--spin-xorshift32", status=1)
    require(not rejected.exists(), "rejected graph emitted output")
    rng = random.Random(19015)
    limits = [0, 1, 0x7fffffff, 0x80000000, MASK]
    vectors = [(x, y, x % 17) for x in limits for y in limits]
    vectors += [(rng.getrandbits(32), rng.getrandbits(32), rng.randrange(257)) for _ in range(256)]
    vectors += [(*SEEDS, n) for n in SWEEP]
    data = "".join(f"{x} {y} {n}\n" for x, y, n in vectors)
    native = run(work / "native", "check", data=data).splitlines()
    managed = run("dotnet", cil, "check", data=data).splitlines()
    for (x, y, n), left, right in zip(vectors, native, managed, strict=True):
        a, b = spin(x, n), spin(y, n)
        expected = [dense(x, y), x if x >= 2**31 else y, (a + b) & MASK, (a * 2) & MASK, x]
        require(list(map(int, left.split())) == [expected[0], *expected], ("native", x, y, n))
        require(list(map(int, right.split())) == expected, ("CIL", x, y, n))
    require(sum(spin(x, 8000000) for x in SEEDS) & MASK == 2918781402, "long oracle")
    policy = None
    if Path("Experiments/Runtime/CpuExecution.cs").is_file():
        policy = run("dotnet", cil, "policy").splitlines()
        require(policy == ["sample", "parallel", "parallel", "parallel", "one-worker"], policy)
    for mode in VARIANTS:
        obj = json.loads(run(work / "native", "pair", mode, 0xffffffff, 42, 333, 1024))
        value = (spin(MASK, 333) + spin(42, 333)) & MASK
        require(obj["pair"] == value and obj["sum"] == (1024 * value & MASK) and
                obj["submitsIncludingWarmup"] == (1025 if mode.endswith("2") else 0), mode)
    return dict(vectors=len(vectors), slots=slots, rejected=1 + len(mutations), cil_policy=policy,
                spin_calls={"Pair": 2, "Shared": 1, "Unused": 0})


def records(work):
    path = work / "records.bin"
    rng = random.Random(152026)
    digest = 2166136261
    rows = 65536
    with path.open("wb") as stream:
        for _ in range(rows):
            x, key = rng.getrandbits(32), rng.getrandbits(32)
            stream.write(struct.pack("<II", x, key))
            digest = ((digest ^ dense(x, key)) * 16777619) & MASK
    return path, dict(rows=rows, digest=digest)


def pair(work, variant, n):
    reps = SWEEP[n]
    value = sum(spin(x, n) for x in SEEDS) & MASK
    expected = dict(rounds=n, pair=value, reps=reps, sum=value * reps & MASK,
                    submitsIncludingWarmup=(reps + 1 if variant.endswith("2") else 0))
    return [work / "native", "pair", variant, *SEEDS, n, reps], expected


def sample(variants, samples, calls, warm):
    rows = {v: [] for v in variants}
    rng = random.Random(202619)
    for _ in range(samples):
        for variant in rng.sample(variants, len(variants)):
            cmd, expected = calls[variant]
            start = time.perf_counter_ns()
            output = run(*cmd)
            elapsed = time.perf_counter_ns() - start
            obj = json.loads(output)
            require(all(obj.get(k) == v for k, v in expected.items()), (variant, obj, expected))
            rows[variant].append(obj["metrics"]["batch_ns"] / obj["reps"] if warm else elapsed)
    return {v: dict(samples_ns=times, median_ns=median(times), checked=calls[v][1]) for v, times in rows.items()}


def harness(args, work, track, calls, input_file):
    for variant, (cmd, expected) in calls.items():
        kernel = track == "A"
        threads = 2 if variant.endswith("2") else 1
        extra = ["--metrics-key", "metrics"] if kernel else []
        units = (expected["reps"] + 1) * expected["rounds"] * 2 if kernel else expected["rows"]
        if variant == "cil":
            for name in ("Cil.dll", "NativeRules.dll", "Monad.Runtime.dll"):
                extra.extend(["--artifact", cmd[1].parent / name])
        run(sys.executable, args.harness, "--track", track, "--variant", variant,
            "--name", "native-spin" if kernel else "native-dense-file",
            "--input", "x32-8m-pair" if kernel else "generated-seed-152026",
            "--input-file", input_file, "--source", args.source,
            "--unit", "steps" if kernel else "records", "--units", units,
            "--workers", threads, "--repeat", args.samples, "--warmup", 1,
            "--expect-json", json.dumps(expected), "--out", work / f"{track}-{variant}.json",
            *extra, "--", *cmd)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="only build and verify")
    parser.add_argument("--samples", type=int, default=5)
    parser.add_argument("--harness", type=Path, help="also run Benchmarks/Harness/run.py")
    parser.add_argument("--source", default="local", help="source label for evidence")
    args = parser.parse_args()
    require(args.samples > 0, "positive sample count required")
    if args.harness:
        args.harness = args.harness.resolve()
    os.chdir(ROOT)
    OUT.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="trial-", dir=OUT)).resolve().relative_to(ROOT)
    emitter, cil = build(work)
    checked = verify(work, emitter, cil)
    print("PASS", checked, flush=True)
    if args.check:
        return
    data, expected = records(work)
    a = {n: {v: pair(work, v, n) for v in VARIANTS} for n in SWEEP}
    b = {v: ([work / "native", "batch", v, data], expected) for v in ("cpp", "llvm")}
    b["cil"] = (["dotnet", cil, "batch", data], expected)
    report = dict(schema="native-experiment.v1", source=args.source, artifacts=str(work),
                  machine=[platform.system(), platform.machine()], clang=run("clang", "--version").splitlines()[0],
                  dotnet=run("dotnet", "--version").strip(), checks=checked, seeds=SEEDS,
                  flags="-O3 no LTO, C++17 -pthread", exploratory=True,
                  sha256={str(p): sha(p) for p in [work/"native", work/"plan.ll", work/"plan.json", data,
                                                    cil, cil.parent/"NativeRules.dll", cil.parent/"Monad.Runtime.dll"]},
                  A={n: sample(VARIANTS, args.samples, calls, True) for n, calls in a.items()},
                  B=sample(list(b), args.samples, b, False))
    if args.harness:
        harness(args, work, "A", a[8000000], work / "plan.json")
        harness(args, work, "B", b, data)
        report["harness"] = {p.name: sha(p) for p in sorted(work.glob("[AB]-*.json"))}
    evidence = OUT / "evidence.json"
    evidence.write_text(json.dumps(report, indent=2) + "\n")
    for n, row in report["A"].items():
        print("A", n, "ns/pair", {v: round(r["median_ns"]) for v, r in row.items()})
    print("B ms/process", {v: round(r["median_ns"] / 1e6, 2) for v, r in report["B"].items()})
    print(evidence, work)


if __name__ == "__main__":
    main()
