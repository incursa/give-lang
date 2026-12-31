"""Verify and summarize follow-up experiments without rerunning any timing driver."""
import argparse
import gzip
import json
from pathlib import Path

import diagnose
import empty_stage
import retest_dense
from evidence import HERE, clock, fields, parse, require
from metrics import summary


def load(root, name):
    return parse(gzip.decompress((root / (name + ".json.gz")).read_bytes()))


def compare(root):
    result = {"emptyStageNs": empty_stage.check(load(root, "empty-stage"), root),
              "attributionMs": {}, "denseMs": {}, "denseResources": {}}
    source, end = None, None
    for name in retest_dense.SEEDS:
        ablation = load(root, "diagnosis-" + name)
        doc = load(root, "dense-" + name)
        require(ablation["arm"] == doc["arm"] == name, "Mislabeled diagnostics")
        result["attributionMs"][name] = diagnose.check(ablation, root)
        result["denseMs"][name] = retest_dense.check(doc, root)
        identity = fields(doc, "original", "originalArchive", "revision", "archive") | {
            "image": doc["files"]["new"]["dense/rules/NativeRules.dll"],
            "plan": doc["files"]["new"]["dense/plan.json"], "assemblyBytes": doc["files"]["bytes"]}
        require(source is None or source == identity, "Different plan, revisions or new CIL")
        source = identity
        begin = clock(doc["started"])
        require((end is None or end < begin) and clock(ablation["finished"]) < begin < clock(doc["finished"]),
                "Invalid experiment order")
        end = clock(doc["finished"])
        cases = result["denseResources"][name] = {}
        for n in retest_dense.COUNTS:
            cases[str(n)] = {}
            for engine in retest_dense.ENGINES:
                rows = [s for s in doc["samples"] if s["case"] == str(n) and s["engine"] == engine and s["block"] >= 0]
                cases[str(n)][engine] = {key: summary([r[key] for r in rows]) for key in ("ns", "cpuMs", "peakBytes")}
    if any(root.glob("startup-preview-*.json.gz")):
        startup = result["denseStartup"] = {}
        for name in retest_dense.SEEDS:
            doc = load(root, "startup-" + name)
            original = load(root, "dense-" + name)
            retest_dense.check_startup(doc, original)
            require(end < clock(doc["started"]), "Overlapping Dense launches")
            end = clock(doc["finished"])
            startup[name] = {}
            for engine in doc["binaries"]:
                rows = [s for s in doc["samples"] if s["engine"] == engine and s["block"] >= 0]
                startup[name][engine] = {k: summary([r[k] for r in rows]) for k in ("ns", "cpuMs", "peakBytes")}
    return result | {"denseRevisions": source}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--evidence", type=Path, default=HERE / "evidence")
    cli.add_argument("--json", type=Path)
    args = cli.parse_args()
    data = compare(args.evidence)
    if args.json:
        with args.json.open("x") as out:
            json.dump(data, out, indent=2, allow_nan=False)
    for name, value in data.items():
        if name == "denseStartup":
            for arm, engines in value.items():
                print(arm, "one-pair AOT in ms", {e: round(s["ns"]["median"] / 1e6, 4) for e, s in engines.items()})
        elif name != "denseResources":
            print(name, json.dumps(value, sort_keys=True))
