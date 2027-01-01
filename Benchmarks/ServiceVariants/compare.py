"""Block, validate and summarize three-arm, two-build service comparisons."""
from itertools import permutations
from pathlib import Path
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent / x) for x in ("ServiceLatency", "ServiceAttribution")]
from controls import run
from run import require
from study import BLOCKS, BUILDS, CELLS, observe, schedule as original
from contrast import ARMS, PAIRS

SELECTED = tuple(k for k in CELLS if k[0].startswith("quote-"))


def schedule():
    arm_orders = list(permutations(ARMS))
    # Project the original cell order once per cell, then balance all three arms.
    for block, mode, rt, build, arm in original():
        if (mode, rt) not in SELECTED or build != "baseline" or arm != "give":
            continue
        step = 1 if block % 2 else -1
        for revision in BUILDS[::step]:
            for name in arm_orders[(block - 1) // 2][::step]:
                yield block, mode, rt, revision, name


def stats(points, null=None):
    require(len(points) == BLOCKS, "incomplete pairs")
    s = sorted(points)
    d = dict(raw=points, minimum=s[0], maximum=s[-1], median=median(s), low=s[2], high=s[9],
             odd=median(points[::2]), even=median(points[1::2]))
    if null is not None:
        d.update(unresolved=s[2] <= null <= s[9], orderSplit=(d["odd"] - null) * (d["even"] - null) < 0)
    if null == 1:
        d.update(flag=(d["median"] >= 1.05 or d["median"] <= .95) and not d["unresolved"],
                 possibleSlowdown=d["high"] >= 1.05)
    return d


def contrast(after, before):
    pairs = list(zip(after, before, strict=True))
    result = dict(ns=stats([a["ns"] - b["ns"] for a, b in pairs], 0),
                  ratio=stats([a["ns"] / b["ns"] for a, b in pairs], 1),
                  bytes=stats([a["managed_bytes"] - b["managed_bytes"] for a, b in pairs], 0))
    if not any(p["cpu_limited"] for p in after + before):
        result["cpuRatio"] = stats([a["cpu_ns"] / b["cpu_ns"] for a, b in pairs], 1)
    return result


def summarize(rows):
    observations = {key: observe(row, key) for key, row in zip(schedule(), rows, strict=True)}
    results = []
    for mode, rt in SELECTED:
        obs = {(r, a): [observations[i, mode, rt, r, a] for i in range(1, BLOCKS + 1)]
               for r in BUILDS for a in ARMS}
        arms = {}
        for (r, a), records in obs.items():
            arms[r + "-" + a] = {k: stats([x[k] for x in records]) for k in records[0] if not k.endswith("_limited")}
        builds = {arm: contrast(obs["candidate", arm], obs["baseline", arm]) for arm in ARMS}
        residuals = {}
        for a, b in PAIRS:
            c = {r: contrast(obs[r, a], obs[r, b]) for r in BUILDS}
            for metric in ("ns", "bytes"):
                c["change_" + metric] = stats([x - y for x, y in zip(c["candidate"][metric]["raw"],
                                                   c["baseline"][metric]["raw"], strict=True)], 0)
            residuals[a + "-" + b] = c
        results.append(dict(mode=mode, runtime=rt, arms=arms, builds=builds, residuals=residuals))
    return results
