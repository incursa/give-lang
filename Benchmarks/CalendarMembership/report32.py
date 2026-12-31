"""Slot 32 offline replay. No binary execution, live clock or reservation."""
import argparse
from datetime import datetime, timezone
import gzip
import json
from math import isfinite
from pathlib import Path

import slot32 as gate
from slot32 import need, s
from review import comparisons


def summarize(raw, pin, hold):
    manifest, files = raw["manifest"], raw["capture"]
    gate.validate(manifest, pin)
    need(len(hold) == 64 and files["reservation.json"] == dict(manifest=pin, hold=hold)
         and files["complete.json"] == dict(manifest=pin, rows=64, blocks=8)
         and len(files) == 82, "incomplete capture")
    rows, snapshots = [], []
    previous = None
    for i, block in enumerate(gate.schedule()[1]):
        for tag in ("before", "after"):
            snap = files[f"{i}-{tag}.json"]
            stamp = datetime.fromisoformat(snap["utc"])
            need(stamp.tzinfo == timezone.utc and (previous is None or previous <= stamp)
                 and len(snap["load"]) == 3 and all(isfinite(v) and v >= 0 for v in snap["load"]),
                 "host snapshot")
            snapshots.append(snap)
            previous = stamp
        for j, (family, case, role) in enumerate(block):
            row = files[f"{i}-{j}.json"]
            need(row["argv"] == manifest["inputs"]["commands"]["blocks"][i][j], "unexpected order")
            stats = s.paired.original.stats(s.validate(row, family, case, role, False))
            rows.append(dict(block=i, position=j, case=case, role=role,
                             rangeRatio=(stats["max"] - stats["min"])/stats["median"], **stats))
    result = comparisons(rows)
    spread = {}
    for case in s.CASES:
        spread[case] = {}
        for role in s.ROLES:
            medians = [p["median"] for p in rows if p["case"] == case and p["role"] == role]
            spread[case][role] = dict(ns=medians, maxMin=max(medians)/min(medians))
    return dict(schema="give.membership.report.v1", manifest=pin, reservation=hold, snapshots=snapshots,
                processes=rows, flagged=[p for p in rows if p["variable"]], absoluteByBlock=spread,
                numericalGate=result["protected"] and result["material"], **result)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("pin")
    parser.add_argument("hold")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--seal", type=Path, metavar="LAB")
    mode.add_argument("--sha256")
    args = parser.parse_args()
    if args.seal:
        s.guard()
        data = dict(manifest=s.read(args.seal/"manifest.json"),
                    capture={p.name: s.read(p) for p in (args.seal/"capture").iterdir()})
        summarize(data, args.pin, args.hold)
        s.guard()
        with args.archive.open("xb") as out:
            out.write(gzip.compress(s.encode(data), mtime=0))
        print(s.sha(args.archive))
    else:
        need(s.sha(args.archive) == args.sha256, "archive digest")
        data = json.loads(gzip.decompress(args.archive.read_bytes()))
        print(json.dumps(summarize(data, args.pin, args.hold), indent=2, sort_keys=True, allow_nan=False))
