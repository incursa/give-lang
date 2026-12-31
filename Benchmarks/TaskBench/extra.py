#!/usr/bin/env python3
"""Reference-only OpenMP checks. Run after run.py --check, without rebuilding.

    python3 -B Benchmarks/TaskBench/extra.py

Task Bench supplies both kernels and the random_uniform primitive. No plan runs
here. The current bridge binds only empty and compute_bound. Memory work needs
initialized, non-shared worker scratch and sample configuration. Imbalance needs
a kernel selector and imbalance parameter. Keep these results internal per the
authors' publication request. Total Bytes and FLOPs are upstream work estimates,
not hardware counters, physical DRAM traffic or numerical output checksums.
"""
import ctypes
import datetime
import json
import math
import statistics
import sys
import time

sys.dont_write_bytecode = True
import run as tb

SHAPE = ("stencil_1d", 8, 16)
TASKS = 128
SAMPLES = 9
LIB = tb.HOST.parent / ("libtbbridge.dylib" if sys.platform == "darwin" else "libtbbridge.so")


def expected_iterations(scale):
    # Recompute the per-coordinate work from the pinned core's C random primitive.
    uniform = ctypes.CDLL(str(LIB)).random_uniform
    uniform.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
    uniform.restype = ctypes.c_double
    counts = []
    for t in range(16):
        for x in range(8):
            seed = (ctypes.c_long * 3)(0, t, x)
            value = uniform(seed, ctypes.sizeof(seed))
            counts.append(math.floor((1 + (value - 0.5) * scale) * 2048 + 0.5))
    tb.require(min(counts) >= 0 and min(counts) < max(counts), "invalid iteration spread")
    return counts


def case(scratch, scale):
    kernel = "memory_bound" if scratch else "load_imbalance"
    iterations = 16 if scratch else 2048
    counts = [] if scratch else expected_iterations(scale)
    expected = {"Time Steps:": 16, "Max Width:": 8, "Dependence Type:": SHAPE[0],
                "Type:": kernel, "Iterations:": iterations, "Samples:": 16,
                "Scratch Bytes:": scratch, "Output Bytes:": 16, "Imbalance:": scale,
                "Total Tasks": TASKS, "Total Dependencies": (16 - 1) * (3 * 8 - 2),
                "Total Bytes": TASKS * scratch * iterations // 16,
                "Total FLOPs": 128 * sum(counts) + 64 * len(counts)}
    args = ["-type", SHAPE[0], "-width", 8, "-steps", 16, "-kernel", kernel, "-iter",
            iterations, "-sample", 16, "-scratch", scratch, "-imbalance", scale]
    rows = {w: {"wallNs": [], "openmpSeconds": []} for w in (1, 2)}
    for trial in range(SAMPLES + 1):
        for workers in ((1, 2) if trial % 2 == 0 else (2, 1)):
            start = time.perf_counter_ns()
            text = tb.run(tb.OMP, *args, "-worker", workers)
            wall = time.perf_counter_ns() - start
            for label, value in expected.items():
                observed = tb.field(text, label, type(value))
                tb.require(value == observed, f"{label} expected {value}, got {observed}")
            elapsed = tb.field(text, "Elapsed Time", float)
            tb.require(math.isfinite(elapsed) and elapsed > 0, "invalid OpenMP time")
            if trial:
                rows[workers]["wallNs"].append(wall)
                rows[workers]["openmpSeconds"].append(elapsed)
    for row in rows.values():
        row["medianWallNs"] = statistics.median(row["wallNs"])
        row["medianOpenmpSeconds"] = statistics.median(row["openmpSeconds"])
    return dict(args=args, verified=expected, iterationsByPoint=counts, byWorkerCount=rows)


def main():
    tb.require(tb.OMP.is_file() and LIB.is_file(), "First run Benchmarks/TaskBench/run.py --check")
    tb.require(tb.run("git", "rev-parse", "HEAD", cwd=tb.SOURCE).strip() == tb.PIN,
               "unexpected upstream revision")
    evidence = dict(upstream=tb.URL, commit=tb.PIN, machine=tb.machine(), referenceOnly=True,
                    utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                    openmpSha256=tb.sha(tb.OMP), librarySha256=tb.sha(LIB),
                    scriptSha256=tb.sha(tb.HERE / "extra.py"), driverSha256=tb.sha(tb.HERE / "run.py"),
                    samples=SAMPLES, warmupProcesses=1, exploratory=True,
                    protocol="Fresh processes alternating -worker 1/2, internal OpenMP and process clocks",
                    cases=[case(8192, 0.0), case(1048576, 0.0), case(0, 1.0), case(0, 2.0)])
    path = tb.OUT / "extra.json"
    path.write_text(json.dumps(evidence, indent=2, allow_nan=False) + "\n")
    print(path.relative_to(tb.ROOT))


if __name__ == "__main__":
    main()
