"""Independent oracle, order and paired estimates for the closed-rate experiment."""
from collections import Counter
from functools import lru_cache
from pathlib import Path
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ServiceVariants"))
from compare import BLOCKS, SELECTED, contrast, original, stats
from controls import N, IDS, header, run
from run import require

ARMS = ("seq", "open", "bound", "direct", "matched", "dynamic")
MODES = {"quote-skip": "denied", "quote-ready": "ready", "quote-held": "held"}
CELLS = tuple((MODES[mode], rt) for mode, rt in SELECTED)
PAIRS = ("bound/open", "open/seq", "bound/seq", "matched/dynamic", "bound/matched",
         "bound/direct", "open/dynamic")


def schedule():
    for block, mode, rt, build, arm in original():
        if mode not in MODES or build != "baseline" or arm != "give":
            continue
        order = (0, 1, 5, 2, 4, 3)
        for index in order if block % 2 else reversed(order):
            yield block, MODES[mode], rt, ARMS[(index + (block-1)//2) % len(ARMS)]


ORDER = tuple(schedule())


def verify_order():
    require(len(ORDER) == len(set(ORDER)) == 432, "schedule")
    for i in range(0, 432, 72):
        require([x[1:] for x in ORDER[i:i+36]] == [x[1:] for x in ORDER[i+36:i+72][::-1]], "reversal")
    for mode, rt in CELLS:
        cell = [[a for b, m, r, a in ORDER if (b, m, r) == (i, mode, rt)] for i in range(1, BLOCKS+1)]
        for col in zip(*cell, strict=True):
            require(Counter(col) == {a: 2 for a in ARMS}, "positions")
        neighbors = Counter(x for row in cell for x in zip(row, row[1:]))
        require(neighbors == {(a, b): 2 for a in ARMS for b in ARMS if a != b}, "neighbors")


@lru_cache(None)
def oracle(mode):
    require(mode in MODES.values(), "mode")
    events, digest, grants = [], 14695981039346656037, 0

    def event(tag, value):
        nonlocal digest
        events.append(f"{tag}{value}")
        digest = (((digest ^ ord(tag)) * 1099511628211 ^ (value & 0xffffffff)) * 1099511628211) % (1 << 64)

    for x in range(1, N + 1):
        event("A", x)
        if mode == "held":
            event("R", 1)
        event("a", int(mode != "denied"))
        receipt = -1
        if mode != "denied":
            grants += 1
            amount = 12000 // (x * 3 + 1) + x
            event("C", amount)
            receipt = amount + 7
            event("c", receipt)
        event("O", receipt)
    return f"{N}|0|{grants}|{N * (mode == 'held')}|{N}|{digest}", ",".join(events), grants


def controls(arm):
    lines = []
    for observed in (False, True):
        for at, cases in ((0, "ready denied zero dormant precancel cancelable"),
                          (2, "held held-stop held-fault fail throw null foreign"),
                          (7, "held held-stop held-fault fail throw null foreign")):
            lines.extend(f"PASS {arm}/{observed}/{case}/{at}" for case in cases.split())
    if arm in ("seq", "open", "dynamic"):
        lines.append(f"PASS {arm} rebind {N}")
    return lines


def observe(row, key):
    _, mode, rt, _ = key
    require(row["key"] == list(key) and row["code"] == 0 and row["error"] == "", key)
    lines = row["output"].splitlines()
    require(len(lines) == 22 and lines[0] == header(rt) and lines[1] == oracle(mode)[0]
            and lines[-1] == run.sha(IDS), ("work drift", key))
    freq, cpu_freq, first = map(int, lines[2].split("|"))
    require(freq > 0 and cpu_freq == 1000000 and first > 0, "clock")
    wall, cpu, allocated = [], [], []
    for batch in lines[3:19]:
        ticks, user, system, size = map(int, batch.split("|"))
        require(ticks > 0 and min(user, system, size) >= 0, "batch")
        wall.append(ticks)
        cpu.append(user + system)
        allocated.append(size)
    for line in lines[19:21]:
        values = [int(x) for x in line.split(",")]
        require(len(values) == N and min(values) >= 0, "quantized observations")
    n = N * 4
    return dict(first_ns=first * 1e9 / freq / N, ns=median(wall) * 1e9 / freq / n,
                cpu_limited=sum(cpu) < 100, cpu_ns=sum(cpu) * 1000 / len(cpu) / n,
                managed_bytes=sum(allocated) / len(allocated) / n)


def summarize(rows):
    seen = {key: observe(row, key) for key, row in zip(ORDER, rows, strict=True)}
    cells = []
    for mode, rt in CELLS:
        obs = {a: [seen[i, mode, rt, a] for i in range(1, BLOCKS+1)] for a in ARMS}
        arms = {a: {k: stats([x[k] for x in values]) for k in values[0] if k != "cpu_limited"}
                for a, values in obs.items()}
        pairs = {p: contrast(*(obs[a] for a in p.split("/"))) for p in PAIRS}
        cells.append(dict(mode=mode, runtime=rt, arms=arms, pairs=pairs))
    return cells
