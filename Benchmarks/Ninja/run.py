"""Measure real Ninja invocations over generated, independent incremental histories."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import resource
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

from oracle import SCENARIOS, verify

HERE = Path(__file__).resolve().parent
TMP = HERE.parents[1] / "tmp"
TARGETS = ("common", "left", "right", "total")
EDITS = {
    "clean": {"seed.in": "5", "left.in": "2", "right.in": "3"},
    "left-change": {"left.in": "4"},
    "shared-change": {"seed.in": "7"},
    "restat": {"seed.in": "007"},
    "failure": {"right.in": "4"},
}


def find_ninja(explicit=None):
    local = TMP / "ninja-tool/bin/ninja"
    candidate = explicit or os.environ.get("NINJA") or (str(local) if local.is_file() else "ninja")
    binary = shutil.which(candidate)
    if not binary:
        raise FileNotFoundError("Ninja unavailable, see README.md for isolated installation")
    return Path(binary).absolute()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def snapshot(folder):
    result = {}
    for name in TARGETS:
        path = folder / name
        if path.exists():
            stat = path.stat()
            result[name] = (path.read_bytes(), stat.st_ino, stat.st_mtime_ns)
    return result


def edit(path, value, previous):
    path.write_bytes(f"{value}\n".encode("ascii"))
    # Require an observed timestamp transition. Never infer one from a delay.
    deadline = time.monotonic() + 4
    while path.stat().st_mtime_ns <= previous:
        if time.monotonic() >= deadline:
            raise RuntimeError(f"filesystem did not advance mtime for {path.name}")
        time.sleep(0.002)
        path.touch()


def log_targets(folder):
    # This tiny history stays below Ninja's log compaction threshold.
    path = folder / ".ninja_log"
    if not path.exists():
        return []
    lines = path.read_text().splitlines()
    if not lines or not lines[0].startswith("# ninja log v"):
        raise ValueError("unrecognized Ninja log format")
    return [line.split("\t")[3] for line in lines[1:]]


def run_case(ninja, folder, jobs, case):
    before = snapshot(folder)
    prior_log = log_targets(folder)
    previous = max((f.stat().st_mtime_ns for f in folder.iterdir()), default=0)
    edits = EDITS.get(case.name, {})
    for name, value in edits.items():
        edit(folder / name, value, previous)
    trace = folder / (case.name + ".trace")
    trace.touch(exist_ok=False)
    env = dict(os.environ, BENCH_PYTHON=sys.executable, BENCH_TRACE=trace.name,
               BENCH_FAIL="right" if case.name == "failure" else "", LC_ALL="C")
    env.pop("MAKEFLAGS", None)

    cpu0 = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    process = subprocess.run([ninja, "-j", str(jobs), "total"], cwd=folder,
                             env=env, capture_output=True, timeout=30)
    wall = time.perf_counter_ns() - start
    cpu1 = resource.getrusage(resource.RUSAGE_CHILDREN)
    user = round((cpu1.ru_utime - cpu0.ru_utime) * 1e9)
    system = round((cpu1.ru_stime - cpu0.ru_stime) * 1e9)

    events = [line.split() for line in trace.read_text().splitlines()]
    if any(folder.glob("*.new")):
        raise ValueError(f"{case.name} left a staged file")
    after = snapshot(folder)
    try:
        peak = verify(case, jobs, process.returncode, events, before, after)
    except ValueError as error:
        raise ValueError(f"{error}. Ninja output {process.stdout[:500]!r} {process.stderr[:500]!r}") from error
    states = {state: [target for target, phase in events if phase == state]
              for state in ("start", "published", "unchanged", "failed")}
    log = log_targets(folder)
    completed = log[len(prior_log):]
    if (log[:len(prior_log)] != prior_log or
            sorted(completed) != sorted(states["published"] + states["unchanged"])):
        raise ValueError(f"{case.name} Ninja log disagrees with action trace")
    blocked = ["total"] if states["failed"] else []
    skipped = [t for t in TARGETS if t not in states["start"] and t not in blocked]
    return dict(scenario=case.name, edits=edits, exit=process.returncode,
                events=events, actions=states, skipped=skipped, blocked=blocked,
                ninja_log_completed=completed, peak_active=peak,
                output={name: data.decode("ascii") for name, (data, _, _) in after.items()},
                wall_ns=wall, user_ns=user, system_ns=system, cpu_ns=user + system)


def history(ninja, work, jobs, index):
    folder = work / f"j{jobs}-{index}"
    folder.mkdir()
    for name in ("build.ninja", "action.py"):
        shutil.copyfile(HERE / name, folder / name)
    steps = [run_case(ninja, folder, jobs, case) for case in SCENARIOS]
    return dict(jobs=jobs, trial=index, steps=steps)


def summarize(histories):
    for jobs in (1, 2):
        for case in SCENARIOS:
            runs = [s for h in histories if h["jobs"] == jobs for s in h["steps"]
                    if s["scenario"] == case.name]
            yield dict(jobs=jobs, scenario=case.name,
                       starts=len(runs[0]["actions"]["start"]), skipped=len(runs[0]["skipped"]),
                       blocked=len(runs[0]["blocked"]),
                       wall_ns=statistics.median(s["wall_ns"] for s in runs),
                       cpu_ns=statistics.median(s["cpu_ns"] for s in runs),
                       peak_active=[s["peak_active"] for s in runs])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ninja", help="path to the Ninja executable")
    parser.add_argument("--repeat", type=int, default=4, help="fresh histories per job limit")
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("expected a positive repeat count")
    try:
        ninja = find_ninja(args.ninja)
    except FileNotFoundError as error:
        parser.error(str(error))
    version = subprocess.check_output([ninja, "--version"], text=True, timeout=10).strip()
    TMP.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="ninja-", dir=TMP))
    print(work.relative_to(TMP.parent), version, flush=True)
    histories = [history(ninja, work, jobs, i) for i in range(args.repeat)
                 for jobs in ((1, 2) if i % 2 == 0 else (2, 1))]
    summary = list(summarize(histories))
    report = dict(schema="give.ninja.v1", scope="B complete process", exploratory=True,
                  workload="generated four-action graph", ninja=version,
                  ninja_sha256=digest(ninja), python=platform.python_version(),
                  host=[platform.system(), platform.release(), platform.machine()],
                  repeats=args.repeat, histories=histories, medians=summary,
                  sources={p.name: digest(p) for p in sorted(HERE.iterdir()) if p.is_file()})
    output = work / "evidence.json"
    output.write_text(json.dumps(report, indent=2) + "\n")
    print("jobs scenario starts skipped blocked wall_ms cpu_ms")
    for row in summary:
        print(row["jobs"], row["scenario"], row["starts"], row["skipped"], row["blocked"],
              round(row["wall_ns"] / 1e6, 3), round(row["cpu_ns"] / 1e6, 3))
    print("PASS", output.relative_to(TMP.parent))


if __name__ == "__main__":
    main()
