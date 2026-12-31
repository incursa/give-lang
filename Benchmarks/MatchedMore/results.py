"""Replay every launch, then compare only matched revisions of the same workload."""
import argparse
import gzip
import json
from pathlib import Path
from statistics import median

from capture import HERE, PROTOCOL, fixtures, harness, model, run


def read_bundle(path, expected=None):
    data = path.read_bytes()
    if expected:
        run.require(run.sha(data) == expected, "evidence digest")
    canonical = gzip.decompress(data)
    raw = json.loads(canonical)
    run.require(run.encode(raw) == canonical, "noncanonical evidence")
    return raw


def measured_work(case, expected):
    wire, trace = expected
    status, *values, digest = wire.split("|")
    if case.name.startswith("labels-"):
        names = ("input_bytes", None, None, None, None, "output_bytes")
    else:
        names = ("requests", "first", "second", "third", "released", "replies")
    result = {k: int(v) for k, v in zip(names, values, strict=True) if k}
    return dict(**result, status=status, digest=digest, trace_sha256=run.sha(trace.encode()))


def stats(observation, divisor):
    first, batches = observation
    ns = [x / divisor for x, _ in batches]
    allocated = [y / divisor for _, y in batches]
    mid = median(ns)
    return dict(first_query_ns=first, batches=len(ns), median_ns=mid, min_ns=min(ns), max_ns=max(ns),
                median_bytes=median(allocated), min_bytes=min(allocated), max_bytes=max(allocated),
                variable=(max(ns) - min(ns)) / mid > .10)


def summarize(raw, inputs):
    pins = raw["pins"]
    run.require(pins["controls"] == run.CONTROLS and pins["host"]["runtime"] == "10.0.16", "runtime settings")
    run.require(pins["fixtures"] == fixtures(inputs), "changed inputs")
    run.require(pins["harness"] == harness() and pins["harness"]["Protocol.md"] == PROTOCOL, "changed protocol")
    parsed = {p: run.validate(raw[p], p, inputs) for p in ("check", "A", "B")}
    checks, rows = [], []
    for case, expected in inputs.items():
        family, mode = case.name.split("-", 1)
        checked = dict(family=family, case=mode, work=measured_work(case, expected), input_sha256=case.sha)
        checks.append(checked)
        if not case.queries:
            continue
        divisor = 1 if family == "labels" else 2048
        if divisor > 1:
            run.require(checked["work"]["requests"] == checked["work"]["replies"] == divisor, "bad divisor")
        for runtime in run.RUNTIMES:
            repeats, variable = {}, []
            for phase in ("A", "B"):
                arms = {arm: stats(parsed[phase][case, runtime, arm], divisor) for arm in run.ARMS}
                variable.extend(phase + "/" + arm for arm in run.ARMS if arms[arm]["variable"])
                ratio = arms["give"]["median_ns"] / arms["cs"]["median_ns"]
                repeats[phase] = dict(**arms, ratio=ratio, within=ratio <= 1.10)
            a, b = repeats.values()
            ratio = median((a["ratio"], b["ratio"]))
            medians = {arm: {field: median(r[arm]["median_" + field] for r in repeats.values())
                             for field in ("ns", "bytes")} for arm in run.ARMS}
            rows.append(dict(**checked, deployment=runtime, repeats=repeats, medians=medians,
                             unit="request" if divisor > 1 else "traversal", units_per_batch=case.queries * divisor,
                             ratio=ratio, within=ratio <= 1.10, disagreement=a["within"] != b["within"],
                             over_two_both=min(a["ratio"], b["ratio"]) > 2, variable=variable,
                             shift=abs(b["ratio"] / a["ratio"] - 1) > .10))
    return dict(schema="give.matched.more.v1", eligible=False, source=pins["source"], host=pins["host"],
                evidence_sha256=run.sha(run.encode(raw)), controls=pins["controls"],
                harness_sha256=run.sha(run.encode(pins["harness"])),
                checked_launches=len(raw["check"]), timed_launches=len(raw["A"]) + len(raw["B"]),
                checks=checks, rows=rows)


def compare(before, after, inputs):
    for key in ("controls", "host", "fixtures", "harness"):
        run.require(before["pins"][key] == after["pins"][key], "changed " + key)
    old, new = (summarize(raw, inputs) for raw in (before, after))
    run.require(old["source"]["revision"] != new["source"]["revision"], "same revision")
    a, b = (raw["pins"]["binaries"] for raw in (before, after))
    changes = sorted(k for k in set(a) | set(b) if a.get(k) != b.get(k))
    rows = []
    for x, y in zip(old["rows"], new["rows"], strict=True):
        key = {k: x[k] for k in ("family", "case", "deployment", "input_sha256", "work", "unit")}
        run.require(all(y[k] == v for k, v in key.items()), "mismatched work")
        arms = {}
        for arm in run.ARMS:
            prev, now = x["medians"][arm], y["medians"][arm]
            arms[arm] = dict(before=prev, after=now, time_change=now["ns"] / prev["ns"] - 1,
                             bytes_change=now["bytes"] - prev["bytes"])
        rows.append(dict(**key, **arms, before=x["ratio"], after=y["ratio"],
                         ratio_change=y["ratio"] / x["ratio"] - 1, variable=bool(x["variable"] or y["variable"]),
                         control_moved=abs(arms["cs"]["time_change"]) > .10,
                         disagreement=x["disagreement"] or y["disagreement"], shift=x["shift"] or y["shift"]))
    return [old, new], dict(schema="give.matched.more.delta.v1", eligible=False, host=old["host"],
                            sources=[old["source"], new["source"]], changed_files=changes,
                            evidence_sha256=[old["evidence_sha256"], new["evidence_sha256"]], rows=rows)


