"""Offline Slot 29 archive validation and summary. No executable workload required."""
from datetime import datetime, timezone
import gzip
import json
from math import isfinite
from statistics import median

from slot import INPUTS, a, tools
from reconstruct import HERE, need, paired, schedule, sha
from campaign import CASES

PIN = "012ad43105b324bc9c625d2130c6e77c448603e6410f0a41659da5da955020ff"
HOLD = "3b245dd76cfdc39f037508e85f5fecece3d78b48c723204b1ad8e2cd30493428"
ARCHIVE = "ab934e7b71eaaf1637952f9b1bce171da4eea6731d77b45c66481baeb90d7b9f"
RATIOS = (("baseline", "native"), ("candidate", "native"), ("baseline", "cs-aot"),
          ("candidate", "cs-aot"), ("candidate", "baseline"))


def read():
    path = HERE / "slot29.json.gz"
    need(sha(path) == ARCHIVE, "wrong archive")
    return json.loads(gzip.decompress(path.read_bytes()))


def observations(raw):
    m, files = raw["manifest"], raw["capture"]
    need(paired.digest(m) == PIN and m["tools"] == tools(), "unreviewed manifest or tools")
    inputs = m["inputs"]
    layout = schedule()
    need(paired.digest(inputs) == INPUTS and inputs["archive"]["scheduleSha256"] == paired.digest(layout)
         and inputs["deployment"] == a.DEPLOY and inputs["build"] == a.BUILD, "input drift")
    for row, (case, role) in zip(m["checks"], layout["checks"], strict=True):
        a.validate(row, case, role, True)
    need(len(files) == 82 and files["complete.json"] == dict(blocks=8, rows=64, manifest=PIN)
         and files["reservation.json"] == dict(manifest=PIN, hold=HOLD), "incomplete capture")
    processes, snapshots = [], []
    previous = None
    for i, block in enumerate(layout["blocks"]):
        for when in ("before", "after"):
            stamp = files[f"{i}-{when}.json"]
            now = datetime.fromisoformat(stamp["utc"])
            need(now.tzinfo == timezone.utc and (previous is None or now >= previous)
                 and len(stamp["load"]) == 3 and all(isfinite(v) and v >= 0 for v in stamp["load"]),
                 "invalid host snapshot")
            snapshots.append(stamp)
            previous = now
        for j, (case, role) in enumerate(block):
            row = files[f"{i}-{j}.json"]
            need(row["argv"] == m["commands"][i][j], "unplanned command")
            samples = a.validate(row, case, role, False)
            stats = paired.original.stats(samples)
            ticks = [int(line.split(",")[1]) for line in row["stdout"].splitlines()[4:]]
            need(sorted(ticks)[4] == stats["median"] * 2097152, "median tick mismatch")
            processes.append(dict(block=i, position=j, case=case, role=role,
                                  rangeRatio=(stats["max"] - stats["min"]) / stats["median"], **stats))
    return processes, snapshots


def describe(ratios, ref, blocks=None):
    result = dict(repeats=ratios, median=median(ratios), spread=max(ratios)/min(ratios),
                  drift=max(ratios)/min(ratios) > 1.10)
    if blocks is not None:
        result["blocks"] = blocks
    if ref == "baseline":
        slow = [i+1 for i, x in enumerate(ratios) if x > 1.10]
        result.update(slow=slow, recurring=len(slow) >= 2,
                      directionChange=min(ratios) < 1 < max(ratios))
    else:
        limit = 1.25 if ref == "native" else 1.10
        result.update(limit=limit, passes=[x <= limit for x in ratios], passed=max(ratios) <= limit)
        if ref == "native":
            high = [i+1 for i, x in enumerate(ratios) if x > 2]
            result.update(overTwo=high, investigate=len(high) >= 2)
    return result


def summarize(raw):
    processes, snapshots = observations(raw)
    values = {(r["case"], r["role"], r["block"]): r["median"] for r in processes}
    need(len(values) == 64, "duplicate cell")
    comparisons = {}
    for num, den in RATIOS:
        rows = {}
        for case in CASES:
            block = [values[case, num, i] / values[case, den, i] for i in range(8)]
            rows[case] = describe([median(block[i:i+2]) for i in range(0, 8, 2)], den, block)
        family = [median(rows[k]["repeats"][i] for k in CASES) for i in range(4)]
        rows["family"] = describe(family, den)
        comparisons[num + "/" + den] = rows
    ns = {case: {role: median(values[case, role, i] for i in range(8)) for role in a.BIN} for case in CASES}
    return dict(schema="give.calendar.result.v1", archive=ARCHIVE, manifest=PIN, nsPerQuery=ns,
                comparisons=comparisons, processes=processes, snapshots=snapshots,
                flagged=[p for p in processes if p["variable"]])


if __name__ == "__main__":
    a.guard()
    print(json.dumps(summarize(read()), indent=2, sort_keys=True, allow_nan=False))
