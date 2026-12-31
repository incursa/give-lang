"""Read archived counters and prepare a calendar schedule. Never execute a workload."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent / x) for x in ("MatchedDelta", "CivilControls")]
import paired
import retest
from campaign import CASES, csv, labels, need, sha, work
from challenge import probes

ARCHIVES = {
    "Matched/evidence/evidence.json.gz": paired.original.ARCHIVED_SHA256,
    "Matched/evidence/bridge.json.gz": "40d6a084189d886cf6d621f19b78f044e9cf6e75873a5dd1cdca9a7e3f48f62c",
    "MatchedDelta/evidence.json.gz": "5de13a4252e34de4f204361315c1d0bfdeadf61674d4486db54970777bf29ba1",
    "CivilControls/evidence.json.gz": "b1dc836e00581301540a71a1bc9835adebaa7676c44e14d30ecfdc2208b5e9e3",
}
ROLES = ("baseline", "candidate", "native", "cs-aot")


def schedule():
    # Preserve both calendar orders from the original paired study. Swap
    # roles within each pair for the second half to balance every position.
    blocks = []
    for i in range(4):
        roles = dict(old="baseline", new="candidate", native="native")
        roles["cs-aot"] = "cs-aot"
        if i >= 2:
            roles["old"], roles["new"] = roles["new"], roles["old"]
            roles["native"], roles["cs-aot"] = roles["cs-aot"], roles["native"]
        forward = [(case, roles[label]) for f, case, arm, label in paired.order(2*(i % 2))
                   if f == "civil" and arm == "aot"]
        blocks.extend([forward, forward[::-1]])
    for case in CASES:
        orders = [[arm for name, arm in block if name == case] for block in blocks]
        for row in orders:
            need(set(row) == set(ROLES) and abs(row.index("baseline") - row.index("candidate")) == 1,
                 "unpaired block")
        for position in zip(*orders, strict=True):
            need(Counter(position) == {k: 2 for k in ROLES}, "position imbalance")
    return dict(checks=[(case, role) for case in (*CASES, "boundary") for role in ROLES], blocks=blocks)


def inputs(pins, lab):
    files = retest.inputs()
    origin = paired.baseline()["files"]
    first = "tmp/matched/civil/aot/Measure"
    files[first] = origin[first]
    for role, folder in (("old", "old"), ("new", pins["candidate"])):
        arm = pins["domains"]["civil"][role]
        prefix = f"tmp/matched-delta/{folder}/civil/"
        for path in ("aot/Measure", "kernel/GiveNumeric.dll", "plan.json"):
            files[prefix + path] = arm[path]
        for name, key in (("Measure.dll", "aot-host"), ("GiveNumeric.dll", "aot-input")):
            files[prefix + "build/bin/Measure/release_osx-arm64/" + name] = arm[key]
    if lab:
        for path, digest in files.items():
            need(sha(lab / path) == digest, "file drift " + path)
    rows = {case: labels("civil", case) for case in CASES}
    rows["boundary"] = probes("civil")
    for name, items in rows.items():
        path = "tmp/matched/challenges/civil.csv" if name == "boundary" else f"tmp/matched/civil/{name}.csv"
        need(len(items) == 2048 and sha256(csv(items)).hexdigest() == files[path], "corpus " + name)
    for i, (a, b) in enumerate(zip(rows["valid"], rows["mixed"], strict=True)):
        need(a[-2] == 0 and (b[-2:] == (4, 0) if i % 16 == 15 else a == b), "fault position")
    return files


def reconstruct(lab):
    for path, digest in ARCHIVES.items():
        need(sha(HERE.parent / path) == digest, "archive drift " + path)
    raw = retest.read(paired.HERE / "evidence.json.gz")
    pins = raw["pins"]
    for name, digest in pins["scripts"].items():
        need(sha(paired.HERE / name) == digest, "paired script drift")
    study = paired.summarize(raw)
    followup = retest.summarize(retest.read(retest.HERE / "evidence.json.gz"))
    first = retest.read(paired.original.ARCHIVED_BUNDLE)["captures"]
    original, blocks = {}, []
    for repeat in ("A", "B"):
        rows = first["civil/" + repeat]["launches"]
        original[repeat] = {case: {} for case in CASES}
        for row in rows:
            case, arm = row["case"], row["arm"]
            if case in CASES and arm in ("aot", "native", "cs-aot"):
                ticks = [int(line.split(",")[1]) for line in row["stdout"].splitlines()[-9:]]
                original[repeat][case][arm] = median(ticks) / (2048 * 1024)
    for block in raw["blocks"]:
        # Recover the paired observations directly from retained integer ticks.
        selected = [x for x in block if x["family"] == "civil" and x["pair"] == "aot"]
        by_case = {case: {} for case in CASES}
        for row in selected:
            values = [list(map(int, line.split(","))) for line in row["stdout"].splitlines()[1:]]
            need(all(x[3] == (-1 if row["label"] == "native" else 0) for x in values), "allocation")
            by_case[row["case"]][row["label"]] = paired.original.stats(
                [x[1] / (2048 * 1024) for x in values[3:]])
        blocks.append(dict(order=[(x["case"], x["label"]) for x in selected], cases=by_case))
    results = {}
    for item in study["results"]:
        if item["family"] != "civil" or item["target"] not in ("native", "aot"):
            continue
        ref = "native" if item["target"] == "native" else "cs-aot"
        for row in item["cases"]:
            cells = [b["cases"][row["case"]] for b in blocks]
            ratios = [cell["new"]["median"] / cell[ref]["median"] for cell in cells]
            need([median(ratios[:2]), median(ratios[2:])] == row["new"], "repeat mismatch")
        results[ref] = item
    design = schedule()
    return dict(schema="give.calendar.preparation.v1", archives=ARCHIVES, files=inputs(pins, lab),
                prior=pins["base"], baseline=pins["candidate"], host=pins["environment"],
                cases={k: work("civil", k) for k in CASES},
                boundary=dict(Counter(str(row[-2]) for row in probes("civil"))),
                original=original, pairedBlocks=blocks, pairedResults=results, callerControls=followup,
                schedule=design, scheduleSha256=paired.digest(design), protocol=sha(HERE / "Protocol.md"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lab", type=Path, help="also check the pinned private artifact mirror")
    args = parser.parse_args()
    print(json.dumps(reconstruct(args.lab), indent=2, sort_keys=True, allow_nan=False))
