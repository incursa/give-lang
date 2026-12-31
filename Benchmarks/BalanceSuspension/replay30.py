"""Verify the pinned Slot 30 capture and compute all 12-block comparisons offline."""
from datetime import datetime, timezone
import gzip
import json
import re
import sys

import slot30 as slot
from slot30 import HERE, ORDER, a, digest, encode, guard, legacy, plan, require, sha

ARCHIVE = "0cc1c5c7961a2c08243f1890f8eadf3da989da5fbadbfd36f64bde10c191135d"
PIN = "27484e6c3d544fbaf3dc57c7d997290067644abe1b7b2dd5b61ab884b923bac0"
RECEIPT = "920f5c3d160dd95ddf3c484f008fbe8345e4bbec0af9f0723b94ae76300809f0"
HOLD = "86d405195d71abb62bfcab492d1f0bdffb7662c786031c5e2bbeb7589b6224d6"


def read():
    path = HERE / "slot30.json.gz"
    require(digest(path) == ARCHIVE, "capture pin")
    return json.loads(gzip.decompress(path.read_bytes()))


def formal(text):
    require(sha(text.encode()) == RECEIPT, "formal receipt")
    receipt = json.loads(text)
    require(receipt["manifest"] == PIN and receipt["order"] == a.ORDER and
            receipt["tests"]["inputs/async03.patch"] == plan.PATCH, "formal scope")
    pair = receipt["pair"]
    for side in a.SIDES:
        r = pair[side]
        require(r["flows/Monad.Runtime.dll"] == a.RUNTIME[side] and r["native"] == a.NATIVE[side] and
                r["caller"] == a.CALLER and r["flows/MatchedFlows.dll"] == a.prior.FLOW and
                r["flows.json"] == a.INSPECTION, "formal deployment")
        for path, count in (("results.txt", 184), ("more.txt", 1728), ("exact/quote.jsonl", 80)):
            require(r[path + " rows"] == count and r[path] == pair["base36"][path], path)
    return datetime.fromisoformat(receipt["utc"])


def check(data):
    require(data["schema"] == "give.balance.slot30.capture.v1", "schema")
    slot.validate(data["manifest"], PIN)
    previous = formal(data["receipt"])
    files = data["capture"]
    require(len(files) == 314 and files["complete.json"] == dict(blocks=12, rows=288, manifest=PIN)
            and files["reservation.json"] == dict(hold=HOLD, manifest=PIN), "reservation or completion")
    load, idle = [], []
    for b in range(1, 13):
        for phase in ("before", "after"):
            snap = files[f"{phase}-{b}.json"]
            require(len(snap) == 4, "host snapshot")
            for i in (0, 2):
                one = re.match(r"Load Avg: ([0-9.]+),", snap[i])
                cpu = re.search(r" ([0-9.]+)% idle", snap[i+1])
                require(one and cpu, "host readings")
                load.append(float(one[1]))
                idle.append(float(cpu[1]))
    obs = {}
    for index, key in enumerate(ORDER):
        row = files[f"row-{index:04}.json"]
        utc = datetime.fromisoformat(row["utc"])
        require(utc.tzinfo == timezone.utc and utc >= previous, "UTC order")
        previous = utc
        obs[key] = legacy.observe(row, key)
        require(row["output"].splitlines()[2].split("|")[0] == "1000000000", "clock")
    require(len(obs) == 288, "duplicate cell")
    host = dict(load1=[min(load), max(load)], idle=[min(idle), max(idle)],
                first=files["row-0000.json"]["utc"], last=files["row-0287.json"]["utc"])
    return obs, host


def compare(after, before):
    result = legacy.contrast(after, before)
    for name, series in result.items():
        neutral = 1 if name in ("ratio", "cpuRatio") else 0
        series["signs"] = [sum(x < neutral for x in series["raw"]),
                           series["raw"].count(neutral), sum(x > neutral for x in series["raw"])]
    return result


def summarize(data):
    obs, host = check(data)
    cells = {}
    for mode in plan.CASES:
        for rt in plan.RUNTIMES:
            arms = {(side, arm): [obs[b, mode, rt, side, arm] for b in range(1, 13)]
                    for side in a.SIDES for arm in plan.ARMS}
            absolute = {}
            for (side, arm), rows in arms.items():
                absolute[side + "/" + arm] = {
                    k: ([i for i, row in enumerate(rows, 1) if row[k]] if k.endswith("_limited")
                        else legacy.stats([row[k] for row in rows])) for k in rows[0]}
            change = {arm: compare(arms["async03", arm], arms["base36", arm]) for arm in plan.ARMS}
            controls = {side + "/" + arm: compare(arms[side, "give"], arms[side, arm])
                        for side in a.SIDES for arm in ("matched", "direct")}
            cells[mode + "/" + rt] = dict(absolute=absolute, builds=change, give_over=controls,
                control_drift=any(change[k]["ratio"]["flag"] for k in ("direct", "matched")))
    return dict(schema="give.balance.slot30.result.v1", manifest=PIN, archive=ARCHIVE,
                receipt=RECEIPT, host=host, cells=cells)


if __name__ == "__main__":
    guard()
    sys.stdout.buffer.write(encode(summarize(read())))
