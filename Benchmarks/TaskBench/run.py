#!/usr/bin/env python3
"""Build the pinned Task Bench subset, compare graph evidence and measure locally."""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/taskbench"
SOURCE = OUT / "upstream"
PIN = "36aa7770655213789a1e46104397a42d0b0bbba8"
URL = "https://github.com/StanfordLegion/task-bench.git"
OMP = OUT / "openmp"
HOST = OUT / "artifacts/bin/TaskBench/release/TaskBench"
SHAPES = [(name, 8, 16) for name in (
    "trivial", "stencil_1d", "stencil_1d_periodic", "dom", "tree", "fft",
    "all_to_all", "nearest", "spread", "random_nearest")]
SHAPES.insert(1, ("no_comm", 1, 128))
ENV = dict(os.environ, DOTNET_PROCESSOR_COUNT="2", DOTNET_TieredCompilation="0",
           OMP_NUM_THREADS="2", OMP_DYNAMIC="FALSE", OMP_THREAD_LIMIT="2")


def run(*args, cwd=ROOT):
    return subprocess.check_output(list(map(str, args)), cwd=cwd, text=True, env=ENV)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def build(scheduler):
    OUT.mkdir(exist_ok=True, parents=True)
    if not (SOURCE / ".git").exists():
        run("git", "init", "-q", SOURCE)
    if not (SOURCE / "core/core.cc").exists():
        run("git", "fetch", "-q", "--depth=1", URL, PIN, cwd=SOURCE)
        run("git", "checkout", "--detach", "-q", PIN, cwd=SOURCE)
    require(run("git", "rev-parse", "HEAD", cwd=SOURCE).strip() == PIN and
            not run("git", "status", "--porcelain", cwd=SOURCE), "Unexpected upstream revision or edits")
    core = SOURCE / "core"
    # Explicit flags, separate translation units, no LTO or NDEBUG.
    flags = ["-O3", "-std=c++11", "-fPIC", "-I", core]
    obj = []
    for name in ["core.cc", "core_kernel.cc", "timer.cc", "core_random.c", "siphash.c"]:
        obj.append(OUT / (name + ".o"))
        cc = ["c++", *flags] if name.endswith(".cc") else ["cc", "-O3", "-std=c11", "-fPIC"]
        run(*cc, "-c", core / name, "-o", obj[-1])
    omp_flags = ["-fopenmp"]
    lib = ["-shared", HOST.parent / "libtbbridge.so"]
    if sys.platform == "darwin":
        prefix = os.environ.get("LIBOMP_PREFIX") or run("brew", "--prefix", "libomp").strip()
        omp_flags = ["-Xpreprocessor", "-fopenmp", "-I", prefix + "/include",
                     "-L", prefix + "/lib", "-lomp"]
        lib = ["-dynamiclib", HOST.parent / "libtbbridge.dylib"]
    run("c++", *flags, SOURCE / "openmp/main.cc", *obj, *omp_flags, "-o", OMP)
    try:
        run("dotnet", "build", HERE / "TaskBench.csproj", "-c", "Release", "-m:2",
            "--artifacts-path", OUT / "artifacts", "-p:UseSharedCompilation=false",
            f"-p:WithScheduler={str(scheduler).lower()}")
    except subprocess.CalledProcessError as e:
        print(e.output, file=sys.stderr)
        raise
    run("c++", *flags, HERE / "bridge.cc", *obj, lib[0], "-o", lib[1])


def upstream(shape, iterations, workers, verbose=False):
    name, w, t = shape
    return [OMP, "-type", name, "-width", w, "-steps", t, "-kernel",
            "compute_bound" if iterations else "empty", "-iter", iterations,
            "-worker", workers] + (["-vv"] if verbose else [])


def field(out, key, convert=int):
    return convert(re.search(r"^\s*" + key + r"\s+(\S+)", out, re.M)[1])


