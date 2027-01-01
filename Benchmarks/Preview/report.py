"""Validate the four archived runs and build a portable, static HTML scorecard."""
import argparse
import gzip
from collections import defaultdict
import json
from pathlib import Path
from statistics import median

import evidence
import diagnostics
from evidence import HERE, ORDER, require
import metrics
import launches
import survey
import survey_repeat


def ratio(a, b):
    return None if not b else a / b


def classify(a, b, direction):
    if direction == "none" or not b:
        return "missing"
    r = a / b
    if .90 - 1e-12 <= r <= 1.10 + 1e-12:
        return "within"
    return "better" if (r < 1) == (direction == "less") else "worse"


def group_rows(tables):
    a, b, c, d = (tables[name] for name in ORDER)
    require(a.keys() == d.keys() < b.keys() == c.keys(), "Changed workload matrix")
    return compare_rows(tables)


def compare_rows(tables):
    """Compare present engines with the same named clock in each ordered pair."""
    a, b, c, d = (tables[name] for name in ORDER)
    require(a.keys() == d.keys() <= b.keys() == c.keys(), "Incompatible metric sets")
    output = []
    for key in b:
        row = {k: v for k, v in b[key].items() if k != "values"}
        captures = {}
        for label, table in tables.items():
            if key not in table:
                continue
            arm = table[key]
            require({k: v for k, v in arm.items() if k != "values"} == row and
                    arm["values"].keys() == b[key]["values"].keys(), f"Changed clock context {key}")
            captures[label] = arm["values"]
        changes = {}
        if key in a:
            for engine in b[key]["values"]:
                pairs = []
                for base, new in ((a, b), (d, c)):
                    x, y = base[key]["values"][engine], new[key]["values"][engine]
                    pairs.append(dict(ratio=ratio(y["value"], x["value"]), noisy=x["noisy"] or y["noisy"],
                                      band=classify(y["value"], x["value"], row["direction"])))
                changes[engine] = pairs
        output.append(row | dict(captures=captures, changes=changes))
    return output


def targets(rows):
    """One vote per eligible family. Both repeats appear separately."""
    grouped = defaultdict(list)
    for index, row in enumerate(rows):
        for engine, (control, group, goal) in row["target"].items():
            values, noise = [], []
            for name in ("preview-a", "preview-b"):
                v = row["captures"][name]
                require(v[engine]["value"] > 0 and v[control]["value"] > 0 and
                        v[engine]["n"] == v[control]["n"], "Unmatched target observations")
                values.append(v[engine]["value"] / v[control]["value"])
                noise.append(v[engine]["noisy"] or v[control]["noisy"])
            grouped[group, row["family"], goal].append(dict(index=index, engine=engine, ratios=values, noise=noise))
    result = []
    for (name, family, goal), items in sorted(grouped.items()):
        ratios = [median(i["ratios"][k] for i in items) for k in (0, 1)]
        result.append(dict(group=name, family=family, limit=goal, cases=items, ratios=ratios,
                           meets=[v <= goal for v in ratios]))
    return result


def results(rows):
    """Absolute targets don't enter cross-implementation ratios."""
    limits = {"Completion p95": 100, "Diagnostics p95": 250, "Valid edit p95": 250, "Repair p95": 250,
              "Private edit p95": 1000, "Read through verification p95": 10000, "First result p95": 50}
    result = []
    for index, row in enumerate(rows):
        title = row["metric"]
        if title == "Speedup" and row["workers"] in (4, 8):
            deployments = ("jit", "aot")
            goal = 3 if row["workers"] == 4 else 5
            title += f' · {row["workers"]} workers'
            sign = "≥"
        elif title in limits:
            deployments = ("aot",) if row["view"] == "Startup" else ("proof",)
            goal, sign = limits[title], "≤"
        else:
            continue
        for engine in deployments:
            observations = [row["captures"][k][engine] for k in ("preview-a", "preview-b")]
            values = [r["value"] for r in observations]
            result.append(dict(index=index, name=title, engine=engine, values=values, sign=sign, limit=goal,
                               meets=[v <= goal if sign == "≤" else v >= goal for v in values]))
    return result


