"""Offline replay for bounded streams. Validate each launch and recompute the paired ratios."""
import argparse
import gzip
import json
from pathlib import Path
from statistics import median

import run

ARCHIVES = {
    "82371e0": "9dd68db69fc2c96c57d75a4b929c3c2fe2fe600cb0ec15577de25b881cf32b33",
    "324ab82": "1079d3a73ca026a9eabf20a2330325b9dcd0a03aab2878d41593cfdc08129bac",
}
FIELDS = {
    "Http": ("decoded", "decoder_bytes", None, "below400", "client", "server", None),
    "Settlement": ("decoded", "decoder_bytes", None, None, "total", None, None),
    "Alerts": ("visits", "read_bytes", "read_calls", "published", None, None, "digest"),
    "Dispatch": ("projected", "committed_bytes", "decisions", "committed", "receipt", "copies", "digest"),
}


def read_bundle(path, expected_digest=None):
    data = path.read_bytes()
    if expected_digest:
        run.require(run.sha(data) == expected_digest, "archive digest mismatch")
    raw = gzip.decompress(data)
    result = json.loads(raw)
    run.require(run.encode(result) == raw, "expected canonical evidence")
    return result


def arm_stats(observation):
    first, samples = observation
    ns, allocated = zip(*samples)
    mid = median(ns)
    return dict(first_call_ns=first, observations=len(samples),
                median_ns=mid, min_ns=min(ns), max_ns=max(ns),
                allocation_bytes_per_query=dict(median=median(allocated), low=min(allocated), high=max(allocated)),
                variable=(max(ns) - min(ns)) / mid > .10)


def work(case, wire):
    status, *values = wire.split("|")
    result = {"status": status}
    for name, value in zip(FIELDS[case.family], values, strict=True):
        if name:
            result[name] = value if name == "digest" else int(value)
    return result


def summarize(raw, inputs):
    pins = raw["pins"]
    run.require(pins["harness"] == run.harness() and pins["harness"]["Protocol.md"] == run.PROTOCOL,
                "different protocol or harness")
    run.require(pins["controls"] == run.CONTROLS and pins["host"]["runtime"] == "10.0.16", "different runtime")
    fixtures = {case.file: dict(sha=case.sha, oracle=run.sha(run.encode(expected)),
                               queries=case.queries, bytes=len(case.data)) for case, expected in inputs.items()}
    run.require(pins["fixtures"] == fixtures, "fixture drift")
    validated = {p: run.validate(raw[p], p, inputs) for p in ("check", "A", "B")}
    rows, checks = [], []
    for case, (wire, trace) in inputs.items():
        checked = dict(family=case.family, case=case.name, input_sha256=case.sha, bytes=len(case.data),
                       work=work(case, wire), trace_sha256=run.sha(trace.encode()))
        checks.append(checked)
        if not case.queries:
            continue
        for runtime in run.RUNTIMES:
            repeats = {}
            variable = []
            for phase in ("A", "B"):
                stats = {arm: arm_stats(validated[phase][case, runtime, arm]) for arm in run.ARMS}
                variable.extend(phase + "/" + arm for arm, sample in stats.items() if sample["variable"])
                ratio = stats["give"]["median_ns"] / stats["cs"]["median_ns"]
                repeats[phase] = dict(**stats, ratio=ratio, within=ratio <= 1.10)
            a, b = repeats.values()
            ratio = median((a["ratio"], b["ratio"]))
            scope = "compiled loop" if case.family in ("Http", "Settlement") else "binding diagnostic"
            rows.append(dict(**checked, deployment=runtime, scope=scope, queries_per_batch=case.queries,
                             repeats=repeats, ratio=ratio, within=ratio <= 1.10, variable=variable,
                             shift=abs(b["ratio"] / a["ratio"] - 1) > .10,
                             disagreement=a["within"] != b["within"]))
    return dict(schema="give.matched.streams.v1", eligible=False, source=pins["source"], host=pins["host"],
                controls=pins["controls"], harness_sha256=run.sha(run.encode(pins["harness"])),
                evidence_sha256=run.sha(run.encode(raw)), checked_launches=len(raw["check"]),
                timed_launches=len(raw["A"]) + len(raw["B"]), checks=checks, rows=rows)


def compare(before, after, inputs):
    for key in ("harness", "fixtures", "controls", "host"):
        run.require(before["pins"][key] == after["pins"][key], "changed " + key)
    old, new = (summarize(raw, inputs) for raw in (before, after))
    run.require(old["source"]["revision"] != new["source"]["revision"], "same revision")
    a, b = (raw["pins"]["binaries"] for raw in (before, after))
    rules = "src/Benchmarks/StreamPilot/Rules/"
    run.require({k: v for k, v in a.items() if k.startswith(rules)} ==
                {k: v for k, v in b.items() if k.startswith(rules)}, "changed dispatch workload")
    changes = sorted(k for k in set(a) | set(b) if a.get(k) != b.get(k))
    rows = []
    for x, y in zip(old["rows"], new["rows"], strict=True):
        key = {k: x[k] for k in ("family", "case", "deployment", "scope", "input_sha256", "work")}
        run.require(all(y[k] == v for k, v in key.items()), "mismatched work")
        def estimate(row, arm):
            return median(r[arm]["median_ns"] for r in row["repeats"].values())
        scale = {arm: estimate(y, arm) / estimate(x, arm) for arm in run.ARMS}
        rows.append(dict(**key, before=x["ratio"], after=y["ratio"], relative_change=y["ratio"] / x["ratio"] - 1,
                         after_over_before=scale, variable=bool(x["variable"] or y["variable"]),
                         disagreement=x["disagreement"] or y["disagreement"], shift=x["shift"] or y["shift"]))
    return old, new, dict(schema="give.matched.streams.delta.v1", eligible=False,
                          sources=[old["source"], new["source"]], host=old["host"],
                          evidence_sha256=[old["evidence_sha256"], new["evidence_sha256"]],
                          changed_files=changes, rows=rows)


def main():
    cli = argparse.ArgumentParser()
    cli.add_argument("--output", type=Path)
    cli.add_argument("--pair", nargs=2, type=Path, help="two independently captured bundles, in revision order")
    args = cli.parse_args()
    raws = ([read_bundle(path) for path in args.pair] if args.pair else
            [read_bundle(run.HERE / "evidence" / (name + ".json.gz"), sha) for name, sha in ARCHIVES.items()])
    inputs = {case: run.oracle(case) for case in run.cases()}
    old, new, delta = compare(*raws, inputs)
    for result in (old, new):
        rev = result["source"]["revision"][:7]
        print(rev, "validated", result["checked_launches"], "checks and", result["timed_launches"], "timed launches")
        if args.output:
            root = args.output / rev
            root.mkdir(parents=True, exist_ok=True)
            run.write(root / "summary.json", result)
    if args.output:
        run.write(args.output / "comparison.json", delta)
    for row in delta["rows"]:
        flags = " ".join(k for k in ("variable", "disagreement", "shift") if row[k])
        print(row["family"], row["case"], row["deployment"], round(row["before"], 4), round(row["after"], 4), flags)


if __name__ == "__main__":
    main()
