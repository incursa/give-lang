"""Freeze, collect an exclusively approved comparison, or replay it without executables."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
from pathlib import Path

from compare import ARMS, BLOCKS, BUILDS, HERE, SELECTED, observe, run, schedule, summarize
from build import FILES, ROOT
from controls import HOLD, IDS, INPUT, header
from study import expected
from lab import capture, cpu
from collect import launch
from run import require

SEQ = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"
TRACE = "6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0"
PREVIOUS = "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e"
ORDER = tuple(schedule())


def shared():
    paths = [ROOT / item for item in FILES]
    paths += [HERE / n for n in ("build.py", "compare.py", "series.py", "Protocol.md")]
    paths += [HERE.parent / n for n in (
        "ServiceLatency/controls.py", "ServiceLatency/study.py", "ServiceLatency/lab.py",
        "ServiceAttribution/contrast.py", "ServiceAttribution/collect.py", "MatchedMore/model.py",
        "MatchedNext/run.py", "MatchedNext/Service/Quote.msf", "MatchedNext/Service/Quote.msproj.json")]
    return dict(sources={str(p.relative_to(ROOT)): run.digest(p) for p in paths}, input=run.sha(IDS),
                order=run.sha(run.encode(ORDER)), controls=run.CONTROLS)


def build_pins(work, overlays):
    quote = run.load(work / "pins.json")
    require(quote["host"] == capture.host() and quote["controls"] == run.CONTROLS, "host")
    require(quote["route"]["strategy"] == "async-sequence" and
            run.digest(work / "Quote/inspect.json") == quote["inspection"], "inspection")
    folder = work / "variants"
    require((folder / INPUT).read_bytes() == IDS, "input drift")
    files = {str(p.relative_to(folder)): run.digest(p) for rt in run.RUNTIMES
             for p in sorted((folder / "attribution" / rt).iterdir()) if p.is_file() and p.suffix != ".pdb"}
    for name in ("Quoting.dll", "Monad.Runtime.dll"):
        require(files["attribution/jit/" + name] == quote["binaries"]["Quote/lib/" + name]
                == run.digest(work / "Quote/lib" / name), name)
    for rt in run.RUNTIMES:
        require(files[f"attribution/{rt}/Attribution"], rt)
    compiler = {p.name: run.digest(p) for p in (work / "build/bin/Library/release").glob("*.dll")}
    require(compiler == quote["compiler"], "compiler closure")
    return dict(overlays=overlays, quote=quote, files=files,
                generated={p.name: run.digest(p) for p in sorted((folder / "attribution").glob("*.cs"))})


def verify(fixed):
    before, after = (fixed["builds"][k] for k in BUILDS)
    path = HERE.parent / "ServiceLatency/slot04.json.gz"
    require(run.digest(path) == PREVIOUS, "Slot 04 anchor")
    old = json.loads(gzip.decompress(path.read_bytes()))["pins"]["builds"]["candidate"]
    require(fixed["shared"] == shared() and before["quote"] == old["quoteBuild"], "baseline drift")
    require(before["overlays"] == [SEQ] and after["overlays"][:1] == [SEQ] and len(after["overlays"]) >= 2
            and len(set(after["overlays"])) == len(after["overlays"]), "patch chain")
    if fixed["variant"] == "trace07":
        require(after["overlays"] == [SEQ, TRACE], "expected trace07 alone after seq")
    for key in ("source", "host", "controls", "fixtures", "harness"):
        require(before["quote"][key] == after["quote"][key], "changed " + key)
    require(before["generated"] == after["generated"], "generated caller")
    require(before["quote"]["compiler"] != after["quote"]["compiler"], "identical builds")
    require(len(ORDER) == len(set(ORDER)) == 432, "order count")
    for i in range(0, 432, 72):
        require([x[1:] for x in ORDER[i:i+36]] == [x[1:] for x in ORDER[i+36:i+72][::-1]], "order")
    return fixed


def freeze(args, roots):
    patches = [run.digest(p) for p in args.patch]
    require(run.digest(args.common) == SEQ, "wrong common patch")
    return verify(dict(variant=args.variant, shared=shared(), builds={
        k: build_pins(root, [SEQ] if k == "baseline" else [SEQ, *patches]) for k, root in roots.items()}))


def checks(work):
    folder = work / "variants"
    controls, traces = {}, {}
    for rt in run.RUNTIMES:
        require(not HOLD.exists(), "HOLD")
        p = launch(folder, rt, "controls")
        lines = p.stdout.splitlines()
        require(not p.stderr and p.returncode == 0 and len(set(lines)) == len(lines) == 87
                and all(line.startswith("PASS ") for line in lines), p.stderr[:500])
        controls[rt] = lines
    require(controls["jit"] == controls["aot"], "callback mismatch")
    for mode, rt in SELECTED:
        result, trace = expected(mode)
        for arm in ARMS:
            require(not HOLD.exists(), "HOLD")
            p = launch(folder, rt, "check", arm, folder / INPUT, mode)
            require(not p.stderr and p.returncode == 0 and
                    p.stdout.splitlines() == [header(rt), result, trace, run.sha(IDS)], (arm, mode, rt))
            traces[f"{mode}/{rt}/{arm}"] = dict(result=result, trace=run.sha(trace.encode()))
    return dict(controls=controls, traces=traces)


def validate_checks(evidence):
    require(evidence["baseline"] == evidence["candidate"], "different controls")
    report = evidence["baseline"]
    require(report["controls"]["jit"] == report["controls"]["aot"]
            and len(report["controls"]["jit"]) == 87, "callback checks")
    for mode, rt in SELECTED:
        result, trace = expected(mode)
        for arm in ARMS:
            require(report["traces"][f"{mode}/{rt}/{arm}"] == dict(result=result, trace=run.sha(trace.encode())),
                    "work mismatch")


def collect(args, roots):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_file() and lock.is_absolute()
            and not lock.resolve().is_relative_to(ROOT), "exclusive reservation")
    require(run.digest(args.pins) == args.manifest_sha256, "preflight pin")
    frozen = run.load(args.pins)
    validate_checks(frozen["checks"])
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and freeze(args, roots) == frozen["pins"], "preflight drift")
        for i, key in enumerate(ORDER):
            block, mode, rt, build, arm = key
            require(hold.is_file(), "reservation lost")
            if i % 36 == 0:
                run.write(dest / f"before-{block}.json", cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            folder = roots[build] / "variants"
            try:
                proc = launch(folder, rt, "measure", arm, folder / INPUT, mode)
                row.update(code=proc.returncode, output=proc.stdout, error=proc.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
            if i % 36 == 35:
                run.write(dest / f"after-{block}.json", cpu())
        require(freeze(args, roots) == frozen["pins"], "capture drift")
    print("RELEASED", flush=True)
    bundle = dict(**frozen, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    print(run.digest(path), flush=True)
    run.write(dest / "summary.json", replay(path, run.digest(path)))


def replay(file, digest):
    require(run.digest(file) == digest, "bundle pin")
    raw = json.loads(gzip.decompress(file.read_bytes()))
    verify(raw["pins"])
    validate_checks(raw["checks"])
    starts = [datetime.fromisoformat(r["utc"]) for r in raw["rows"]]
    require(starts == sorted(set(starts)) and len(raw["cpu"]) == BLOCKS
            and all(b["before"] and b["after"] for b in raw["cpu"]), "order or host snapshot")
    return summarize(raw["rows"])


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for arg in ("baseline", "candidate", "common", "pins", "approved-output", "hold", "lock", "replay"):
        p.add_argument("--" + arg, type=Path)
    p.add_argument("--variant")
    p.add_argument("--patch", type=Path, action="append")
    p.add_argument("--sha256")
    p.add_argument("--manifest-sha256")
    args = p.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.variant and args.baseline and args.candidate and args.common and args.patch and args.pins,
            "missing source or binary paths")
    roots = dict(baseline=args.baseline.resolve(), candidate=args.candidate.resolve())
    if args.approved_output:
        collect(args, roots)
    else:
        fixed = freeze(args, roots)
        preflight = {name: checks(root) for name, root in roots.items()}
        validate_checks(preflight)
        require(freeze(args, roots) == fixed, "preflight drift")
        run.write(args.pins, dict(pins=fixed, checks=preflight))
        print("PASS 348 controls, 36 traces, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