def archived(root=HERE / "evidence"):
    hashes = run.load(root / "sha256.json")
    run.require(len(hashes) in (1, 2), "expected one or two campaigns")
    if root == HERE / "evidence":
        run.require(next(iter(hashes)) == "b5eb9f9", "unexpected baseline")
    run.require(all(len(key) == 7 and all(c in "0123456789abcdef" for c in key) for key in hashes),
                "invalid revision prefix")
    campaigns = []
    for key, checksum in hashes.items():
        raw = read_bundle(root / (key + ".json.gz"), checksum["bundle"])
        pins = raw["pins"]
        run.require(pins["source"]["revision"][:7] == key, "revision mismatch")
        api = root / (key + ".api.json")
        run.require(run.digest(api) == pins["binaries"]["Flows/lib/api.json"], "changed generated manifest")
        decision = root / (key + ".inspect.json")
        run.require(run.digest(decision) == checksum["inspection"], "changed lowering report")
        info = run.load(decision)
        run.require(info["sources"][0]["sha256"] == pins["harness"]["Flows.msf"], "inspection drift")
        campaigns.append(raw)
    return campaigns


def diagnostics(summaries, root):
    baseline = None
    revisions = []
    for result in summaries:
        revision = result["source"]["revision"]
        key = revision[:7]
        api = run.load(root / (key + ".api.json"))
        info = run.load(root / (key + ".inspect.json"))
        exports = {entry["name"]: entry for entry in api["exports"]}
        run.require(set(exports) == {"Directory", "Balance", "Labels"}, "incorrect functions")
        semantic = {name: {k: e[k] for k in ("parameters", "returnKind", "isAsync", "clrImports",
                                               "roots", "graph")} for name, e in exports.items()}
        if baseline is None:
            baseline = semantic
        run.require(semantic == baseline, "changed graph or API")
        positions = {(row["family"], row["case"], row["deployment"]): row for row in result["rows"]}
        contrasts = []
        for family in ("directory", "balance"):
            for deployment in run.RUNTIMES:
                base = positions[family, "cached", deployment]["medians"]
                for case in ("fresh", "held"):
                    alternative = positions[family, case, deployment]["medians"]
                    inc = {arm: alternative[arm]["bytes"] - base[arm]["bytes"] for arm in run.ARMS}
                    contrasts.append(dict(family=family, deployment=deployment, case=case, extra_bytes_vs_cached=inc,
                                          give_minus_cs_bytes=alternative["give"]["bytes"] - alternative["cs"]["bytes"]))
        revisions.append(dict(revision=revision, plan_sha256=info["planSha256"],
                              graph_sha256=run.sha(run.encode(semantic)),
                              lowering={e["name"]: e["cil"] for e in info["exports"]}, contrasts=contrasts))
    return dict(schema="give.matched.more.diagnostics.v1", eligible=False, revisions=revisions)


def main():
    cli = argparse.ArgumentParser()
    group = cli.add_mutually_exclusive_group()
    group.add_argument("--bundles", nargs="+", type=Path)
    group.add_argument("--archive", type=Path, default=HERE / "evidence")
    cli.add_argument("--output", type=Path)
    args = cli.parse_args()
    bundles = [read_bundle(path) for path in args.bundles] if args.bundles else archived(args.archive)
    inputs = {c: model.oracle(c) for c in model.cases()}
    run.require(len(bundles) in (1, 2), "one campaign or a pair required")
    if len(bundles) == 2:
        summaries, delta = compare(*bundles, inputs)
    else:
        summaries, delta = [summarize(bundles[0], inputs)], None
    if not args.bundles:
        analysis = diagnostics(summaries, args.archive)
        for item in analysis["revisions"]:
            print(item["revision"][:7], [(k, v["strategy"], v["reason"]) for k, v in item["lowering"].items()])
    for result in summaries:
        key = result["source"]["revision"][:7]
        if args.output:
            root = args.output / key
            root.mkdir(parents=True, exist_ok=True)
            run.write(root / "summary.json", result)
        print(key, result["checked_launches"], "checks", result["timed_launches"], "timed")
        for row in result["rows"]:
            m = row["medians"]
            print(row["family"], row["case"], row["deployment"], round(row["ratio"], 3),
                  *(round(m[a][f], 2) for f in ("ns", "bytes") for a in run.ARMS),
                  *(k for k in ("variable", "shift", "disagreement") if row[k]))
    if args.output and not args.bundles:
        run.write(args.output / "diagnostics.json", analysis)
    if args.output and delta:
        run.write(args.output / "comparison.json", delta)


if __name__ == "__main__":
    main()
