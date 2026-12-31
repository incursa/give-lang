"""Offline independent audit for monad.dedup-roi.v1 reports. Never executes argv."""
import argparse
import json
import math
import random
import re
import statistics
import sys
import zlib
from pathlib import Path

from oracle import PUBLIC, REFERENCE, expected, sha

TREE = "c5f80800b314743b79b39c3e65f5b4e59a95959c"
VARIANTS = {"aot-indexed", "cil-indexed", "aot-partitioned", "cil-partitioned", "cs-partitioned", "native", "cil-window", "cil-owned", "cil-adaptive", "cil-rolling",
            "cil-cooperative", "cs-window", "cs-cooperative", "aot-window",
            "aot-owned", "aot-adaptive", "aot-cooperative", "aot-rolling"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def integer(n, minimum=0):
    return type(n) is int and n >= minimum


def fields(obj, values, label):
    for k, value in values.items():
        require(k in obj and type(obj[k]) is type(value) and obj[k] == value, f"{label}.{k}")


def unique(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs), "duplicate JSON key")
    return obj


def artifacts(doc, root):
    hooks = doc["native_build"]
    fields(hooks, {"revision": REFERENCE, "package_tree": TREE}, "hooks")
    env = doc["environment"]
    fields(env, {"compiler": hooks["compiler"]}, "environment")
    require(env["machine"] and env["os"] and env["zlib"] and env["sdk"] and env["runtimes"]
            and integer(env["logical_cpus"], 1), "environment")
    for load in (env["load_start"], env["load_end"]):
        require(len(load) == 3 and all(type(v) in (float, int) and v >= 0 and math.isfinite(v)
                                       for v in load), "host load")
    warnings = []
    if env["zlib"] != zlib.ZLIB_RUNTIME_VERSION:
        warnings.append("Local zlib differs from native zlib. Byte reproduction is version-sensitive.")
    paths = {}
    for names, parent in [
        (("Dedup.dll", "Monad.Runtime.dll", "DedupRules.dll"), "tmp/dedup/bin"),
        (("compare_roi.py", "run.py", "roi.py"), "Benchmarks/DedupReference"),
        (("clock.c", "hooks.h"), "Benchmarks/DedupReference/roi_hooks"),
        (("serial", "pthreads", "serial-roi", "pthreads-roi"), "tmp/dedup-reference/bin"),
    ]:
        paths.update({name: Path(parent) / name for name in names})
    if any(v.startswith("aot-") for v in doc["variants"]):
        paths["Dedup"] = Path("tmp/dedup-aot/Dedup")
    hashes = doc["artifacts"]
    if "build_script_sha256" in hooks or "clocks" in hooks:
        fields(hooks, dict(build_script_sha256=hashes["roi.py"],
                           clocks=dict(cpu_ns="CLOCK_PROCESS_CPUTIME_ID", wall_ns="CLOCK_MONOTONIC"),
                           makefile_sha256="3af1cb1202a81cecb875ce812f36e50b006205bd8d33d7d204a29cdec7d66a1a"),
               "hooks")
        mbuffer = ("8a27922a1960a272ebd2762efec6f46a71c435346540296c36fd6e216af65627" if hooks["darwin_mutex"]
                   else "3b042156c9a75e1bee21cbab2e10375dcd26dc66f3c275492ebffafa976372e9")
        fields(hooks, {"mbuffer_pthreads_sha256": mbuffer}, "hooks")
    else:
        warnings.append("Early v1 manifest lacks explicit clock and builder pins.")
    if "Dedup" in paths:
        aot = doc["aot_build"]
        fields(aot, dict(native_sha256=hashes["Dedup"]), "AOT")
        fields(aot["dlls"], {n: hashes[n] for n in ("Monad.Runtime.dll", "DedupRules.dll")}, "AOT input")
        host = aot["host"]
        require({"Program.cs", "Roi.cs", "Pipeline.cs", "Codec.cs", "Rabin.cs", "Buffers.cs"} <= host.keys()
                and all(re.fullmatch("[0-9a-f]{64}", h) for h in host.values()), "AOT sources")
        if root is not None:
            local = {p.name: sha(p.read_bytes()) for p in (root / "Benchmarks/Dedup").glob("*.cs")}
            require(host == local, "local AOT host")
        if aot["runtime"] not in env["runtimes"]:
            warnings.append(f"AOT runtime {aot['runtime']} differs from installed CLR versions "
                            f"{env['runtimes']}. Differences cannot be attributed to JIT alone.")
    for name, path in paths.items():
        require(re.fullmatch("[a-f0-9]{64}", hashes.get(name, "")), "artifact " + name)
        if root is not None:
            require(sha((root / path).read_bytes()) == hashes[name], "local artifact " + name)
    for field, names in (("binary_sha256", ("serial-roi", "pthreads-roi")),
                         ("adapter_sha256", ("clock.c", "hooks.h"))):
        fields(hooks[field], {n: hashes[n] for n in names}, field)
    return warnings