def compare(shape, reference, document):
    """Reconstruct both directions from OpenMP -vv independently of bridge.cc."""
    forward, reverse = {}, []
    for line in reference.splitlines():
        line = line.strip()
        if line.startswith("Timestep "):
            t = int(line.split()[1])
        elif line in ("Dependencies:", "Reverse Dependencies:"):
            backwards = line.startswith("Reverse")
        elif line.startswith("Point "):
            label, data = line.split(":")
            x = int(label.split()[1])
            neighbors = list(map(int, data.split()))
            if backwards:
                reverse.extend([((t - 1, x), (t, y)) for y in neighbors])
            else:
                forward[t, x] = [(t - 1, y) for y in neighbors]
    edges = [(prev, pos) for pos, deps in forward.items() for prev in deps]
    require(sorted(edges) == sorted(reverse), "asymmetric upstream listing")
    n = len(forward)
    require(n == field(reference, "Total Tasks") and len(edges) == field(reference, "Total Dependencies"),
            "inconsistent upstream totals")
    require(document["schema"] == "monad.computation.v1", "unexpected schema")
    export, = document["exports"]
    plan = export["plan"]
    require(export["name"] == "_".join(map(str, shape)), "wrong export")
    require(len(plan["steps"]) == n + 1 and plan["roots"] == [n + 1] and plan["result"] == n + 1,
            "wrong completion")
    ids = {pos: i for i, pos in enumerate(forward, 1)}
    sinks = sorted(set(ids.values()) - {ids[src] for src, _ in edges})
    for i, step in enumerate(plan["steps"], 1):
        a = step["activity"]
        require(a["id"] == i and a["effect"] == "pure" and a["type"] == "int" and
                not a["guards"] and step["previous"] is None, f"bad slot {i}")
        if i == n + 1:
            require(a["form"] == "constant" and a["literal"] == 0 and a["after"] == sinks
                    and not a["inputs"], "wrong sinks")
        else:
            pos = tuple(map(int, re.fullmatch(r"p(\d+)_(\d+)", a["name"]).groups()))
            require(a["form"] == "apply" and ids[pos] == i and not a["after"] and
                    a["inputs"] == [ids[src] for src in forward[pos]], f"dependency mismatch {pos}")
    return dict(tasks=n, edges=len(edges), sinks=len(sinks))


def check(shape):
    key = "-".join(map(str, shape))
    ref = OUT / "reference" / (key + ".txt")
    plan = OUT / "plans" / (key + ".json")
    ref.parent.mkdir(exist_ok=True)
    plan.parent.mkdir(exist_ok=True)
    listing = run(*upstream(shape, 0, 2, True))
    data = run(HOST, "check", *shape, 0, 1, 1)
    result = compare(shape, listing, json.loads(data))
    ref.write_text(listing)
    plan.write_text(data)
    return dict(**result, planSha256=sha(plan), listingSha256=sha(ref))


