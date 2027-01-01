"""Prepare independent generated controls and pin the plan before launching the harness."""
import gzip
import json
import shutil
import subprocess
import sys
from pathlib import Path

from audit import compare, digest, load
from xorshift import SEEDS, pair

HERE = Path("Benchmarks/Audit")


def save(path, data):
    path.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n", encoding="utf-8")


def pin(name, command, source, result, workload, build=None, counters=None):
    meta = dict(boundary="fresh-process", data_origin="generated", code_origin="generated",
                workload=workload, scheduler="none", skips=0, source_language="C" if build else "Python")
    if build:
        meta["build"] = build
    binary = Path(shutil.which(command[0]))
    source_hash = digest(source.read_bytes())
    stdout = json.dumps(result, separators=(",", ":")) + "\n"
    return dict(variant=name, command=command, source="sha256:" + source_hash, meta=meta,
                counter_pins=counters, artifacts={str(source): source_hash},
                executable_sha256=digest(binary.read_bytes()), stdout_sha256=digest(stdout.encode()))


def run(harness, out, rounds):
    out.mkdir(parents=True, exist_ok=True)
    left, right, result = pair(rounds)
    expected = dict(left=left, right=right, result=result, updates=rounds * 2)
    counters = dict(updates=expected["updates"], tasks=0, skips=0)
    source = HERE / "kernel.c"
    input_file = out / "input.json"
    save(input_file, dict(seeds=SEEDS, rounds=rounds))
    common = dict(name="audit-pair", track="A", input="generated-pair-v1", unit="updates",
                  units=expected["updates"], expect_json=expected, metrics_key="metrics")
    plan = dict(profile="xorshift32-pair", common=common, variants=[], work_key="updates", result_key="result")
    for variant, extra in (("separate", []), ("interleaved", ["-DINTERLEAVE"])):
        binary = out / variant
        build = ["cc", "-std=c11", "-O2", "-Wall", *extra, str(source), "-o", str(binary)]
        subprocess.run(build, check=True)
        command = [str(binary), *map(str, SEEDS), str(rounds)]
        plan["variants"].append(pin(variant, command, source, dict(expected, metrics=counters),
                                    "xorshift32-pair-v1", build, counters))
    return capture(harness, out, input_file, plan, "cc --version")


def application(harness, out):
    out.mkdir(parents=True, exist_ok=True)
    input_file = out / "pattern.gz"
    raw = bytes(range(256)) * 8192
    expected = dict(decoded=len(raw), digest=digest(raw))
    input_file.write_bytes(gzip.compress(raw, mtime=0))
    common = dict(name="archive-check", track="B", input="generated-pattern-v1", unit="decoded-bytes",
                  units=len(raw), expect_json=expected, metrics_key=None)
    plan = dict(profile="checked-json", common=common, variants=[], work_key="decoded", result_key="digest")
    source = HERE / "archive.py"
    for mode in ("buffered", "stream"):
        command = ["python3", "-B", str(source), mode, str(input_file)]
        plan["variants"].append(pin(mode, command, source, expected, "verify-archive-v1"))
    return capture(harness, out, input_file, plan, "python3 --version")


def capture(harness, out, input_file, plan, version):
    common = plan["common"]
    common.update(inputs={str(input_file): digest(input_file.read_bytes())}, workers=1,
                  warmup=2, repeat=7, harness_sha256=digest(harness.read_bytes()))
    save(out / "plan.json", plan)
    reports = []
    for v in plan["variants"]:
        name = v["variant"]
        path = out / (name + ".json")
        metadata = out / (name + ".meta.json")
        save(metadata, v["meta"])
        metrics = ["--metrics-key", common["metrics_key"]] if common["metrics_key"] else []
        subprocess.run([sys.executable, str(harness), "--name", common["name"], "--track", common["track"],
                        "--variant", name, "--source", v["source"], "--input", common["input"],
                        "--artifact", next(iter(v["artifacts"])), "--input-file", str(input_file),
                        "--workers", str(common["workers"]), "--unit", common["unit"],
                        "--units", str(common["units"]), "--warmup", str(common["warmup"]),
                        "--repeat", str(common["repeat"]), "--version-cmd", version, *metrics,
                        "--expect-json", json.dumps(common["expect_json"]), "--meta", str(metadata),
                        "--out", str(path), "--", *v["command"]], check=True, stdout=sys.stderr)
        reports.append(load(path))
    evidence = compare(plan, *reports)
    save(out / "audit.json", evidence)
    return evidence
