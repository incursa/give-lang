"""Preflight a frozen Quote repeat, optionally with an interleaved candidate. No clocks by default."""
import argparse
import fcntl
import gzip
from pathlib import Path
import subprocess

from capture import identity, inputs, match, present, report, require, results, run
from replay import BASELINE, BUNDLE, SHA


def schedule(paired):
    order = ["baseline", "candidate"] if paired else ["baseline"]
    for phase in ("check", "A", "B"):
        for label in (order[::-1] if phase == "B" else order):
            yield label, phase


def ready(work, archive, historical):
    fixed = run.load(work / "pins.json")
    require(identity(work, archive) == fixed, "pinned build drift")
    match(fixed, historical)
    require(fixed["followup"] == historical["pins"]["followup"], "orchestration drift")
    return fixed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--candidate", nargs=2, type=Path, metavar=("WORK", "ARCHIVE"))
    parser.add_argument("--approved-output", type=Path, help="capture into a new directory only after lab approval")
    parser.add_argument("--lock", type=Path)
    parser.add_argument("--hold", type=Path)
    args = parser.parse_args()
    roots = {"baseline": (args.baseline.resolve(), args.archive.resolve())}
    if args.candidate:
        roots["candidate"] = tuple(p.resolve() for p in args.candidate)
    history = report.read_bundle(BUNDLE, SHA)
    pins = {label: ready(*paths, history) for label, paths in roots.items()}
    require(pins["baseline"]["source"]["revision"] == BASELINE, "wrong baseline")
    require(pins["baseline"] == history["pins"], "repeat must use the original pinned binaries")
    if args.candidate:
        require(pins["candidate"]["source"]["revision"] != BASELINE, "candidate needs its own archive ID")
    order = list(schedule(bool(args.candidate)))
    print("PASS plan", order, flush=True)
    dest = args.approved_output
    if not dest:
        return
    require(args.lock and args.lock.is_absolute() and args.lock.is_file() and
            not args.lock.resolve().is_relative_to(run.ROOT), "expected shared lab lock outside the extraction")
    require(args.hold and args.hold.is_file(), "no reservation")
    dest.mkdir()
    raw = {}
    for label, (work, _) in roots.items():
        path = dest / label
        path.mkdir()
        (path / "temp").mkdir()
        for name in ("Quote", "inputs"):
            (path / name).symlink_to(work / name, target_is_directory=True)
        raw[label] = dict(pins=pins[label])
    cases = inputs()
    with args.lock.open("rb") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        require(args.hold.is_file(), "reservation lost")
        cpu = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
        readings = [line for line in cpu.splitlines() if line.startswith(("CPU usage:", "Load Avg:"))]
        run.write(dest / "load.json", readings)
        print(readings, flush=True)
        for label, paths in roots.items():
            require(ready(*paths, history) == pins[label], "drift before capture")
        for label, phase in order:
            require(args.hold.is_file(), "reservation lost")
            run.collect(dest / label, phase, cases)
            rows = run.read_rows(dest / label, phase)
            run.validate(rows, phase, cases)
            raw[label][phase] = rows
        for label, paths in roots.items():
            require(ready(*paths, history) == pins[label], "drift during capture")
    print("RELEASED", flush=True)
    for label, bundle in raw.items():
        summary = present(bundle)
        path = dest / label / "evidence.json.gz"
        with path.open("xb") as file:
            file.write(gzip.compress(run.encode(bundle), mtime=0))
        require(report.read_bundle(path) == bundle, "raw replay mismatch")
        run.write(dest / label / "summary.json", summary)
        print(label, run.digest(path))
    if args.candidate:
        _, _, delta = results.compare(raw["baseline"], raw["candidate"])
        run.write(dest / "comparison.json", delta)


if __name__ == "__main__":
    main()