def measure_a(shape, it, samples, expected):
    batch = max(1, min(24, 8192 // max(it, 1)))
    row = json.loads(run(HOST, "measure", *shape, it, samples, batch))
    require(all(row[k] == expected[k] for k in ("tasks", "edges")), "wrong measured graph")
    row["medianNsPerPoint"] = {
        k: statistics.median(v) * 1e9 / row["frequency"] / batch / row["tasks"]
        for k, v in row["ticks"].items()
    }
    return row


def measure_b(shape, it, samples, expected, scheduler):
    commands = {"omp1": upstream(shape, it, 1), "omp2": upstream(shape, it, 2),
                ("cpu2" if scheduler else "planLevels2"): [HOST, "once", *shape, it, 1, 1]}
    wall = {k: [] for k in commands}
    inner = {"omp1": [], "omp2": []}
    for s in range(samples + 1):
        keys = list(commands)
        for i in range(len(keys)):
            key = keys[(i + s) % len(keys)]
            start = time.perf_counter_ns()
            out = run(*commands[key])
            duration = time.perf_counter_ns() - start
            if key in inner:
                require(field(out, "Total Tasks") == expected["tasks"] and
                        field(out, "Total Dependencies") == expected["edges"] and
                        field(out, "Iterations:") == it, "wrong OpenMP workload")
                if s:
                    inner[key].append(field(out, "Elapsed Time", float))
            else:
                require(int(out) == expected["tasks"], "wrong point count")
            if s:
                wall[key].append(duration)
    return dict(wallNs=wall, openmpReportedSeconds=inner,
                medianWallNs={k: statistics.median(v) for k, v in wall.items()})


def thresholds(rows, scheduler):
    # Discrete, median-based variant of the relative efficiency in chart_metg.py.
    # Include serial chain results, for which two requested workers can never overlap.
    variants = {"nativeSerial": 1, "planSerial": 1, "planLevels2": 2, "interpreterSync": 1}
    if scheduler:
        variants.update(cpu1=1, cpu2=2)
    variants.update(omp1=1, omp2=2)
    results = {}
    for key, workers in variants.items():
        times = {}
        for a, b in rows:
            it = a["iterations"]
            if it == 0:
                continue
            if key.startswith("omp"):
                ns = statistics.median(b["openmpReportedSeconds"][key]) * 1e9 / a["tasks"]
            else:
                ns = a["medianNsPerPoint"][key]
            require(ns > 0, "nonpositive elapsed time")
            times[it] = workers * ns
        coarse = max(times)
        efficiency = {it: times[coarse] * it / (coarse * ns) for it, ns in times.items()}
        above = min((i for i, e in efficiency.items() if e >= 0.5), key=times.get)
        status = ("noisy" if max(efficiency.values()) >= 1.5 else
                  "unbracketed" if min(efficiency.values()) >= 0.5 else "observed")
        results[key] = dict(relativeEfficiency=efficiency, status=status,
                            iterations=above if status == "observed" else None,
                            workerNsPerPoint=times[above] if status == "observed" else None)
    return results


def sources(scheduler):
    paths = [HERE / f for f in ("Program.cs", "bridge.cc", "TaskBench.csproj", "run.py")]
    paths += [ROOT / "Experiments" / f for f in (
        "Computation/Plan.cs", "Computation/PlanDocument.cs", "PlanRunner/Interpreter.cs")]
    result = {str(p.relative_to(ROOT)): sha(p) for p in paths}
    if scheduler:
        project = HERE / os.environ.get("SchedulerProject", "../Scheduler/Scheduler.csproj")
        result["Benchmarks/Scheduler/CpuPlan.cs"] = sha(project.with_name("CpuPlan.cs"))
    return result


def machine():
    cpu = platform.processor()
    if sys.platform == "darwin":
        cpu = run("sysctl", "-n", "machdep.cpu.brand_string").strip()
        ram = int(run("sysctl", "-n", "hw.memsize"))
        os_version = platform.mac_ver()[0]
        omp = next(line.split("(", 1)[1].strip(")") for line in run("otool", "-L", OMP).splitlines()
                   if "libomp" in line and "(" in line)
    else:
        cpu = next((s.split(":")[1].strip() for s in Path("/proc/cpuinfo").read_text().splitlines()
                    if s.startswith("model name")), cpu)
        ram = os.sysconf("SC_PHYS_PAGES") * os.sysconf("SC_PAGE_SIZE")
        os_version = platform.release()
        omp = next(line.split()[0] for line in run("ldd", OMP).splitlines()
                   if "libgomp" in line or "libomp" in line)
    return dict(system=sys.platform, osVersion=os_version, arch=platform.machine(), cpu=cpu, openmp=omp,
                logicalCPUs=os.cpu_count(), memoryBytes=ram, loadAverage=os.getloadavg(),
                cxx=run("c++", "--version").splitlines()[0], dotnet=run("dotnet", "--version").strip(),
                python=platform.python_version(), controls={k: ENV[k] for k in (
                    "DOTNET_PROCESSOR_COUNT", "DOTNET_TieredCompilation", "OMP_NUM_THREADS",
                    "OMP_DYNAMIC", "OMP_THREAD_LIMIT")})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="validate every shape without timings")
    parser.add_argument("--scheduler", action="store_true", help="include Benchmarks/Scheduler")
    parser.add_argument("--samples", type=int, default=7)
    args = parser.parse_args()
    require(args.samples >= 3, "use at least three samples")
    build(args.scheduler)
    evidence = dict(upstream=URL, commit=PIN, snapshotBase="9b6188d", machine=machine(),
                    command=["python3", "Benchmarks/TaskBench/run.py", *sys.argv[1:]],
                    utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                    exploratory=True, scheduler=args.scheduler, graphs={}, A=[], B=[], thresholds={},
                    sourceSha256=sources(args.scheduler),
                    protocol=dict(A="warm graph, 3 warmups after audit, rotated batches",
                                  B="fresh process, 1 discarded per variant, rotated",
                                  kernel="0 = empty, positive = compute_bound iterations",
                                  threshold="50% of each variant's 16384-iteration median throughput",
                                  nativeFlags="-O3 -fPIC -std=c++11, C11, assertions enabled, no LTO",
                                  managedFlags="Release, tiering disabled, scheduler default grain 1"))
    for shape in SHAPES:
        key = "-".join(map(str, shape))
        evidence["graphs"][key] = check(shape)
        print("verified", key, flush=True)
    if not args.check:
        for shape in SHAPES:
            key = "-".join(map(str, shape))
            expected = evidence["graphs"][key]
            primary = shape in SHAPES[:3]
            sweep = [0, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384]
            pairs = []
            for it in (sweep if primary else [0, 2048]):
                row = measure_a(shape, it, args.samples, expected)
                evidence["A"].append(dict(graph=key, iterations=it, **row))
                if primary:
                    b = measure_b(shape, it, args.samples, expected, args.scheduler)
                    evidence["B"].append(dict(graph=key, iterations=it, **b))
                    pairs.append((dict(iterations=it, **row), b))
            if primary:
                evidence["thresholds"][key] = thresholds(pairs, args.scheduler)
            print("measured", key, flush=True)
    evidence["loadAverageEnd"] = os.getloadavg()
    require(evidence["sourceSha256"] == sources(args.scheduler), "source changed during run")
    path = OUT / ("checks.json" if args.check else "evidence.json")
    path.write_text(json.dumps(evidence, indent=2, allow_nan=False) + "\n")
    print(path.relative_to(ROOT))


if __name__ == "__main__":
    main()
