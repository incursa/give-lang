"""Independent binary-free Slot 34 replay. No workload, SDK, lock or locator access."""
import argparse
import gzip
import json
from pathlib import Path

import portfolio as p
from portfolio import CASES, CHANGED, FAMILIES, ROLES, need, read, s


def decide(samples):
    domains = {}
    noise = {}
    for f in FAMILIES:
        d = domains[f] = p.previous.comparisons([x for x in samples if x["family"] == f])
        if f in CHANGED:
            continue
        comparisons = d["comparisons"]
        changes = comparisons["candidate/baseline"]
        flips = [r for r in ROLES[2:] if comparisons["baseline/"+r]["family"]["passed"] !=
                 comparisons["candidate/"+r]["family"]["passed"]]
        shifted = [c for c in CASES if not .95 <= changes[c]["median"] <= 1.05]
        d["referenceFlips"], d["shifted"] = flips, shifted
        d["material"] = False
        d["protected"] = not (flips or shifted or d["drift"])
        if not d["protected"]:
            noise[f] = dict(flips=flips, shifted=shifted, drift=d["drift"])
    votes = {}
    for a in ROLES[:2]:
        for b in ROLES[2:]:
            key = a+"/"+b
            passed = [f for f in FAMILIES if domains[f]["comparisons"][key]["family"]["passed"]]
            votes[key] = dict(families=passed, count=len(passed), meetsTarget=len(passed) >= 4)
    winners = [f for f in CHANGED if domains[f]["material"]]
    passes = bool(winners) and all(domains[f]["protected"] for f in CHANGED) and not noise
    return dict(domains=domains, votes=votes, material=winners, identicalImageWarnings=noise,
                numericalGate=passes, requiresIndependentReview=True)


def summarize(raw, manifest, hold, receipt):
    need(set(raw) == {"manifest", "capture"}, "archive fields")
    p.validate_manifest(raw["manifest"], manifest, receipt)
    cap = raw["capture"]
    need(len(cap) == 338 and cap["reservation.json"] == dict(manifest=manifest, hold=p.pin(hold))
         and cap["complete.json"] == dict(blocks=8, rows=320, manifest=manifest), "incomplete")
    snaps, samples = [], []
    previous = None
    for i, block in enumerate(p.schedule()[1]):
        for when in ("before", "after"):
            snap = cap[f"{i}-{when}.json"]
            previous = p.check_snapshot(snap, previous)
            snaps.append(snap)
        for j, item in enumerate(block):
            row = cap[f"{i}-{j}.json"]
            stats = s.paired.original.stats(p.validate(row, item, False))
            f, c, r = item
            samples.append(dict(family=f, case=c, role=r, block=i, position=j,
                                process_ns=row["process_ns"], rangeRatio=(stats["max"]-stats["min"])
                                /stats["median"], **stats))
    return dict(schema="give.portfolio.report.v1", manifest=manifest, hold=hold, receipt=receipt,
                snapshots=snaps, processes=samples, flagged=[x for x in samples if x["variable"]],
                **decide(samples))


def seal(lab, archive, manifest, hold, receipt):
    s.guard()
    m = read(lab/"manifest.json")
    checks = {f"{i:02}.json": row for i, row in enumerate(m["checks"])}
    checks["receipt.json"] = m["receipt"]
    need({f.name: read(f) for f in (lab/"checks").iterdir()} == checks, "cold originals")
    raw = dict(manifest=m, capture={x.name: read(x) for x in (lab/"capture").iterdir()})
    summarize(raw, manifest, hold, receipt)
    s.guard()
    with archive.open("xb") as stream:
        stream.write(gzip.compress(p.encode(raw), mtime=0))
    print(p.sha(archive))


def replay(archive, sha, manifest, hold, receipt):
    payload = archive.read_bytes()
    need(p.sha256(payload).hexdigest() == p.pin(sha), "archive hash")
    return summarize(p.decode(gzip.decompress(payload)), manifest, hold, receipt)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("manifest")
    parser.add_argument("hold")
    parser.add_argument("receipt")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--seal", type=Path, metavar="LAB")
    mode.add_argument("--sha256")
    args = parser.parse_args()
    if args.seal:
        seal(args.seal, args.archive, args.manifest, args.hold, args.receipt)
    else:
        result = replay(args.archive, args.sha256, args.manifest, args.hold, args.receipt)
        print(json.dumps(result, indent=2, sort_keys=True, allow_nan=False))
