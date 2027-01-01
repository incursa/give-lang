"""Slot 34 identities, schedule and pure validators. No launch on import."""
from collections import Counter
from datetime import datetime, timezone
from math import isfinite
from hashlib import sha256
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent
BENCH = HERE.parent
sys.path.insert(0, str(BENCH / "SmallQuotients"))
import slot31 as s
import review as previous
from slot31 import CASES, ROLES, digest, encode, need, save, sha
from campaign import FAMILIES

PLAN = "8abf018bb8bad4123812a6314c2d501114366b25f7457930b4103cd5c1a4de98"
ORDER = "6cef0e47ec50dc58c24355acd1ed50a0d72bf8ffb34b4e85fde3964328c2f668"
PINS = "f841b78f9ababe6e02de736a4faf0f07441593fe4a8f896e22bcc9f3e9d6fe7e"
CHANGED = ("alpha", "orient")
ALL = (*CASES, "boundary")
HOST = dict(cpu="Apple M4 Pro", cpus=14, os="macOS-27.2.1-arm64-arm-64bit-Mach-O", sdk="10.0.302")
GATES = ("linkedKernels", "labelParity", "abiAndFaultOrder", "intervalFallback", "quotientFallback")


def pin(value):
    need(isinstance(value, str) and re.fullmatch("[0-9a-f]{64}", value), "invalid SHA-256")
    return value


def decode(b):
    data = json.loads(b)
    need(encode(data) == b, "noncanonical JSON")
    return data


def read(path):
    need(path.is_file() and not path.is_symlink(), "missing or linked record")
    return decode(path.read_bytes())


def project(plan):
    # The private locator is never copied into the binary-free archive.
    def strip_paths(x):
        return {k: strip_paths(v) for k, v in x.items() if k != "path"} if isinstance(x, dict) else x

    archives = {k.split("source/Benchmarks/")[-1] if k.startswith("source/") else
                ("MatchedDelta/evidence.json.gz" if k.endswith("/evidence.json.gz") else Path(k).name): h
                for k, h in plan["archives"].items()}
    lowerings = {}
    for k, h in plan["lowerings"].items():
        p = Path(k)
        group = p.parent.name.split(".")[0].removeprefix("give")
        lowerings[group + "/" + p.name] = h
    return dict(plan=PLAN, order=ORDER, origin=plan["tree"], arms=strip_paths(plan["arms"]),
                archives=archives, lowerings=lowerings, references=plan["refs"],
                alpha64Only=plan["intermediateOnly"])


def schedule():
    checks = [(f, c, r) for f in FAMILIES for c in ALL for r in ROLES]
    blocks = []
    for i in range(4):
        order = ROLES if i < 2 else (ROLES[1], ROLES[0], ROLES[3], ROLES[2])
        names = dict(zip(("old", "new", "native", "cs-aot"), order))
        rows = [(f, c, names[r]) for f, c, a, r in s.paired.order(2*(i % 2)) if a == "aot"]
        groups = [[row for row in rows if row[0] == f] for f in dict.fromkeys(t[0] for t in rows)]
        block = [row for start in (0, 4) for g in groups for row in g[start:start+4]]
        blocks.extend([block, block[::-1]])
    need(digest(blocks) == ORDER and len(checks) == 60, "order drift")
    return checks, blocks


def argv(f, c, r, cold):
    # Use the exact same file for the two labels of each A/A pair.
    return s.argv(f, c, "baseline" if f not in CHANGED and r == "candidate" else r, cold)


def commands():
    cold, blocks = schedule()
    return dict(cold=[argv(*x, True) for x in cold],
                timed=[[argv(*x, False) for x in b] for b in blocks])


def validate(row, item, cold):
    f, c, r = item
    keys = {"family", "case", "role", "argv", "code", "stdout", "stderr"}
    if not cold:
        keys.add("process_ns")
        need(type(row["process_ns"]) is int and row["process_ns"] > 0, "process clock")
    need(set(row) == keys and type(row["code"]) is int and row["stderr"] == ""
         and row["argv"] == argv(*item, cold), "row shape, command or stderr")
    # Only normalized paths enter the old Bridge validator. Keep the original row.
    return s.validate(dict(row, argv=s.argv(*item, cold)), f, c, r, cold)


def check_snapshot(snap, previous):
    stamp = datetime.fromisoformat(snap["utc"])
    need(set(snap) == {"utc", "load"} and stamp.tzinfo == timezone.utc
         and (previous is None or stamp >= previous) and len(snap["load"]) == 3
         and all(type(x) in (float, int) and isfinite(x) and x >= 0 for x in snap["load"]),
         "host conditions")
    return stamp


def check_work(pins):
    worksets = {}
    for f in FAMILIES:
        fixtures = pins["arms"][f]["fixtures"]
        batches = {}
        for c in ALL:
            rows = s.probes(f) if c == "boundary" else s.labels(f, c)
            counts = dict(Counter(str(r[-2]) for r in rows))
            need(len(rows) == 2048 and all(not status or value == 0 for *_, status, value in rows),
                 "failed payload")
            need(fixtures[c] == dict(sha=sha256(s.csv(rows)).hexdigest(), statuses=counts,
                                      fail=2048-counts["0"],
                                      answers=sha256(s.csv([x[-2:] for x in rows])).hexdigest()), f + c)
            if c != "boundary":
                batches[c] = [sum(x[-2] for x in rows)*1024, (2048-counts["0"])*1024,
                              sum(x[-1] for x in rows)*1024 % 2**64]
        for i, (a, b) in enumerate(zip(s.labels(f, "valid"), s.labels(f, "mixed"), strict=True)):
            need(a[-2] == 0 and (b[-2] != 0 if i % 16 == 15 else a == b), "failure position")
        failures = {"1": 37, "2": 19, "4": 72} if f == "capacity" else {"4": 128}
        need(fixtures["mixed"]["statuses"] == {"0": 1920, **failures}, "failure classes")
        worksets[f] = batches
    return worksets


def tools():
    paths = [HERE / name for name in ("portfolio.py", "slot34.py", "review34.py", "Protocol.md")]
    paths += [Path(m.__file__) for m in (s, previous)]
    return s.tools() | {p.relative_to(BENCH).as_posix(): sha(p) for p in paths}


def inputs(pins):
    need(digest(pins) == sha(HERE/"pins.json") == PINS, "different portfolio")
    return dict(schema="give.portfolio.inputs.v1", pins=pins, tools=tools(), host=HOST,
                env=s.prior.ENV, work=check_work(pins), commands=commands())


def authorize(frozen, receipt, receipt_hash):
    need(digest(receipt) == pin(receipt_hash), "semantic receipt digest")
    expected = dict(schema="give.portfolio.clearance.v1", inputs=digest(frozen), pins=PINS,
                    plan=PLAN, gates={g: True for g in GATES}, evidence=pin(receipt["evidence"]))
    need(encode(receipt) == encode(expected), "missing independent semantic gate")


def validate_manifest(m, manifest_hash, receipt_hash):
    need(digest(m) == pin(manifest_hash) and set(m) == {"inputs", "receipt", "checks"}, "manifest")
    frozen = m["inputs"]
    need(encode(frozen) == encode(inputs(frozen["pins"])), "inputs or driver changed")
    authorize(frozen, m["receipt"], receipt_hash)
    for row, item in zip(m["checks"], schedule()[0], strict=True):
        validate(row, item, True)
