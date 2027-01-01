"""Paired service latency protocol, deterministic schedule and independent raw replay."""
from functools import lru_cache
from itertools import product
from random import Random
from statistics import median

from controls import CASES, IDS, N, header, oracle, run
from run import require

BLOCKS = 12
BUILDS = ("baseline", "candidate")
CELLS = tuple(product(CASES, run.RUNTIMES))
expected = lru_cache(None)(oracle)


def schedule():
    rng = Random(3102)
    for block in range(1, BLOCKS + 1):
        if block % 2:
            order = rng.sample(CELLS, len(CELLS))
        else:
            order.reverse()
        for cell in order:
            for build in BUILDS[::1 if block % 2 else -1]:
                for arm in run.ARMS[::1 if block % 2 else -1]:
                    yield (block, *cell, build, arm)


def observe(row, key):
    _, mode, rt, _, _ = key
    require(row["key"] == list(key) and row["code"] == 0 and row["error"] == "", key)
    lines = row["output"].splitlines()
    require(len(lines) == 22 and lines[0] == header(rt) and lines[1] == expected(mode)[0]
            and lines[-1] == run.sha(IDS), ("work drift", key))
    freq, cpu_freq, first = map(int, lines[2].split("|"))
    require(freq > 0 and cpu_freq == 1000000 and first > 0, "clock")
    wall, cpu, allocated = [], [], []
    for batch in lines[3:19]:
        ticks, user, system, size = map(int, batch.split("|"))
        require(ticks > 0 and min(user, system, size) >= 0, "negative delta")
        wall.append(ticks / freq)
        cpu.append(user + system)
        allocated.append(size)
    latency, empty = [list(map(int, line.split(","))) for line in lines[19:21]]
    require(len(latency) == len(empty) == N and min(latency + empty) >= 0, "request timestamps")
    scale = 1e9 / freq
    requests = 4 * N
    return dict(first_ns=first * scale / N, ns=median(wall) * 1e9 / requests,
                throughput=requests * len(wall) / sum(wall), cpu_limited=sum(cpu) < 100,
                cpu_ns=sum(cpu) * 1e9 / cpu_freq / (requests * len(cpu)),
                cpu_s_per_s=sum(cpu) / cpu_freq / sum(wall),
                managed_bytes=sum(allocated) / (requests * len(allocated)),
                latency_ns=median(latency) * scale, empty_ns=median(empty) * scale,
                clock_limited=median(latency) < 10 * median(empty))


def interval(ratios):
    require(len(ratios) == BLOCKS, "incomplete cell")
    ordered = sorted(ratios)
    return dict(ratios=ratios, median=median(ratios), lower=ordered[2], upper=ordered[9],
                odd=median(ratios[::2]), even=median(ratios[1::2]))


def compare(left, right):
    limited = any(r["cpu_limited"] for r in left + right)
    result = dict(ns=interval([a["ns"] / b["ns"] for a, b in zip(left, right, strict=True)]))
    if not limited:
        result["cpu_ns"] = interval([a["cpu_ns"] / b["cpu_ns"] for a, b in zip(left, right, strict=True)])
    return result


def summarize(rows):
    seen = {key: observe(row, key) for key, row in zip(schedule(), rows, strict=True)}
    result = []
    for mode, rt in CELLS:
        cell = dict(mode=mode, runtime=rt, arms={}, ratios={})
        by_arm = {}
        for build, arm in product(BUILDS, run.ARMS):
            records = [seen[b, mode, rt, build, arm] for b in range(1, BLOCKS + 1)]
            by_arm[build, arm] = records
            metrics = {}
            for field in records[0]:
                values = [r[field] for r in records]
                metrics[field] = any(values) if field.endswith("_limited") else (
                    min(values), median(values), max(values))
            cell["arms"][build + "-" + arm] = metrics
        for build in BUILDS:
            cell["ratios"][build + "-give-over-cs"] = compare(by_arm[build, "give"], by_arm[build, "cs"])
        for arm in run.ARMS:
            cell["ratios"][arm + "-candidate-over-baseline"] = compare(
                by_arm["candidate", arm], by_arm["baseline", arm])
        result.append(cell)
    return result