def check_row(row, run, variant, block):
    policy = run["cuts"]
    workers = 1 if policy == "serial" else 8
    fields(row, dict(block=block, variant=variant, workers=workers), "row")
    fields(row, {k: run[k] for k in ("chunks", "literals", "output_sha256", "decisions_sha256")}, "row")
    require(integer(row["cpu_ns"]) and integer(row["wall_ns"], 1)
            and integer(row["process_ns"], row["wall_ns"]), "clock nesting")
    details = row["details"]
    fields(details, dict(wall_ns=row["wall_ns"], cpu_ns=row["cpu_ns"]), "timer")
    argv = row["argv"]
    require(isinstance(argv, list) and argv and all(isinstance(a, str) for a in argv), "argv")
    if variant == "native":
        require(Path(argv[0]).name == policy + "-roi" and argv[1:] == [
            "-c", "-p", "-t", "1" if workers == 1 else "2", "-i", "in.dat", "-o", "out.ddp"],
            "native command")
        return
    engine, schedule = variant.split("-")
    mode = "cs" if engine == "cs" else "cil"
    if engine == "aot":
        require(Path(argv[0]).name == "Dedup", "AOT command")
        tail = argv[1:]
    else:
        require(len(argv) > 1 and argv[0] == "dotnet" and Path(argv[1]).name == "Dedup.dll", "CLR command")
        tail = argv[2:]
    require(tail == ["roi", "--input", "in.dat", "--output", "out.ddp", "--mode", mode,
                     "--cuts", policy, "--workers", str(workers), "--window", "64", "--schedule", schedule],
            "managed command")
    fields(details, dict(track="roi", mode=mode, cuts=policy, workers=workers, window=64, schedule=schedule,
                         input_bytes=run["input_bytes"], output_bytes=run["output_bytes"],
                         chunks=run["chunks"], unique=run["literals"], duplicates=run["duplicates"],
                         compressions=run["literals"]), "managed")
    for key, cap in (("peak_workers", workers), ("peak_in_flight", min(run["chunks"], 64)),
                     ("peak_reserved_bytes", 128 << 20)):
        require(integer(details[key], 1) and details[key] <= cap, key)
    require(all(integer(details[k]) for k in ("inline_kernels", "dispatched_kernels", "queued")), "counters")
    kernels = details["inline_kernels"] + details["dispatched_kernels"]
    require(kernels == (0 if schedule in ("window", "indexed", "partitioned") else run["chunks"] + run["literals"]), "kernel work")


def summarize(rows):
    # All processes are fresh. A warmup block cannot warm a later process's JIT.
    measured = [r for r in rows if r["block"] >= 0]
    wall = [r["wall_ns"] for r in measured]
    outer = [r["process_ns"] for r in measured]
    return dict(measured=len(measured), median_wall_ns=statistics.median(wall),
                median_cpu_ns=statistics.median(r["cpu_ns"] for r in measured),
                median_process_ns=statistics.median(outer),
                median_outside_ns=statistics.median(p - w for p, w in zip(outer, wall)),
                min_wall_ns=min(wall), max_wall_ns=max(wall))


def audit(doc, directory, root=None):
    fields(doc, dict(schema="monad.dedup-roi.v1", reference=REFERENCE, track="B", seed=22,
                     warmup_blocks=1), "protocol")
    require(integer(doc["repeat"], 1), "repeat")
    require(doc["verification"] == "every archive byte-matched to uninstrumented native and decoded outside ROI",
            "verification boundary")
    require(all(t in doc["timing"] for t in ("fresh processes", "preloaded input", "output creation through close")),
            "timing boundary")
    for key, choices in (("cases", set(PUBLIC) | {"mixed", "aligned", "unique", "zeros"}),
                         ("cuts", {"serial", "pthreads"}), ("variants", VARIANTS)):
        values = doc[key]
        require(isinstance(values, list) and values and len(set(values)) == len(values)
                and set(values) <= choices, "invalid " + key)
    variants = doc["variants"]
    require({"native", "cil-window"} <= set(variants), "mandatory variants")
    warnings = artifacts(doc, root)
    combinations = [(name, cuts) for name in doc["cases"] for cuts in doc["cuts"]]
    require(len(doc["runs"]) == len(combinations), "missing or repeated case")
    rng = random.Random(doc["seed"])
    result = []
    for run, (name, cuts) in zip(doc["runs"], combinations):
        fields(run, dict(case=name, cuts=cuts), "run")
        oracle = expected(name, cuts, directory)
        fields(run, oracle, "oracle")
        rows = run["rows"]
        require(len(rows) == (doc["repeat"] + 1) * len(variants), "block size")
        stream = iter(rows)
        for block in range(-1, doc["repeat"]):
            order = variants.copy()
            rng.shuffle(order)
            for variant in order:
                check_row(next(stream), run, variant, block)
        summaries = {v: summarize([r for r in rows if r["variant"] == v]) for v in variants}
        result.append(dict(case=name, cuts=cuts, **oracle, variants=summaries))
    return dict(status="checked", exploratory=True, warnings=warnings, launches=sum(len(r["rows"]) for r in doc["runs"]),
                artifacts_rehashed=root is not None, python_zlib=zlib.ZLIB_RUNTIME_VERSION, runs=result)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("--controls", action="store_true", help="also challenge copies of this report")
    parser.add_argument("--inputs", type=Path, default=Path("tmp/dedup-reference/inputs"))
    parser.add_argument("--artifacts-root", type=Path, help="rehash local build and scripts from this checkout")
    args = parser.parse_args()
    try:
        raw = args.report.read_bytes()
        doc = json.loads(raw, object_pairs_hook=unique)
        json.dumps(doc, allow_nan=False)
        result = audit(doc, args.inputs, args.artifacts_root)
        result["report_sha256"] = sha(raw)
        if args.controls:
            from controls import challenge
            result["rejections"] = challenge(doc, lambda edited: audit(edited, args.inputs))
    except (OSError, TypeError, KeyError, IndexError, AttributeError, ValueError, OverflowError, AssertionError) as e:
        print(json.dumps(dict(status="rejected", reason=str(e))))
        return 1
    print(json.dumps(result, indent=2, allow_nan=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