# North Star family thresholds. Service latency is a per-load check.
PORTFOLIOS = {"JIT": 1.10, "AOT": 1.10, "Native": 1.25, "Wasm": 1.20, "RSS": 1.25}


def outcomes(pairs):
    pairs = list(pairs)
    met = sum(all(pair) for pair in pairs)
    missed = sum(not any(pair) for pair in pairs)
    return dict(total=len(pairs), met=met, missed=missed, split=len(pairs) - met - missed)


def coverage(families):
    groups = defaultdict(dict)
    for f in families:
        name, family = f["group"], f["family"]
        if name == "Service":
            continue
        require(name in PORTFOLIOS and f["limit"] == PORTFOLIOS[name] and
                family not in groups[name] and len(f["meets"]) == 2, "Invalid or duplicate family vote")
        groups[name][family] = f["meets"]
    result = []
    for name, limit in PORTFOLIOS.items():
        votes = outcomes(groups[name].values())
        total = votes["total"]
        if total < 5:
            status = "Insufficient" if total else "Unmeasured"
        elif votes["met"] * 5 >= 4 * total:
            status = "Met"
        elif (votes["met"] + votes["split"]) * 5 < 4 * total:
            status = "Missed"
        else:
            status = "Inconclusive"
        result.append(dict(group=name, limit=limit, status=status, needed=max(0, 5-total), **votes))
    return result


def repeated_band(ratios):
    a, b = (classify(x, 1, "less") for x in ratios)
    return a if a == b else "split"


def distribution(items):
    return {key: sum(item["band"] == key for item in items)
            for key in ("better", "within", "worse", "split")}


def processes(rows):
    """Compare the same application cases for both deployments, keeping startup."""
    engines = ("aot", "jit")
    excluded = []
    cases = {k: defaultdict(list) for k in engines}
    for index, row in enumerate(rows):
        if row["view"] != "Process":
            continue
        require((row["metric"], row["stat"], row["unit"], row["direction"]) ==
                ("Launch to exit", "median", "ms", "less"), "Changed process clock")
        runs = [row["captures"][k] for k in ("preview-a", "preview-b")]
        if row["family"] == "ripgrep" and row["case"].startswith("Direct host ·"):
            excluded.append(dict(index=index, reason="Same input as the ripgrep comparison, C# host control"))
            continue
        if not all(k in run for run in runs for k in engines):
            excluded.append(dict(index=index, reason="Missing paired JIT and AOT measurements"))
            continue
        for k in engines:
            ref = "csAot" if k == "aot" and "csAot" in row["references"] else "ref"
            require(all(ref in run and run[k]["n"] == run[ref]["n"] > 0 and
                        run[k]["value"] > 0 and run[ref]["value"] > 0 for run in runs),
                    "Invalid process reference or sample count")
            ratios = [run[k]["value"] / run[ref]["value"] for run in runs]
            noisy = any(run[k]["noisy"] or run[ref]["noisy"] for run in runs)
            cases[k][row["family"]].append(dict(index=index, ref=ref, ratios=ratios,
                                                noisy=noisy, band=repeated_band(ratios)))
    result = dict(excluded=excluded)
    for k in engines:
        groups, items = [], []
        for family, sample in sorted(cases[k].items()):
            ratios = [median(c["ratios"][i] for c in sample) for i in (0, 1)]
            groups.append(dict(family=family, ratios=ratios, band=repeated_band(ratios), cases=sample))
            items.extend(sample)
        changes = [rows[c["index"]]["changes"][k] for c in items if k in rows[c["index"]]["changes"]]
        result[k] = dict(groups=groups, count=len(items), cases=distribution(items), bands=distribution(groups),
                         ratios=[median(g["ratios"][i] for g in groups) if groups else None for i in (0, 1)],
                         baseline=len(changes), slower=sum(all(p["band"] == "worse" for p in pair)
                                                          for pair in changes))
    return result


def overview(rows, families, absolute):
    service = [c for f in families if f["group"] == "Service" for c in f["cases"]]
    return dict(process=processes(rows), coverage=coverage(families),
                absolute=outcomes(t["meets"] for t in absolute),
                service=outcomes([x <= 1.20 for x in c["ratios"]] for c in service))


