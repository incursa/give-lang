"""Check and compare private Give survey runs. Positive deltas mean more cost."""
import argparse
import collections
import hashlib
import json
import math
from pathlib import Path
import re
import statistics
import sys


def require(ok, why):
    if not ok:
        raise ValueError(why)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def canonical(data):
    return json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def unique(items):
    result = dict(items)
    require(len(result) == len(items), "duplicate JSON key")
    return result


def digest(value):
    require(isinstance(value, str) and re.fullmatch("[0-9a-f]{64}", value), "invalid SHA-256")
    return value


def validate(doc):
    require(doc["schema"] == "give.survey.v1", "unknown series")
    require(isinstance(doc["revision"], str) and doc["revision"].strip(), "missing revision")
    digest(doc["source_sha256"])
    require(re.fullmatch("[0-9a-f]{40}", doc["source_revision"])
            and doc["source_revision"].startswith(doc["revision"]), "invalid revision pin")
    require(isinstance(doc["overlay"], dict) and doc["overlay"]
            and sha(canonical(doc["overlay"])) == doc["survey_sha256"], "survey mismatch")
    for pin in doc["overlay"].values():
        digest(pin)
    require(doc["host"] and isinstance(doc["host"], dict)
            and sha(canonical(doc["host"])) == doc["host_sha256"], "host mismatch")
    index = {}
    require(isinstance(doc["metrics"], list) and doc["metrics"], "empty series")
    for file, pin in doc["evidence_sha256"].items():
        require(file.startswith("tmp/") and ".." not in Path(file).parts, "invalid evidence name")
        digest(pin)
    for m in doc["metrics"]:
        key = m["id"]
        require(all(isinstance(m[k], str) and m[k] for k in ("family", "case", "variant", "boundary", "reason"))
                and type(m["workers"]) is int and m["workers"] >= 0 and m["unit"] in ("ms", "bytes"), key)
        expected = "/".join((m["family"], m["case"], m["variant"], str(m["workers"]), m["boundary"], m["unit"]))
        require(expected == key and key not in index, "invalid or duplicate metric " + key)
        digest(m["input_sha256"])
        require(isinstance(m["work"], dict) and m["work"] and sha(canonical(m["work"])) == m["work_sha256"],
                "work mismatch " + key)
        require(m["evidence"] in doc["evidence_sha256"], "missing evidence " + key)
        samples = m["samples"]
        require(isinstance(samples, list) and samples and type(m["n"]) is int and len(samples) == m["n"]
                and all(type(x) in (int, float) and math.isfinite(x) and x >= 0 for x in samples), key)
        median = statistics.median(samples)
        cv = statistics.stdev(samples) / statistics.mean(samples) if len(samples) > 1 and any(samples) else 0
        for k, value in (("median", median), ("min", min(samples)), ("max", max(samples)), ("cv", cv)):
            require(type(m[k]) in (int, float) and math.isclose(value, m[k], rel_tol=1e-12), f"bad {key} {k}")
        require(m["variable"] is (cv > .1 or max(samples) - min(samples) > median * .25), "noise flag " + key)
        require(type(m["comparable"]) is bool and (not m["comparable"] or len(samples) >= 5)
                and m["label"] == ("comparable" if m["comparable"] else "descriptive"), "eligibility " + key)
        index[key] = m
    return index


def read(path):
    doc = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique)
    if doc.get("schema") == "give.history.v1":
        require(sha(canonical(doc["series"])) == doc["sha256"], "history seal mismatch")
        doc = doc["series"]
    validate(doc)
    return doc


def freeze(doc, root, output):
    # Check the files before moving a series out of its survey workspace.
    validate(doc)
    tmp = (root / "tmp").resolve(strict=True)
    for name, pin in doc["overlay"].items():
        require(Path(name).name == name and sha((root / "Benchmarks" / "Survey" / name).read_bytes()) == pin,
                "changed survey " + name)
    for file, pin in doc["evidence_sha256"].items():
        p = (root / file).resolve(strict=True)
        require(p.is_relative_to(tmp) and sha(p.read_bytes()) == pin, "changed evidence " + file)
    series = {k: doc[k] for k in ("schema", "host", "revision", "host_sha256", "source_sha256",
                                    "source_revision", "overlay", "survey_sha256", "evidence_sha256")}
    series["metrics"] = [{k: v for k, v in m.items() if k != "observations"} for m in doc["metrics"]]
    validate(series)
    data = dict(schema="give.history.v1", series=series, sha256=sha(canonical(series)))
    with output.open("x", encoding="utf-8") as stream:
        json.dump(data, stream, sort_keys=True, separators=(",", ":"), allow_nan=False)
        stream.write("\n")
    return dict(revision=doc["revision"], metrics=len(series["metrics"]), sha256=data["sha256"])


def compare(base, head, threshold=10):
    require(math.isfinite(threshold) and threshold > 0, "expected a positive percent threshold")
    left, right = validate(base), validate(head)
    rows = []
    for key in sorted(left.keys() | right.keys()):
        a, b = left.get(key), right.get(key)
        row = dict(id=key, before=a and a["median"], after=b and b["median"])
        rows.append(row)
        if a is None or b is None:
            row["status"] = "added" if a is None else "missing"
            continue
        changed = [k for k in ("input_sha256", "work_sha256") if a[k] != b[k]]
        for field in ("host_sha256", "survey_sha256"):
            if base[field] != head[field]:
                changed.append(field)
        if changed:
            row.update(status="incompatible", changed=changed)
        elif not a["comparable"] or not b["comparable"]:
            row.update(status="descriptive", reasons=[m["reason"] for m in (a,b) if not m["comparable"]])
        elif a["variable"] or b["variable"]:
            row.update(status="rerun", reason="sample variation")
        elif a["median"] == 0 and b["median"] != 0:
            row.update(status="rerun", reason="zero baseline")
        else:
            delta = 100 * (b["median"] - a["median"]) / a["median"] if a["median"] else 0
            row["change_percent"] = round(delta, 4)
            if abs(delta) < threshold:
                row["status"] = "within_threshold"
            elif a["max"] >= b["min"] and b["max"] >= a["min"]:
                row.update(status="rerun", reason="overlapping samples")
            else:
                row["status"] = "possible_regression" if delta > 0 else "possible_improvement"
    def identity(doc):
        return {k: doc[k] for k in ("source_revision", "source_sha256", "host_sha256", "survey_sha256")}
    return dict(schema="give.comparison.v1", baseline=identity(base), candidate=identity(head),
                threshold_percent=threshold, summary=dict(collections.Counter(r["status"] for r in rows)), rows=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True, dest="command")
    archive = commands.add_parser("freeze")
    archive.add_argument("series", type=Path)
    archive.add_argument("root", type=Path)
    archive.add_argument("output", type=Path)
    check = commands.add_parser("compare")
    check.add_argument("baseline", type=Path)
    check.add_argument("candidate", type=Path)
    check.add_argument("--percent", type=float, default=10)
    check.add_argument("--fail-on-regression", action="store_true")
    args = parser.parse_args()
    if args.command == "freeze":
        print(json.dumps(freeze(read(args.series), args.root, args.output)))
        return 0
    report = compare(read(args.baseline), read(args.candidate), args.percent)
    print(json.dumps(report, indent=2, allow_nan=False))
    return int(args.fail_on_regression and "possible_regression" in report["summary"])


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, KeyError, TypeError, AttributeError, OverflowError, OSError) as error:
        print("Cannot compare survey:", error, file=sys.stderr)
        sys.exit(2)
