"""Sweep CIL stream worker limits against an already verified Dedup matrix."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
from statistics import median
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
TMP = ROOT / "tmp"
BIN = TMP / "dedup/bin"
CASES = ("unique", "aligned", "zeros", "simdev")
WIDTHS = (1, 2, 4, 8, None)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sample(expected, source, width):
    with tempfile.TemporaryDirectory(dir=TMP) as work:
        target = Path(work) / "out.ddp"
        args = ["dotnet", BIN / "Dedup.dll", "encode", "--input", source, "--output", target]
        if width is not None:
            args.extend(["--workers", str(width)])
        start = time.perf_counter_ns()
        raw = subprocess.check_output(args, timeout=120)
        elapsed = time.perf_counter_ns() - start
        row = json.loads(raw)
        for key in ("track", "mode", "scheduler", "cuts", "window", "input_sha256", "output_sha256",
                    "decisions_sha256", "input_bytes", "output_bytes", "chunks", "unique", "duplicates",
                    "compressions", "peak_reserved_bytes", "peak_raw_bytes", "batches", "zlib"):
            require(row[key] == expected[key], f"Changed work or output for {expected['case']} at {key}")
        require(row["verified"] and digest(target) == expected["output_sha256"], "Archive mismatch")
        require(1 <= row["peak_workers"] <= row["workers"] and (width is None or width == row["workers"])
                and (width != 1 or not row["queued"]), "Invalid worker accounting")
        stats = row["metrics"]
        return dict(case=expected["case"], requested=width, limit=row["workers"], peak=row["peak_workers"],
                    queued=row["queued"], process_ns=elapsed, encode_ms=1000 * stats["encode_ticks"] /
                    stats["frequency"], metrics=stats)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("matrix", type=Path)
    parser.add_argument("--repeat", type=int, choices=range(1, 31), default=5)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    require(not args.out.exists(), "Choose a fresh report path")
    matrix = json.loads(args.matrix.read_bytes())
    for name in ("Dedup.dll", "DedupRules.dll", "Monad.Runtime.dll"):
        require(digest(BIN / name) == matrix["assembly_sha256"][name], f"Rebuild matrix for {name}")
    expected = {r["case"]: r for r in matrix["B"] if r["mode"] == "cil" and r["cuts"] == "serial"
                and r["workers"] == 1 and r["native_exact"] and r["verified"]}
    inputs = {name: TMP / "dedup-reference/inputs" / (name + ".dat") for name in CASES}
    for name, source in inputs.items():
        require(name in expected and digest(source) == expected[name]["input_sha256"],
                f"Missing or unverified native control {name}")
    seed = 20261212
    rng = random.Random(seed)
    samples = []
    for _ in range(args.repeat):
        cells = [(name, width) for name in CASES for width in WIDTHS]
        rng.shuffle(cells)
        samples.extend(sample(expected[name], inputs[name], width) for name, width in cells)
    for name in CASES:
        for width in WIDTHS:
            rows = [r for r in samples if r["case"] == name and r["requested"] == width]
            print(name, width or "default", "encode_ms", round(median(r["encode_ms"] for r in rows), 3),
                  "cpu_ms", median(r["metrics"]["cpu_ms"] for r in rows),
                  "peak", median(r["peak"] for r in rows))
    report = dict(track="B", exploratory=True, matrix_sha256=digest(args.matrix),
                  script_sha256=digest(Path(__file__)), seed=seed, repeat=args.repeat,
                  cpu_override=os.environ.get("DOTNET_PROCESSOR_COUNT"), visible_cpus=os.cpu_count(),
                  samples=samples)
    with args.out.open("x") as target:
        json.dump(report, target, indent=2)
        target.write("\n")


if __name__ == "__main__":
    main()
