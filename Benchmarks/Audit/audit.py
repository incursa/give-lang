"""Offline, cross-variant check of two monadsharp.benchmark.v1 process reports."""
import argparse
import hashlib
import json
import math
import re
import statistics
import sys
from pathlib import Path

from xorshift import pair

SCHEMA = "monadsharp.benchmark.v1"
THREAD_ENV = ("DOTNET_PROCESSOR_COUNT", "OMP_NUM_THREADS", "RAYON_NUM_THREADS")
COMMON = ("name", "track", "input", "inputs", "units", "unit", "workers", "warmup", "repeat",
          "expect_json", "harness_sha256", "metrics_key")


def check(condition, reason):
    if not condition:
        raise ValueError(reason)


def encode(obj):
    return json.dumps(obj, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def load(path):
    def unique(pairs):
        result = dict(pairs)
        check(len(result) == len(pairs), "duplicate JSON key")
        return result

    obj = json.loads(path.read_bytes(), object_pairs_hook=unique)
    check(isinstance(obj, dict), "expected JSON object")
    encode(obj)  # Reject non-finite values, including overflow in an exponent.
    return obj


def equal(actual, expected, reason):
    # Python value equality alone equates True, 1 and 1.0.
    check(encode(actual) == encode(expected), reason)


def number(x):
    return type(x) in (int, float) and math.isfinite(x)


def sha(s):
    return isinstance(s, str) and re.fullmatch("[0-9a-f]{64}", s)


def validate_plan(plan):
    p = plan["common"]
    check(set(p) == set(COMMON), "common protocol fields")
    check(p["track"] in ("A", "B"), "track")
    for key in ("workers", "units", "warmup", "repeat"):
        check(type(p[key]) is int and p[key] > 0, "positive integer " + key)
    check(p["repeat"] >= 5, "fewer than five measured launches")
    check(sha(p["harness_sha256"]) and p["inputs"] and all(sha(h) for h in p["inputs"].values()),
          "missing harness or input pin")
    exp = p["expect_json"]
    work, result = plan["work_key"], plan["result_key"]
    check(work != result and exp[result] is not None and type(exp[result]) is not bool, "result witness")
    equal(exp[work], p["units"], "expected work differs from units")
    check(plan["profile"] in ("checked-json", "xorshift32-pair"), "unknown audit profile")
    if plan["profile"] == "xorshift32-pair":
        check(p["track"] == "A" and p["unit"] == "updates" and p["units"] % 2 == 0, "pair scope")
        a, b, total = pair(p["units"] // 2)
        equal(exp, dict(left=a, right=b, result=total, updates=p["units"]), "independent xorshift oracle")

    left, right = plan["variants"]
    check(left["variant"] != right["variant"], "same variant")
    check((left["command"], left["executable_sha256"]) != (right["command"], right["executable_sha256"]),
          "identical launch relabeled")
    for v in (left, right):
        meta = v["meta"]
        check(sha(v["executable_sha256"]) and v["source"] and v["command"], "implementation identity")
        check(v["artifacts"] and all(sha(h) for h in v["artifacts"].values()), "missing implementation pin")
        if p["metrics_key"] is not None:
            check(v["counter_pins"] and all(number(n) and n >= 0 for n in v["counter_pins"].values()),
                  "missing counter pins")
            if work in v["counter_pins"]:
                equal(v["counter_pins"][work], p["units"], "counter work differs from units")
        check(meta["boundary"] == "fresh-process", "kernel-only time cannot substitute for process time")
        for key in ("data_origin", "code_origin"):
            origin = meta[key]
            check(origin in ("generated", "upstream", "adapted"), "unclassified origin")
            if origin != "generated":
                ref = meta[key + "_ref"]
                check(all(ref[k] for k in ("url", "revision", "license")), "upstream attribution")
    for key in ("data_origin", "data_origin_ref", "workload"):
        equal(left["meta"].get(key), right["meta"].get(key), "incompatible " + key)
    check(left["meta"]["workload"], "missing workload identity")


def distribution(values):
    ordered = sorted(values)
    return dict(min=ordered[0], max=ordered[-1], mean=statistics.mean(values),
                median=statistics.median(values), stdev=statistics.stdev(values),
                p95=ordered[math.ceil(len(values) * 0.95) - 1])


def inspect(report, common, variant):
    check(report["schema"] == SCHEMA and report["status"] == "ok", "unsuccessful or unknown report")
    payload = {k: v for k, v in report.items() if k != "sha256"}
    check(report["sha256"] == digest(encode(payload)), "report seal")
    p = report["protocol"]
    for key in COMMON:
        equal(p[key], common[key], "protocol mismatch " + key)
    for key in ("variant", "command"):
        equal(p[key], variant[key], "launch mismatch " + key)
    command = p["command"]
    equal(report["argv"][-len(command) - 1:], ["--", *command], "recorded command mismatch")
    for key in ("meta", "source", "executable_sha256", "artifacts"):
        equal(report[key], variant[key], "provenance mismatch " + key)
    equal(p["meta_sha256"], digest(encode(report["meta"])), "metadata digest")
    check(not any(k in report or k in report["summary"] for k in ("speedup", "speedup_pct", "speedup_ratio")),
          "embedded speedup claim")
    check(all(p[k] is None for k in ("expect_text", "expect_sha256", "expect_file")), "mixed output modes")
    variables = p["environment"]["variables"]
    check(all(variables[k] == str(p["workers"]) for k in THREAD_ENV), "worker settings")
    samples = report["samples"]
    check(len(samples) == p["warmup"] + p["repeat"], "missing or extra samples")
    for i, s in enumerate(samples):
        warm = i < p["warmup"]
        equal([s["phase"], s["index"]], ["warmup" if warm else "measure", i if warm else i - p["warmup"]],
              "phase or index")
        equal([s["correct"], s["exit_code"]], [True, 0], "failed sample")
        equal(s["checked"], p["expect_json"], "work or output mismatch")
        check(s["stdout_bytes"] > 0 and sha(s["stdout_sha256"]), "missing output")
        if "stdout_sha256" in variant:
            equal(s["stdout_sha256"], variant["stdout_sha256"], "output byte mismatch")
        check(all(number(s[k]) and s[k] >= 0 for k in ("wall_s", "cpu_s", "system_s", "user_s"))
              and s["wall_s"] > 0, "invalid duration")
        check(type(s["wall_ns"]) is int and s["wall_ns"] > 0
              and s["wall_ns"] / 1e9 == s["wall_s"], "wall time units")
        check(math.isclose(s["cpu_s"], s["user_s"] + s["system_s"]), "CPU accounting")
        check(number(s["units_per_s"]) and math.isclose(s["units_per_s"], p["units"] / s["wall_s"]),
              "throughput denominator")
        if p["metrics_key"] is not None:
            check(s["counters"] and all(number(v) and v >= 0 for v in s["counters"].values()), "counters")
            for counter, expected in variant["counter_pins"].items():
                equal(s["counters"][counter], expected, "counter mismatch " + counter)
        else:
            check("counters" not in s, "undeclared counters")

    measured = samples[p["warmup"]:]
    for field in ("wall_s", "cpu_s", "units_per_s", "peak_rss_bytes"):
        if field == "peak_rss_bytes" and not all(field in s for s in measured):
            check(field not in report["summary"], "partial RSS summary")
            continue
        stats = distribution([s[field] for s in measured])
        for key, value in stats.items():
            actual = report["summary"][field][key]
            check(number(actual) and math.isclose(actual, value, rel_tol=1e-12), "incorrect summary " + field)
    wall = distribution([s["wall_s"] for s in measured])
    return {"variant": p["variant"], "report_sha256": report["sha256"], "wall_s": wall,
            "cv": wall["stdev"] / wall["mean"], "measured": len(measured), "warmup": p["warmup"]}


def compare(plan, reference, candidate, claim=None):
    validate_plan(plan)
    common = plan["common"]
    a, b = [inspect(doc, common, variant) for doc, variant in zip((reference, candidate), plan["variants"])]
    for key in ("environment", "timeout"):
        equal(reference["protocol"][key], candidate["protocol"][key], "different " + key)
    check(reference["started_utc"] != candidate["started_utc"], "reused launch")
    ratio = a["wall_s"]["median"] / b["wall_s"]["median"]
    warnings = []
    if max(a["cv"], b["cv"]) > 0.10:
        warnings.append("high_variance")
    if a["wall_s"]["min"] <= b["wall_s"]["max"] and b["wall_s"]["min"] <= a["wall_s"]["max"]:
        warnings.append("overlapping_ranges")
    if claim is not None:
        check(number(claim) and claim > 1 and ratio > 1, "no observed speedup")
        check(math.isclose(claim, ratio, rel_tol=0.005), "incorrect claimed ratio")
        check(not warnings, "unsupported ratio claim under noise")
    return dict(status="exploratory", track=common["track"], plan_sha256=digest(encode(plan)),
                reference=a, candidate=b, warnings=warnings, observed_median_ratio=ratio,
                speedup_established=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("plan", "reference", "candidate"):
        parser.add_argument(key, type=Path)
    parser.add_argument("--claim", type=float, help="challenge proposed reference/candidate ratio above one")
    args = parser.parse_args()
    try:
        evidence = compare(load(args.plan), load(args.reference), load(args.candidate), args.claim)
    except (ValueError, KeyError, TypeError, IndexError, OSError, OverflowError, AttributeError) as error:
        print(json.dumps({"status": "rejected", "reason": str(error)}))
        return 1
    print(json.dumps(evidence, indent=2, allow_nan=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
