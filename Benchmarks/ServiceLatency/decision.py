"""Slot 06. Filter the Slot 04 order without changing its binary, launch or parsing code."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
from pathlib import Path
from statistics import median

from controls import HERE, check, launch, run
from lab import cpu, identify
from run import require
from study import BLOCKS, BUILDS, CELLS, compare, observe, schedule

SEQ = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"
SPLIT = "772a816a1d33ce6b04812b2ef1990ca55e7fee6abdf440341ecd8e52e53d941f"
PRIOR = "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e"
SELECTED = tuple(cell for cell in CELLS if cell[0].startswith("quote-"))
ORDER = tuple(key for key in schedule() if key[1:3] in SELECTED)


def design():
    return dict(order=run.sha(run.encode(ORDER)), script=run.digest(HERE / "decision.py"),
                protocol=run.digest(HERE / "Decision.md"))


def verify(fixed):
    path = HERE / "slot04.json.gz"
    require(run.digest(path) == PRIOR and fixed["decision"] == design(), "prior or decision drift")
    prior = json.loads(gzip.decompress(path.read_bytes()))["pins"]
    before, after = [fixed["builds"][k] for k in BUILDS]
    require(before == prior["builds"]["candidate"] and fixed["shared"] == prior["shared"], "baseline drift")
    require(after["overlays"] == [SEQ, SPLIT], "overlay order")
    for name in ("jit/Quoting.dll", "jit/MatchedFlows.dll"):
        require(before["files"]["latency/" + name] == after["files"]["latency/" + name], name)
    require(before["references"] == after["references"] and before["extra"] == after["extra"], "controls")
    require(len(ORDER) == len(set(ORDER)) == 288, "launch count")
    for i in range(0, len(ORDER), 48):
        require([k[1:] for k in ORDER[i:i+24]] == [k[1:] for k in ORDER[i+24:i+48][::-1]], "order")
    return fixed


def freeze(roots, common, edit):
    require(run.digest(common) == SEQ and run.digest(edit) == SPLIT, "overlay pin")
    fixed = identify(roots, [common, edit])
    fixed["builds"]["baseline"]["overlays"] = [SEQ]
    fixed["decision"] = design()
    return verify(fixed)


def summarize(rows):
    data = {key: observe(row, key) for key, row in zip(ORDER, rows, strict=True)}
    result = []
    for mode, rt in SELECTED:
        records = {(build, arm): [data[b, mode, rt, build, arm] for b in range(1, BLOCKS+1)]
                   for build in BUILDS for arm in run.ARMS}
        row = dict(mode=mode, runtime=rt, comparisons={}, observations={})
        for (build, arm), values in records.items():
            row["observations"][build + "-" + arm] = values
        for build in BUILDS:
            row["comparisons"][build] = compare(records[build, "give"], records[build, "cs"])
        for arm in run.ARMS:
            after, before = records["candidate", arm], records["baseline", arm]
            change = compare(after, before)
            diff = [x["managed_bytes"] - y["managed_bytes"] for x, y in zip(after, before, strict=True)]
            change["bytes"] = dict(raw=diff, median=median(diff), minimum=min(diff), maximum=max(diff))
            t = change["ns"]
            change["flag"] = (t["median"] <= .95 and t["upper"] < 1) or (t["median"] >= 1.05 and t["lower"] > 1)
            change["order_split"] = (t["odd"] - 1) * (t["even"] - 1) < 0
            change["open_slowdown"] = t["upper"] >= 1.05
            row["comparisons"][arm] = change
        result.append(row)
    return result


def replay(file, digest):
    require(run.digest(file) == digest, "bundle hash")
    raw = json.loads(gzip.decompress(file.read_bytes()))
    verify(raw["pins"])
    starts = [datetime.fromisoformat(r["utc"]) for r in raw["rows"]]
    require(starts == sorted(set(starts)) and len(raw["cpu"]) == BLOCKS
            and all(block["before"] and block["after"] for block in raw["cpu"]), "order or host snapshot")
    return summarize(raw["rows"])


def collect(args, roots):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    require(hold and hold.is_file() and lock and lock.is_file() and lock.is_absolute()
            and not lock.resolve().is_relative_to(run.ROOT), "exclusive reservation")
    fixed = run.load(args.pins)
    dest.mkdir()
    run.write(dest / "pins.json", fixed)
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        require(hold.is_file() and freeze(roots, args.common, args.edit) == fixed, "preflight drift")
        for i, key in enumerate(ORDER):
            block, mode, rt, build, arm = key
            require(hold.is_file(), "reservation lost")
            if i % 24 == 0:
                run.write(dest / f"before-{block}.json", cpu())
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            try:
                proc = launch(roots[build], "measure", mode, rt, arm)
                row.update(code=proc.returncode, output=proc.stdout, error=proc.stderr)
            except BaseException as exc:
                row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                           stderr=str(getattr(exc, "stderr", "")))
                raise
            finally:
                run.write(dest / f"row-{i:03}.json", row)
            observe(row, key)
            if i % 24 == 23:
                run.write(dest / f"after-{block}.json", cpu())
        require(freeze(roots, args.common, args.edit) == fixed, "capture drift")
    print("RELEASED", flush=True)
    bundle = dict(pins=fixed, rows=[run.load(p) for p in sorted(dest.glob("row-*.json"))],
                  cpu=[{s: run.load(dest / f"{s}-{b}.json") for s in ("before", "after")}
                       for b in range(1, BLOCKS + 1)])
    path = dest / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    print(run.digest(path), flush=True)
    run.write(dest / "summary.json", replay(path, run.digest(path)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("baseline", "candidate", "common", "edit", "pins", "approved-output", "hold", "lock", "replay"):
        parser.add_argument("--" + arg, type=Path)
    parser.add_argument("--sha256")
    args = parser.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay, args.sha256), indent=2))
        return
    require(args.baseline and args.candidate and args.common and args.edit and args.pins, "missing build paths")
    roots = dict(baseline=args.baseline.resolve(), candidate=args.candidate.resolve())
    if args.approved_output:
        collect(args, roots)
    else:
        fixed = freeze(roots, args.common, args.edit)
        for root in roots.values():
            check(root)
        require(freeze(roots, args.common, args.edit) == fixed, "preflight drift")
        run.write(args.pins, fixed)
        print("PASS 56 full controls, planned launches", len(ORDER), run.digest(args.pins))


if __name__ == "__main__":
    main()
