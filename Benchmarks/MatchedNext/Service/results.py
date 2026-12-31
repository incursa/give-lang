"""Offline summary of the provisional service extension."""
import argparse
import json
from pathlib import Path
from statistics import median

import service
import report
import run


def service_work(expected):
    wire, events = expected
    status, *values, digest = wire.split("|")
    fields = ("requests", "authorizations", "reads", "publish_attempts", "commits", "replies")
    return dict(zip(fields, map(int, values), strict=True), status=status, digest=digest,
                trace_sha256=run.sha(events.encode()))


def stats(observation):
    first, samples = observation
    ns = [n / 2048 for n, _ in samples]
    allocated = [a / 2048 for _, a in samples]
    mid = median(ns)
    return dict(first_query_ns=first, ns_per_request=mid, min_ns=min(ns), max_ns=max(ns),
                allocated_bytes_per_request=median(allocated), min_bytes=min(allocated), max_bytes=max(allocated),
                variable=(max(ns) - min(ns)) / mid > .1)


def summarize(raw, inputs):
    pins = raw["pins"]
    run.require(pins["controls"] == run.CONTROLS and pins["host"]["runtime"] == "10.0.16", "runtime drift")
    run.require(pins["fixtures"] == service.fixtures(inputs), "fixture drift")
    run.require(pins["harness"] == service.harness() and pins["harness"]["Protocol.md"] == service.PIN,
                "harness drift")
    phases = {p: run.validate(raw[p], p, inputs) for p in ("check", "A", "B")}
    checks = []
    rows = []
    for case, expected in inputs.items():
        checked = dict(case=case.name, work=service_work(expected), input_sha256=case.sha)
        checks.append(checked)
        if not case.queries:
            continue
        run.require(checked["work"]["requests"] == checked["work"]["replies"] == 2048, "wrong request count")
        for runtime in run.RUNTIMES:
            repeats = {}
            variable = []
            for phase in ("A", "B"):
                arms = {arm: stats(phases[phase][case, runtime, arm]) for arm in run.ARMS}
                variable.extend(phase + "/" + arm for arm in run.ARMS if arms[arm]["variable"])
                ratio = arms["give"]["ns_per_request"] / arms["cs"]["ns_per_request"]
                repeats[phase] = dict(**arms, ratio=ratio, within=ratio <= 1.10)
            a, b = repeats.values()
            ratio = median((a["ratio"], b["ratio"]))
            rows.append(dict(**checked, deployment=runtime, repeats=repeats, ratio=ratio,
                             within=ratio <= 1.10, disagreement=a["within"] != b["within"],
                             shift=abs(b["ratio"] / a["ratio"] - 1) > .1, variable=variable))
    return dict(schema="give.matched.service.v1", eligible=False, source=pins["source"], host=pins["host"],
                evidence_sha256=run.sha(run.encode(raw)), controls=pins["controls"],
                checked_launches=len(raw["check"]), timed_launches=len(raw["A"]) + len(raw["B"]),
                checks=checks, rows=rows)


def compare(before, after):
    inputs = {case: service.oracle(case) for case in service.cases()}
    for key in ("controls", "host", "fixtures", "harness"):
        run.require(before["pins"][key] == after["pins"][key], "changed " + key)
    old, new = (summarize(raw, inputs) for raw in (before, after))
    run.require(old["source"]["revision"] != new["source"]["revision"], "same revision")
    a, b = (raw["pins"]["binaries"] for raw in (before, after))
    changes = sorted(k for k in set(a) | set(b) if a.get(k) != b.get(k))
    rows = []
    for x, y in zip(old["rows"], new["rows"], strict=True):
        key = {k: x[k] for k in ("case", "deployment", "input_sha256", "work")}
        run.require(all(y[k] == v for k, v in key.items()), "mismatched work")
        def measure(row, arm):
            return median(r[arm]["ns_per_request"] for r in row["repeats"].values())
        scale = {arm: measure(y, arm) / measure(x, arm) for arm in run.ARMS}
        rows.append(dict(**key, before=x["ratio"], after=y["ratio"], relative_change=y["ratio"]/x["ratio"] - 1,
                         after_over_before=scale, variable=bool(x["variable"] or y["variable"]),
                         disagreement=x["disagreement"] or y["disagreement"], shift=x["shift"] or y["shift"]))
    return old, new, dict(schema="give.matched.service.delta.v1", eligible=False, host=old["host"],
                          sources=[old["source"], new["source"]], changed_files=changes,
                          evidence_sha256=[old["evidence_sha256"], new["evidence_sha256"]], rows=rows)


def archived():
    evidence = service.HERE / "evidence"
    pins = run.load(evidence / "sha256.json")
    run.require(list(pins) == ["82371e0", "324ab82"], "unexpected service archives")
    raws = []
    for key, digest in pins.items():
        raw = report.read_bundle(evidence / (key + ".json.gz"), digest)
        parent = report.read_bundle(run.HERE / "evidence" / (key + ".json.gz"), report.ARCHIVES[key])
        run.require(raw["pins"]["parent_sha256"] == run.sha(run.encode(parent["pins"])), "different parent")
        run.require(raw["pins"]["source"] == parent["pins"]["source"], "different revision")
        raws.append(raw)
    return raws


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--pair", nargs=2, type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    old, new, delta = compare(*([report.read_bundle(p) for p in args.pair] if args.pair else archived()))
    for result in (old, new):
        key = result["source"]["revision"][:7]
        if args.output:
            root = args.output / key
            root.mkdir(parents=True, exist_ok=True)
            run.write(root / "summary.json", result)
        for row in result["rows"]:
            print(key, row["case"], row["deployment"], round(row["ratio"], 3),
                  "shift" if row["shift"] else "", row["variable"])
            for arm in run.ARMS:
                print(arm, [(round(r[arm]["ns_per_request"], 2), round(r[arm]["allocated_bytes_per_request"], 2))
                            for r in row["repeats"].values()])
    if args.output:
        run.write(args.output / "comparison.json", delta)


if __name__ == "__main__":
    main()
