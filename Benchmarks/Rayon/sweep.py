"""Check one prebuilt executable and emit a reproducible, exploratory warm sweep."""

import argparse
import datetime
import hashlib
import json
import platform
import random
import statistics
import subprocess
from pathlib import Path


# Independent arithmetic oracle, with modulo after each multiply in each step.
def step(value):
    value ^= value * 8192 % 2**32
    value ^= value // 131072
    return value ^ (value * 32 % 2**32)


def oracle(sizes):
    results = {}
    left, right, done = 123456789, 987654321, 0
    for size in sorted(sizes):
        for _ in range(done, size):
            left, right = step(left), step(right)
        done = size
        results[size] = (left + right) % 2**32
    return results


def require(condition, detail):
    if not condition:
        raise ValueError(detail)


def checked(binary, expected, rounds, reps, workers, mode, *batch):
    args = [rounds, reps, workers, mode, *batch]
    row = json.loads(subprocess.check_output([binary, *map(str, args)]))
    for key, value in zip(("rounds", "reps", "workers", "mode"), args):
        require(row[key] == value, (args, row))
    require(row["pair"] == expected[rounds], (args, row))
    if mode == "probe":
        migrated = row["migrated_right"]
        require(0 <= row["overlapping_intervals"] <= migrated <= reps, row)
        require(row["different_workers"] == migrated, row)
        require(workers != 1 or migrated == 0, row)
    else:
        pairs, grain, policy = batch or (1, 1, "reuse")
        require(row["pairs"] == pairs and row["grain"] == grain, row)
        require(row["fresh"] == (policy == "fresh"), row)
        require(row["checksum"] == expected[rounds] * pairs % 2**32, row)
        require(row["metrics"] == dict(logical_chains=2 * pairs * reps,
                                       skipped=0, cancelled=0), row)
        samples = row["samples_ns"]
        require(len(samples) == reps and row["warmup"] == 3, row)
        require(all(type(ns) is int and ns >= 0 for ns in samples), row)
        row["median_ns"] = statistics.median(samples)
        row["p95_ns"] = sorted(samples)[(95 * reps - 1) // 100]
    return row


def cases():
    for rounds in (0, 1, 100, 1000, 10000, 100000, 1000000, 8000000):
        reps = 101 if rounds <= 100000 else 11
        for mode, workers in (("seq", 1), ("fused", 1), ("rayon", 1),
                              ("rayon", 2), ("dispatch", 2)):
            yield rounds, reps, workers, mode
        for workers in (1, 2):
            yield rounds, reps, workers, "probe"
    for rounds in (0, 256, 2048, 16384):
        yield rounds, 21, 1, "batch-seq", 128, 8, "reuse"
        for grain in (1, 8, 128):
            yield rounds, 21, 2, "batch-rayon", 128, grain, "reuse"
    for mode, workers in (("batch-seq", 1), ("batch-rayon", 2)):
        for policy in ("fresh", "reuse"):
            yield 1, 31, workers, mode, 262144, 1024, policy


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("binary", type=Path)
    options = parser.parse_args()
    binary = options.binary.resolve(strict=True)
    root = Path(__file__).resolve().parent
    files = [root / "Cargo.toml", root / "Cargo.lock", Path(__file__).resolve(),
             *sorted(root.glob("src/*.rs"))]
    runs = list(cases())
    random.Random(19).shuffle(runs)
    expected = oracle({run[0] for run in runs})
    report = {
        "track": "A",
        "scope": "exploratory warm kernel samples, no process startup",
        "utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "os": platform.platform(),
        "arch": platform.machine(),
        "rustc_on_path": subprocess.check_output(["rustc", "-vV"], text=True).strip(),
        "binary_sha256": digest(binary),
        "source_sha256": {str(f.relative_to(root)): digest(f) for f in files},
        "pair_oracle": expected,
        "runs": [checked(binary, expected, *run) for run in runs],
    }
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
