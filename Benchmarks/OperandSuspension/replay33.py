"""Slot 33 offline archive validation, including deployment and cold evidence."""
import argparse
from datetime import datetime, timezone
import gzip
import json
from pathlib import Path
import re
import sys

import slot33
from stage33 import BASE, NEW, SIDES, digest, encode, guard, managed, old, p, read, replay, require, sha, write


def observations(files, previous, pin, hold, approval):
    require(len(files) == 314 and files["complete.json"] == dict(blocks=12, rows=288, manifest=pin)
            and files["reservation.json"] == dict(hold=hold, manifest=pin, receipt=approval), "incomplete")
    measurements, loads, idle = {}, [], []
    for n in range(1, 13):
        for phase in ("before", "after"):
            host = files[f"{phase}-{n}.json"]
            require(len(host) == 4, "snapshot size")
            for i in (0, 2):
                cpu = re.search(r" ([0-9.]+)% idle", host[i+1])
                load = re.match(r"Load Avg: ([0-9.]+),", host[i])
                require(cpu and load, "snapshot")
                idle.append(float(cpu[1]))
                loads.append(float(load[1]))
    for i, rowkey in enumerate(managed()["schedule"]):
        row = files[f"row-{i:04}.json"]
        current = datetime.fromisoformat(row["utc"])
        require(previous <= current and current.tzinfo == timezone.utc, "UTC")
        previous = current
        measurements[tuple(rowkey)] = old.legacy.observe(row, rowkey)
        require(row["output"].splitlines()[2].startswith("1000000000|"), "elapsed clock")
    require(len(measurements) == 288, "duplicate row")
    return measurements, dict(load1=[min(loads), max(loads)], idle=[min(idle), max(idle)],
                              first=files["row-0000.json"]["utc"], last=files["row-0287.json"]["utc"])


def compare(obs):
    cells = {}
    for case in p.plan.CASES:
        for engine in p.plan.RUNTIMES:
            arms = {(v, arm): [obs[n, case, engine, v, arm] for n in range(1, 13)]
                    for v in SIDES for arm in p.plan.ARMS}
            absolute = {}
            for (v, arm), rows in arms.items():
                absolute[v+"/"+arm] = {
                    k: ([i for i, row in enumerate(rows, 1) if row[k]] if k.endswith("_limited")
                        else old.legacy.stats([row[k] for row in rows])) for k in rows[0]}
            change = {r: old.compare(arms[NEW, r], arms[BASE, r]) for r in p.plan.ARMS}
            controls = {v+"/"+r: old.compare(arms[v, "give"], arms[v, r])
                        for v in SIDES for r in ("matched", "direct")}
            cells[case+"/"+engine] = dict(absolute=absolute, builds=change, give_over=controls,
                control_drift=any(change[k]["ratio"]["flag"] for k in ("direct", "matched")))
    return cells


def report(data, pin, hold, approval, cold):
    require(data["schema"] == "give.operands.capture.v1", "schema")
    manifest = data["manifest"]
    replay(cold, manifest, pin)
    stamp = slot33.formal(manifest, data["receipt"].encode(), approval)
    obs, host = observations(data["capture"], stamp, pin, hold, approval)
    return dict(schema="give.operands.result.v1", manifest=pin, receipt=approval,
                reservation=hold, host=host, cells=compare(obs))


if __name__ == "__main__":
    guard()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("cold", type=Path)
    parser.add_argument("pin")
    parser.add_argument("hold")
    parser.add_argument("approval")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--seal", type=Path, nargs=2, metavar=("LAB", "RECEIPT"))
    mode.add_argument("--sha256")
    args = parser.parse_args()
    if args.seal:
        folder, receipt = args.seal
        data = dict(schema="give.operands.capture.v1", manifest=read(folder/"manifest.json"),
                    receipt=receipt.read_bytes().decode(),
                    capture={f.name: read(f) for f in (folder/"capture").iterdir()})
    else:
        require(digest(args.archive) == args.sha256, "capture SHA")
        data = json.loads(gzip.decompress(args.archive.read_bytes()))
    result = report(data, args.pin, args.hold, args.approval, args.cold)
    if args.seal:
        write(args.archive, gzip.compress(encode(data), mtime=0))
    result["archive"] = digest(args.archive)
    sys.stdout.buffer.write(encode(result))
