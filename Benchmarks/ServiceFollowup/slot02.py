"""Replay both arms of the seq.patch experiment. No launches or clocks."""
from datetime import datetime
from pathlib import Path
from statistics import median

import capture as c
from paired import schedule
from replay import BASELINE, BUNDLE, SHA

HERE = Path(__file__).resolve().parent / "evidence/slot02"
BUNDLES = dict(baseline="ca3df138b1af4b9df71477170714cdd02284d78171939510c29e647d8b226cb9",
               candidate="1d56e9d2d70e24c0919e8546ab3b17d5e2422b26dd2a9588266604f06c118ac9")
OVERLAY = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"


def replay():
    runs = {k: c.report.read_bundle(HERE / (k + ".json.gz"), v) for k, v in BUNDLES.items()}
    before, after = runs.values()
    old = c.report.read_bundle(BUNDLE, SHA)
    c.require(before["pins"] == old["pins"], "changed baseline")
    pins = after["pins"]
    c.require(pins["source"] == dict(archive=old["pins"]["source"]["archive"], signed=False,
              baseRevision=BASELINE, overlaySha256=OVERLAY, revision=BASELINE + "+patch.sha256." + OVERLAY),
              "wrong overlay")
    for key in ("route", "inspection", "followup"):
        c.require(pins[key] == old["pins"][key], "changed " + key)
    for path, digest in pins["followup"].items():
        c.require(c.run.digest(HERE.parents[1] / path) == digest, "changed harness " + path)
    launches = [datetime.fromisoformat(row["utc"]) for label, phase in schedule(True) for row in runs[label][phase]]
    c.require(len(launches) == 104 and launches == sorted(set(launches)), "paired schedule changed")
    base, candidate, change = c.results.compare(before, after)
    print("PASS 72 checks, 32 timing launches, 288 measured batches")
    print("Recorded CPU conditions", c.run.load(HERE / "load.json"))
    for baseline, edited, delta in zip(base["rows"], candidate["rows"], change["rows"], strict=True):
        print(delta["case"], delta["deployment"])
        for r in (baseline, edited):
            print("Give/C#", round(r["ratio"], 4), "shift", r["shift"], "split", r["disagreement"],
                  "variable", r["variable"])
            for name, p in r["repeats"].items():
                print(name, round(p["ratio"], 4), "ns min, median, max and bytes per request (Give, C#)",
                      [[round(p[k][x], 3) for x in ("min_ns", "ns_per_request", "max_ns",
                       "allocated_bytes_per_request")] for k in c.run.ARMS])
        for arm in c.run.ARMS:
            times = [median(p[arm]["ns_per_request"] for p in row["repeats"].values())
                     for row in (baseline, edited)]
            pct = (delta["after_over_before"][arm] - 1) * 100
            print(arm, "ns", *[round(t, 3) for t in times], "change %", round(pct, 2), "flag", abs(pct) > 10)
    return change


if __name__ == "__main__":
    replay()
