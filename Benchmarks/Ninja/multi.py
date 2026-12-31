"""Run real Ninja repeatedly on one two-output edge and its consumers."""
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

from multi_oracle import ALL, CASES, FILES, verify

HERE = Path(__file__).resolve().parent
TMP = HERE.parents[1] / "tmp"
# Name, new decimal spelling (None keeps the original file), stop after output.
STEPS = (
    ("cold-fault", "12", "high"),
    ("cold-retry", None, ""),
    ("noop", None, ""),
    ("low-only", "13", ""),
    ("high-only", "23", ""),
    ("spelling", "023", ""),
    ("restat-noop", None, ""),
    ("mixed-fault", "45", "high"),
    ("mixed-retry", None, ""),
    ("mixed-noop", None, ""),
    ("pair-fault", "67", "low"),
    ("pair-retry", None, ""),
    ("pair-noop", None, ""),
    ("both", "89", ""),
    ("final-noop", None, ""),
)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def snapshot(folder):
    result = {}
    for name in FILES:
        path = folder / name
        if path.exists():
            stat = path.stat()
            result[name] = (path.read_bytes(), stat.st_ino, stat.st_mtime_ns)
    return result


def edit(path, spelling):
    latest = max(p.stat().st_mtime_ns for p in path.parent.iterdir())
    path.write_text(spelling + "\n", encoding="ascii")
    deadline = time.monotonic() + 4
    while path.stat().st_mtime_ns <= latest:
        if time.monotonic() >= deadline:
            raise RuntimeError("input timestamp did not advance")
        time.sleep(0.002)
        path.touch()


def launch(ninja, folder, jobs, step):
    name, spelling, stop = step
    source = folder / "number"
    if spelling is not None:
        edit(source, spelling)
    original = (source.read_bytes(), source.stat().st_mtime_ns)
    before = snapshot(folder)
    trace = folder / f"{name}.trace"
    trace.touch(exist_ok=False)
    log = folder / ".ninja_log"
    prior = log.read_bytes() if log.exists() else b""
    env = dict(os.environ, BENCH_PYTHON=sys.executable, MULTI_STOP=stop,
               MULTI_EVENTS=trace.name, LC_ALL="C")
    env.pop("MAKEFLAGS", None)

    cpu0 = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    process = subprocess.run([ninja, "-j", str(jobs), "result"], cwd=folder,
                             env=env, capture_output=True, timeout=30)
    wall = time.perf_counter_ns() - start
    cpu1 = resource.getrusage(resource.RUSAGE_CHILDREN)
    user = round((cpu1.ru_utime - cpu0.ru_utime) * 1e9)
    system = round((cpu1.ru_stime - cpu0.ru_stime) * 1e9)

    if (source.read_bytes(), source.stat().st_mtime_ns) != original:
        raise ValueError(f"{name} action changed input")
    after = snapshot(folder)
    events = [line.split() for line in trace.read_text().splitlines()]
    current = log.read_bytes() if log.exists() else b""
    if not current.startswith(prior) or any(folder.glob("*.new")):
        raise ValueError(f"{name} log replaced or staging file left behind")
    logged = [line.split("\t")[3] for line in current[len(prior):].decode().splitlines()
              if not line.startswith("# ninja log v")]
    try:
        peak = verify(name, jobs, process.returncode, events, before, after, logged)
    except ValueError as error:
        raise ValueError(f"{error}. Ninja output {process.stdout[:400]!r} {process.stderr[:400]!r}") from error
    starts = [e[0] for e in events if e[1] == "start"]
    blocked = list(ALL[1:]) if process.returncode else []
    skipped = [a for a in ALL if a not in starts and a not in blocked]
    return dict(name=name, number=original[0].decode("ascii").strip(), edited=spelling is not None,
                stop_after=stop or None, exit=process.returncode, events=events,
                logged=logged, starts=starts, skipped=skipped, blocked=blocked, peak_active=peak,
                disk={k: after[k][0].decode("ascii") if k in after else None for k in FILES},
                wall_ns=wall, cpu_ns=user + system, user_ns=user, system_ns=system)


def history(ninja, work, jobs, trial):
    folder = work / f"j{jobs}-{trial}"
    folder.mkdir()
    shutil.copyfile(HERE / "multi.ninja", folder / "build.ninja")
    shutil.copyfile(HERE / "multi_action.py", folder / "multi_action.py")
    steps = [launch(ninja, folder, jobs, step) for step in STEPS]
    return dict(jobs=jobs, trial=trial, steps=steps,
                starts=sum(len(s["starts"]) for s in steps),
                skipped=sum(len(s["skipped"]) for s in steps),
                blocked=sum(len(s["blocked"]) for s in steps))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ninja", default=os.environ.get("NINJA", "ninja"))
    parser.add_argument("--repeat", type=int, default=4, help="fresh histories per job limit")
    args = parser.parse_args()
    executable = shutil.which(args.ninja)
    if not executable or args.repeat < 1:
        parser.error("provide --ninja PATH and a positive repeat count")
    if tuple(CASES) != tuple(s[0] for s in STEPS):
        raise ValueError("scenario list differs from oracle")
    ninja = Path(executable).absolute()
    version = subprocess.check_output([ninja, "--version"], text=True, timeout=10).strip()
    TMP.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="ninja-multi-", dir=TMP))
    print(work.relative_to(TMP.parent), version, flush=True)
    histories = [history(ninja, work, jobs, trial) for trial in range(args.repeat)
                 for jobs in ((1, 2) if trial % 2 == 0 else (2, 1))]
    medians = []
    for jobs in (1, 2):
        for index, name in enumerate(CASES):
            samples = [h["steps"][index] for h in histories if h["jobs"] == jobs]
            medians.append(dict(jobs=jobs, name=name,
                                wall_ns=statistics.median(s["wall_ns"] for s in samples),
                                cpu_ns=statistics.median(s["cpu_ns"] for s in samples)))
    files = ("multi.py", "multi_oracle.py", "multi_action.py", "multi.ninja")
    evidence = dict(schema="give.ninja.multi.v1", scope="B whole process", exploratory=True,
                    generated=True, ninja=version, ninja_sha256=digest(ninja),
                    python=platform.python_version(), platform=[platform.system(), platform.machine()],
                    sources={f: digest(HERE / f) for f in files},
                    repeats=args.repeat, histories=histories, medians=medians)
    output = work / "evidence.json"
    output.write_text(json.dumps(evidence, indent=2) + "\n")
    print("PASS", len(histories) * len(STEPS), "launches", output.relative_to(TMP.parent))


if __name__ == "__main__":
    main()
