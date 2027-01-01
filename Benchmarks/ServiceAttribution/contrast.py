"""Analyze within-block contrasts for the independent three-arm Quote study."""
from itertools import permutations, product
from pathlib import Path
from random import Random
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ServiceLatency"))
from study import BLOCKS, observe
from controls import run
from run import require

ARMS = ("direct", "matched", "give")
ORDERS = list(permutations(ARMS)) * 2
MODES = ("quote-skip", "quote-ready")
CELLS = tuple(product(MODES, run.RUNTIMES))
PAIRS = (("matched", "direct"), ("give", "matched"), ("give", "direct"))


def schedule():
    rng = Random(3103)
    for block, arms in enumerate(ORDERS, 1):
        if block % 2:
            order = rng.sample(CELLS, len(CELLS))
        else:
            order.reverse()
        for mode, rt in order:
            for arm in arms:
                yield block, mode, rt, "seq", arm


def stats(values, null=None):
    require(len(values) == BLOCKS, "incomplete contrasts")
    s = sorted(values)
    item = dict(raw=values, median=median(s), low=s[2], high=s[9], minimum=s[0], maximum=s[-1],
                orderMedians=[median([a, b]) for a, b in zip(values[:6], values[6:], strict=True)])
    if null is not None:
        item["unresolved"] = s[2] <= null <= s[9]
    return item


def cells(rows):
    data = {k: observe(row, k) for k, row in zip(schedule(), rows, strict=True)}
    for mode, rt in CELLS:
        records = {arm: [data[b, mode, rt, "seq", arm] for b in range(1, BLOCKS + 1)] for arm in ARMS}
        arms = {arm: {name: stats([r[name] for r in values]) for name in values[0] if not name.endswith("_limited")}
                for arm, values in records.items()}
        contrasts = {}
        for a, b in PAIRS:
            one, two = records[a], records[b]
            metrics = {"ns", "managed_bytes"}
            if not any(r["cpu_limited"] for r in one + two):
                metrics.add("cpu_ns")
            result = {metric: stats([x[metric] - y[metric] for x, y in zip(one, two, strict=True)], 0)
                      for metric in sorted(metrics)}
            result["ratio"] = stats([x["ns"] / y["ns"] for x, y in zip(one, two, strict=True)], 1)
            contrasts[f"{a}-{b}"] = result
        yield (mode, rt), dict(mode=mode, runtime=rt, arms=arms, contrasts=contrasts)


def summarize(rows):
    table = dict(cells(rows))
    marginal = {}
    for rt in run.RUNTIMES:
        def durations(mode):
            cell = table[mode, rt]
            return {name: item["ns"]["raw"] for group in ("arms", "contrasts") for name, item in cell[group].items()}
        skip, ready = map(durations, MODES)
        marginal[rt] = {arm: stats([(a - b) / 2 for a, b in zip(ready[arm], skip[arm], strict=True)], 0)
                        for arm in skip}
    return dict(cells=list(table.values()), marginal=marginal)
