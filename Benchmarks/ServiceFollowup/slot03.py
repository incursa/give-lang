"""Verify the excluded manual state machine against the previous candidate, offline."""
from datetime import datetime
from statistics import median

import slot02 as old
from slot02 import c, schedule

HERE = old.HERE.parent / "slot03"
BUNDLES = dict(baseline="db9706a1935231e25b73995f73c621b4dab76bb5ee0b2096eee6f266d5affd49",
               candidate="f705df6df912e44766fc17c8bf54d15861c1d26c2c6c91645bc2cbe2c8fef95c")
MANUAL = "56851df8bde32e27e44019a94e066687c5f993c14ee3ac5d5c1519c75b02d024"


def replay():
    runs = {k: c.report.read_bundle(HERE / (k + ".json.gz"), v) for k, v in BUNDLES.items()}
    before, after = runs.values()
    prev = c.report.read_bundle(old.HERE / "candidate.json.gz", old.BUNDLES["candidate"])["pins"]
    c.require(before["pins"] == prev, "baseline is not the previous candidate")
    source = dict(prev["source"], overlaySha256=[old.OVERLAY, MANUAL],
                  revision=prev["source"]["revision"] + "+patch.sha256." + MANUAL)
    c.require(after["pins"]["source"] == source, "wrong ordered overlays")
    for key in ("route", "inspection", "followup", "fixtures", "host", "harness", "controls"):
        c.require(after["pins"][key] == prev[key], "changed " + key)
    for path, digest in prev["followup"].items():
        c.require(c.run.digest(HERE.parents[1] / path) == digest, "changed harness " + path)
    lib = "Quote/lib/Quoting.dll"
    c.require(after["pins"]["binaries"][lib] == prev["binaries"][lib], "generated library changed")
    launches = [datetime.fromisoformat(row["utc"]) for label, phase in schedule(True) for row in runs[label][phase]]
    c.require(len(launches) == 104 and launches == sorted(set(launches)), "paired order")
    c.require(c.run.digest(HERE / "load.json") == "2925811f1f465f439e262be4051bad42f5a425854c45c8a7dabe73430728b04e",
              "load snapshot drift")
    a, b, delta = c.results.compare(before, after)
    print("PASS 72 checks, 32 timing launches, 288 measured batches", c.run.load(HERE / "load.json"))
    for left, right, row in zip(a["rows"], b["rows"], delta["rows"], strict=True):
        print(row["case"], row["deployment"])
        for name, side in (("previous", left), ("manual", right)):
            print(name, "ratio", round(side["ratio"], 4), "shift", side["shift"],
                  "split", side["disagreement"], "variable", side["variable"])
            for phase, sample in side["repeats"].items():
                print(phase, "Give and C# min, median, max ns and bytes",
                      [[round(sample[k][x], 3) for x in ("min_ns", "ns_per_request", "max_ns",
                        "allocated_bytes_per_request")] for k in c.run.ARMS])
        for arm in c.run.ARMS:
            times = [median(p[arm]["ns_per_request"] for p in side["repeats"].values()) for side in (left, right)]
            pct = (row["after_over_before"][arm] - 1) * 100
            print(arm, "ns", *[round(t, 3) for t in times], "change %", round(pct, 2), "flag", abs(pct) > 10)
    return delta


if __name__ == "__main__":
    replay()
