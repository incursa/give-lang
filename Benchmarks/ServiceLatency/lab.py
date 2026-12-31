"""Freeze checked binaries, collect an approved exclusive run, or replay from retained raw data."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
from pathlib import Path
import subprocess

from controls import CASES, HERE, IDS, INPUT, check, launch, run
from study import BLOCKS, BUILDS, expected, observe, schedule, summarize
from run import require
import capture
from replay import BASELINE

ROOT = HERE.parents[1]
PROTOCOL = HERE.parent / "ServiceFollowup/LatencyProtocol.md"


def shared():
    paths = [PROTOCOL] + [HERE / name for name in (
        "build.sh", "Program.cs", "Latency.csproj", "lab.py", "controls.py", "study.py")]
    paths += [HERE.parent / name for name in (
        "MatchedNext/run.py", "MatchedNext/fixtures.py", "MatchedNext/Service/Driver.cs",
        "MatchedMore/model.py", "MatchedMore/Driver.cs", "MatchedMore/Flows.msf", "MatchedMore/Flows.msproj.json",
        "MatchedNext/Service/Quote.msf", "MatchedNext/Service/Quote.msproj.json",
        "ServiceFollowup/capture.py", "ServiceFollowup/extra.py")]
    return dict(files={str(p.relative_to(ROOT)): run.digest(p) for p in paths}, controls=run.CONTROLS,
                input=run.sha(IDS), cases={m: dict(work=expected(m)[0], trace=run.sha(expected(m)[1].encode()))
                                          for m in CASES}, schedule=run.sha(run.encode(list(schedule()))))


def pins(work, patches):
    quote = run.load(work / "pins.json")
    require(quote["source"]["revision"] == BASELINE and quote["host"] == capture.host()
            and quote["controls"] == run.CONTROLS, "Quote source or host")
    require((work / INPUT).read_bytes() == IDS, "input")
    files = {str(p.relative_to(work)): run.digest(p) for rt in run.RUNTIMES
             for p in sorted((work / "latency" / rt).iterdir()) if p.is_file() and p.suffix != ".pdb"}
    for name in ("Quote/lib/Quoting.dll", "Quote/lib/Monad.Runtime.dll", "extra/lib/MatchedFlows.dll"):
        source = run.digest(work / name)
        require(files["latency/jit/" + Path(name).name] == source, name)
        if name.startswith("Quote"):
            require(quote["binaries"][name] == source, name)
    for rt in run.RUNTIMES:
        require(files[f"latency/{rt}/Latency"], rt)
    api = run.load(work / "extra/lib/api.json")
    require(files["latency/jit/MatchedFlows.dll"] == api["assemblySha256"].lower()
            and files["latency/jit/Monad.Runtime.dll"] == api["runtimeSha256"].lower(), "flow artifacts")
    extra = run.load(work / "extra/checks.json")
    require(len(extra["cases"]) == 18 and extra["routes"]["Directory"]["strategy"] == "async-sequence"
            and extra["routes"]["Balance"]["strategy"] == "async-frame", "flow controls")
    return dict(quoteBuild=quote, overlays=[run.digest(p) for p in patches], extra=extra, files=files,
                references=run.digest(work / "latency/References.cs"))


def identify(roots, patches):
    require(patches, "supply ordered applied overlays")
    builds = {label: pins(root, [] if label == "baseline" else patches) for label, root in roots.items()}
    before, after = builds.values()
    require(before["quoteBuild"]["binaries"]["Quote/lib/Monad.Runtime.dll"] !=
            after["quoteBuild"]["binaries"]["Quote/lib/Monad.Runtime.dll"], "same runtime on both sides")
    for field in ("extra", "references"):
        require(before[field] == after[field], "changed " + field)
    for field in ("source", "fixtures", "route", "harness", "host", "controls"):
        require(before["quoteBuild"][field] == after["quoteBuild"][field], "changed " + field)
    return dict(shared=shared(), builds=builds)


def cpu():
    output = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
    return [line for line in output.splitlines() if line.startswith(("CPU usage:", "Load Avg:"))]


def collect(args, roots, fixed):
    dest, lock, hold = args.approved_output, args.lock, args.hold
    require(lock and lock.is_absolute() and lock.is_file() and not lock.resolve().is_relative_to(ROOT)
            and hold and hold.is_file(), "missing exclusive lab reservation")
    dest.mkdir()
    run.write(dest / "pins.json", fixed)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and fixed == identify(roots, args.patch), "preflight")
        previous = 0
        for i, key in enumerate(schedule()):
            block, mode, rt, label, arm = key
            require(hold.is_file(), "reservation lost")
            if block != previous:
                if previous:
                    run.write(dest / f"after-{previous}.json", cpu())
                run.write(dest / f"before-{block}.json", cpu())
                previous = block
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            try:
                proc = launch(roots[label], "measure", mode, rt, arm)
                row.update(code=proc.returncode, output=proc.stdout, error=proc.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
        run.write(dest / f"after-{previous}.json", cpu())
        require(fixed == identify(roots, args.patch), "drift during capture")
    print("RELEASED", flush=True)
    raw = dict(pins=fixed, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
               cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                    for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(raw), mtime=0))
    print("SHA256", run.digest(path), flush=True)
    run.write(dest / "summary.json", replay(path, run.digest(path)))


def replay(path, sha):
    require(run.digest(path) == sha, "bundle pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    require(raw["pins"]["shared"] == shared(), "harness drift")
    require(len(raw["cpu"]) == BLOCKS and all(b["before"] and b["after"] for b in raw["cpu"]), "load")
    stamps = [datetime.fromisoformat(row["utc"]) for row in raw["rows"]]
    require(stamps == sorted(set(stamps)), "launch order")
    return summarize(raw["rows"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--replay", type=Path)
    parser.add_argument("--sha256")
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--candidate", type=Path)
    parser.add_argument("--patch", type=Path, action="append")
    parser.add_argument("--pins", type=Path)
    parser.add_argument("--approved-output", type=Path)
    parser.add_argument("--lock", type=Path)
    parser.add_argument("--hold", type=Path)
    args = parser.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.pins and args.baseline and args.candidate, "pass --pins, --baseline and --candidate")
    roots = dict(zip(BUILDS, (args.baseline.resolve(), args.candidate.resolve()), strict=True))
    if args.approved_output:
        collect(args, roots, run.load(args.pins))
    else:
        fixed = identify(roots, args.patch)
        for root in roots.values():
            check(root)
        require(fixed == identify(roots, args.patch), "drift during preflight")
        run.write(args.pins, fixed)
        print("PASS preflight", run.digest(args.pins), "planned launches", len(list(schedule())))


if __name__ == "__main__":
    main()
