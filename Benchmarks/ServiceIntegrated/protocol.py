"""Frozen seven-case and opt-in closed-provider schedules, no service calls at import."""
from collections import Counter
import importlib.util
from itertools import permutations
from pathlib import Path
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path[:0] = [str(HERE.parent / name) for name in ("ServiceVariants", "ServiceClosed")]
import series as quote
import closed
from compare import ARMS, BLOCKS, CELLS, PAIRS, contrast, observe, original, stats
from controls import HOLD, IDS, INPUT, run
from run import require


def driver(name):
    # Each archived driver has its own campaign.py. Keep their module globals independent.
    spec = importlib.util.spec_from_file_location(name, HERE.parent / name / "campaign.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


directory = driver("ServiceDirectory")
balance = driver("ServiceBalance")
companion = driver("ServiceClosed")
CALLERS = dict(quote=quote, directory=directory, balance=balance)
BUILDS = ("signed", "seq", "final")
PAIRED = (("final", "signed"), ("final", "seq"), ("seq", "signed"))


def schedule():
    arms = list(permutations(ARMS))
    for block, mode, rt, version, arm in original():
        if (version, arm) != ("baseline", "give"):
            continue
        pair = (block - 1) // 2
        step = 1 if block % 2 else -1
        builds = ["signed", "final"]
        builds.insert(pair % 3, "seq")
        for build in builds[::step]:
            for name in arms[pair][::step]:
                yield block, mode, rt, build, name


ORDERS = {"ordinary": tuple(schedule()), "closed": closed.ORDER}


def check_schedule(order):
    require(len(order) == len(set(order)) == 1512, "ordinary rows")
    for i in range(0, len(order), 252):
        require([k[1:] for k in order[i:i+126]] == [k[1:] for k in order[i+126:i+252][::-1]], "reverse")
    for mode, rt in CELLS:
        orders = [[(v, a) for b, m, t, v, a in order if (m, t, b) == (mode, rt, i)]
                  for i in range(1, BLOCKS + 1)]
        groups = Counter(tuple(v for v, a in row if a == "give") for row in orders)
        require(groups == {p: 2 for p in permutations(BUILDS)}, "build orders")
        for version in BUILDS:
            arms = Counter(tuple(a for v, a in row if v == version) for row in orders)
            require(arms == {p: 2 for p in permutations(ARMS)}, "arm orders")
    require(order == tuple(schedule()), "original projection")
    closed.verify_order()


def execute(group, roots, key):
    if group == "closed":
        _, mode, rt, arm = key
        return companion.launch(roots["closed"], rt, arm, "measure", mode)
    _, mode, rt, version, arm = key
    name = mode.split("-")[0]
    work = roots[version] / "variants" if name == "quote" else roots[version]
    return CALLERS[name].launch(work, rt, "measure", arm, work / INPUT, mode)


def validate_row(group, row, key):
    return (closed.observe if group == "closed" else observe)(row, key)


def paired(after, before, first):
    result = contrast(after, before)
    values = result["ratio"]["raw"]
    require(len(first) == BLOCKS and sum(first) == 6, "unbalanced comparison")
    result["numeratorFirst"] = first
    result["byOrder"] = [median(x for x, flag in zip(values, first, strict=True) if flag == pick)
                         for pick in (True, False)]
    return result


def summarize(group, rows):
    order = ORDERS[group]
    observations = {key: validate_row(group, row, key) for row, key in zip(rows, order, strict=True)}
    pos = {key: i for i, key in enumerate(order)}
    result = []
    for mode, rt in (closed.CELLS if group == "closed" else CELLS):
        if group == "closed":
            arms = {a: (a,) for a in closed.ARMS}
            pairs = [tuple(pair.split("/")) for pair in closed.PAIRS]
        else:
            arms = {f"{v}-{a}": (v, a) for v in BUILDS for a in ARMS}
            pairs = [(f"{x}-{a}", f"{y}-{a}") for x, y in PAIRED for a in ARMS]
            pairs += [(f"{v}-{a}", f"{v}-{b}") for v in BUILDS for a, b in PAIRS]
        keys = {k: [(i, mode, rt, *tail) for i in range(1, BLOCKS + 1)] for k, tail in arms.items()}
        data = {k: [observations[key] for key in seq] for k, seq in keys.items()}
        measures = {k: {m: stats([v[m] for v in values]) for m in values[0] if not m.endswith("_limited")}
                    for k, values in data.items()}
        comparisons = {}
        for a, b in pairs:
            first = [pos[x] < pos[y] for x, y in zip(keys[a], keys[b], strict=True)]
            comparisons[a + "/" + b] = paired(data[a], data[b], first)
        result.append(dict(mode=mode, runtime=rt, arms=measures, pairs=comparisons))
    return result
