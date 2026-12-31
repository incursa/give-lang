"""Deterministic Slot 31 evidence validation and replay. Never launches a workload."""
import argparse
from datetime import datetime, timezone
import gzip
import json
from math import isfinite
from pathlib import Path
from statistics import median

import slot31 as s
from slot31 import CASES, DOMAINS, ROLES, need


def comparisons(processes):
    values = {(p["case"], p["role"], p["block"]): p["median"] for p in processes}
    need(len(values) == len(processes) == 64, "duplicate or missing entry")
    first = {case: [next(p["role"] for p in processes if p["case"] == case and p["block"] == i
                         and p["role"] in ROLES[:2]) for i in range(8)] for case in CASES}
    rows = {}
    for num, den in s.RATIOS:
        by_case = {}
        for case in CASES:
            block = [values[case, num, i] / values[case, den, i] for i in range(8)]
            item = s.describe([median(block[i:i+2]) for i in range(0, 8, 2)], den, block)
            if den == "baseline":
                item["first"] = {role: median(x for x, r in zip(block, first[case]) if r == role)
                                 for role in ROLES[:2]}
            by_case[case] = item
        family = [median(by_case[c]["repeats"][i] for c in CASES) for i in range(4)]
        by_case["family"] = s.describe(family, den)
        rows[num+"/"+den] = by_case
    change = rows["candidate/baseline"]
    family = change["family"]
    family["first"] = {r: median(change[c]["first"][r] for c in CASES) for r in ROLES[:2]}
    losses = [r for r in ROLES[2:] if rows["baseline/"+r]["family"]["passed"]
              and not rows["candidate/"+r]["family"]["passed"]]
    material = (family["median"] <= .95 and max(family["repeats"]) < 1
                and all(change[c]["median"] < 1 for c in CASES))
    adverse = [c for c in CASES if max(change[c]["repeats"]) > 1.05]
    drift = [c for c, r in change.items() if r["drift"]]
    order = material and max(family["first"].values()) >= 1
    ns = {c: {r: median(values[c, r, i] for i in range(8)) for r in ROLES} for c in CASES}
    return dict(comparisons=rows, nsPerQuery=ns, material=material, lostReferencePasses=losses,
                aboveFivePercent=adverse, drift=drift, orderReversal=order,
                protected=not (losses or adverse or drift or order))


def summarize(raw, pin, hold):
    m, capture = raw["manifest"], raw["capture"]
    s.validate_manifest(m, pin)
    need(len(hold) == 64 and capture["reservation.json"] == dict(manifest=pin, hold=hold)
         and capture["complete.json"] == dict(manifest=pin, rows=128, blocks=8)
         and len(capture) == 146, "incomplete capture")
    samples, snapshots = [], []
    previous = None
    for i, block in enumerate(s.schedule()[1]):
        for when in ("before", "after"):
            snap = capture[f"{i}-{when}.json"]
            now = datetime.fromisoformat(snap["utc"])
            need(now.tzinfo == timezone.utc and (previous is None or now >= previous)
                 and len(snap["load"]) == 3 and all(isfinite(x) and x >= 0 for x in snap["load"]),
                 "host snapshot")
            previous = now
            snapshots.append(snap)
        for j, (f, case, role) in enumerate(block):
            row = capture[f"{i}-{j}.json"]
            need(row["argv"] == m["commands"][i][j], "command")
            stats = s.paired.original.stats(s.validate(row, f, case, role, False))
            samples.append(dict(family=f, case=case, role=role, block=i, position=j,
                                rangeRatio=(stats["max"]-stats["min"])/stats["median"], **stats))
    domains = {f: comparisons([p for p in samples if p["family"] == f]) for f in DOMAINS}
    passes = all(v["protected"] for v in domains.values()) and any(v["material"] for v in domains.values())
    return dict(schema="give.small.report.v1", manifest=pin, hold=hold, domains=domains,
                numericalGate=passes, snapshots=snapshots, processes=samples,
                flagged=[p for p in samples if p["variable"]])


def seal(lab, path, pin, hold):
    raw = dict(manifest=s.read(lab/"manifest.json"),
               capture={p.name: s.read(p) for p in (lab/"capture").iterdir()})
    summarize(raw, pin, hold)
    s.guard()
    with path.open("xb") as stream:
        stream.write(gzip.compress(s.encode(raw), mtime=0))
    print(s.sha(path))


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
        seal(args.seal, args.archive, args.pin, args.hold)
    else:
        need(s.sha(args.archive) == args.sha256, "archive digest")
        data = json.loads(gzip.decompress(args.archive.read_bytes()))
        print(json.dumps(summarize(data, args.pin, args.hold), indent=2, sort_keys=True, allow_nan=False))