def assemble(runs, pairs):
    tables = {k: metrics.collect(runs[k]) for k in ORDER}
    rows = group_rows(tables)
    families, absolute = targets(rows), results(rows)
    primary = runs["preview-a"]
    meta = {k: evidence.fields(runs[k].meta, "revision", "source", "archive", "driver", "phases", "files")
            for k in ORDER}
    return dict(schema="give.preview.scorecard.v1", runs=meta, host=primary.score["host"],
                runtime=primary.score["runtime"], rows=rows, families=families, targets=absolute,
                overview=overview(rows, families, absolute),
                controls=pairs, titles=metrics.TITLES, work=dict(
                    service=primary["service"]["bulk"]["counts"], project=primary["editor"]["model"],
                    edit=evidence.fields(primary["editor"]["warm"], "sharedBodies", "refreshed", "unrelatedRebinds"),
                    scaling=primary["scaling"]["work"], demand=primary["demand"]["cases"]))


def render(report):
    template = (HERE / "scorecard.html").read_text(encoding="utf8")
    require(template.count("<!--OBSERVATIONS-->") == 1, "Expected a unique evidence marker")
    data = json.dumps(report, allow_nan=False, separators=(",", ":"), sort_keys=True).replace("<", "\\u003c")
    return template.replace("<!--OBSERVATIONS-->", data)


def history_panel(folder):
    captures = {}
    comparisons = survey.compare(folder)
    for arm in ORDER:
        series = survey.read(folder, arm)["snapshot"]["series"]
        captures[arm] = {row["id"]: row["samples"] for row in series["metrics"]}
    rows = []
    for a, b in zip(comparisons["a"]["rows"], comparisons["b"]["rows"], strict=True):
        identity = a["id"]
        values = {name: s[identity] for name, s in captures.items() if identity in s}
        rows.append(dict(id=identity, a=a, b=b, samples=values))
    result = dict(rows=rows, publicSubset=comparisons["publicSubset"],
                  repeated=[row["id"] for row in comparisons["repeatedIncreases"]])
    if survey.filename(folder, "repeat").exists():
        result["retest"] = survey_repeat.check(survey.read(folder, "repeat"), folder)
    return result


def build(folder):
    runs, pairs = evidence.load(folder)
    receipts = {name: launches.verify(run) for name, run in runs.items()}
    report = assemble(runs, pairs)
    for name, proof in receipts.items():
        report["runs"][name]["launches"] = proof
    # A fresh four-arm campaign can be read before the later emitter is
    # measured. If present, the follow-up is an independently labeled view.
    if any(folder.glob("dense-preview-*.json.gz")):
        report["diagnostics"] = diagnostics.compare(folder)
        require(report["diagnostics"]["denseRevisions"]["original"] == runs["preview-a"].revision,
                "Different origin for Dense follow-up")
    if (folder / "repeat.json.gz").is_file():
        import release_repeat
        doc = evidence.parse(gzip.decompress((folder / "repeat.json.gz").read_bytes()))
        report["repeat"] = release_repeat.check(doc, runs)
    if (folder / "period.json.gz").is_file():
        import period_pair
        doc = evidence.parse(gzip.decompress((folder / "period.json.gz").read_bytes()))
        require(doc["revisions"]["baseline"] == runs["preview-a"].revision
                and doc["runs"]["baseline-a"]["build"]["api"] == runs["preview-a"]["domain"]["build"]["api"],
                "Unrelated Period comparison")
        report["period"] = period_pair.check(doc)
    if (folder / "survey").is_dir():
        report["survey"] = history_panel(folder)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--evidence", type=Path, default=HERE / "evidence")
    parser.add_argument("--json", type=Path, help="Write the audited comparison rows and both sets of deltas.")
    args = parser.parse_args()
    require(not args.output.exists() and (not args.json or (not args.json.exists() and args.json != args.output)),
            "Use a new path for each output")
    report = build(args.evidence)
    with args.output.open("x", encoding="utf8", newline="\n") as output:
        output.write(render(report))
    if args.json:
        with args.json.open("x", encoding="utf8", newline="\n") as output:
            json.dump(report, output, allow_nan=False, sort_keys=True, separators=(",", ":"))
    print("PASS", len(report["rows"]), "rows across four verified runs,", len(report["families"]),
          "family comparisons and", len(report["targets"]), "absolute targets")
