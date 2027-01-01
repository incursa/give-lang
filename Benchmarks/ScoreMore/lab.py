"""Shared fresh-process protocol. No build, validation or summary work enters the timer."""
import contextlib
import datetime
import fcntl
import hashlib
import json
import os
from pathlib import Path
import random
import re
import statistics
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TMP = ROOT / "tmp"
WORK = TMP / "more"
REVISION = "8e79f30821d87d2a5a21a5753bf69c027c257e27"
ARMS = ("ref", "jit", "aot")
REPEATS = 9
ENV = dict(LC_ALL="C", DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0", FCLONES_VERIFY_TRACE="0")
sys.path.insert(0, str(HERE.parent / "UTS"))
import reference as uts


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def save(path, obj):
    scratch = path.with_suffix(".part")
    scratch.write_text(json.dumps(obj, indent=2, allow_nan=False) + "\n")
    scratch.replace(path)


def order(seed):
    rng = random.Random(seed)
    for block in range(-1, REPEATS):
        arms = list(ARMS)
        rng.shuffle(arms)
        for arm in arms:
            yield block, arm


@contextlib.contextmanager
def timing():
    with Path(os.environ["SCORE_LOCK"]).open("a") as f:
        fcntl.flock(f, fcntl.LOCK_EX)
        yield


def launch(argv):
    env = os.environ | ENV
    start = time.perf_counter_ns()
    child = subprocess.run(argv, stdin=subprocess.DEVNULL, capture_output=True, timeout=120, env=env)
    elapsed = time.perf_counter_ns() - start
    require(child.returncode == 0, f"{argv}: {child.stderr[:500]}")
    return dict(ns=elapsed, stdout=child.stdout.decode(), stderr=child.stderr.decode())


def specs(family, case, project, reference, args, native, work, digest, note, seed):
    commands = dict(ref=list(map(str, native)))
    for arm in ("jit", "aot"):
        commands[arm] = [str(WORK / f"{project}-{arm}" / project), arm, *map(str, args)]
    return dict(family=family, case=case, project=project, reference=reference, commands=commands,
                seed=seed, input_sha256=digest, work=work, note=note)


def binary_pins(spec):
    return {arm: sha(Path(cmd[0])) for arm, cmd in spec["commands"].items()}


def measure(spec, validate):
    evidence = dict(spec=spec, files=binary_pins(spec), controls=ENV, launches=[])
    with timing():
        evidence.update(start=datetime.datetime.now(datetime.timezone.utc).isoformat(), load_start=os.getloadavg())
        for block, arm in order(spec["seed"]):
            result = launch(spec["commands"][arm])
            validate(arm, result)
            evidence["launches"].append(dict(block=block, arm=arm, **result))
        evidence.update(end=datetime.datetime.now(datetime.timezone.utc).isoformat(), load_end=os.getloadavg())
    row = replay(evidence, spec, validate)
    save(WORK / (spec["case"] + ".json"), evidence)
    return row


def replay(evidence, spec, validate):
    require(evidence["spec"] == spec and evidence["files"] == binary_pins(spec)
            and evidence["controls"] == ENV, "incorrect source, input, controls or binary")
    row = {k: spec[k] for k in ("family", "case", "reference", "note", "input_sha256", "work")}
    row.update(clock="Process", workers=1, ref=[], jit=[], aot=[])
    for (block, arm), result in zip(order(spec["seed"]), evidence["launches"], strict=True):
        require(result["arm"] == arm and type(result["block"]) is int and result["block"] == block,
                "incorrect arm or order")
        require(type(result["ns"]) is int and result["ns"] > 0, "invalid time")
        validate(arm, result)
        if block >= 0:
            row[arm].append(result["ns"] / 1e6)
    return row


def publish(rows):
    cpu = subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
    doc = dict(schema="give.more.v1", revision=REVISION, cpu=cpu, rows=rows, runtime="10.0.16",
               protocol="9 fresh processes per arm after one checked discard. Process wall in ms, launch through output capture and exit.")
    save(TMP / "more.json", doc)
    for row in rows:
        print(row["case"], *(round(statistics.median(row[k]), 3) for k in ARMS), flush=True)


def tree(name):
    flags, (nodes, leaves, depth) = uts.CASES[name]
    checksum = dict(T1="1b0607dd20722ac1", T3="30cc16e1abec82e3")[name]
    work = dict(nodes=nodes, leaves=leaves, depth=depth, managed_checksum=checksum, flags=flags)
    ref = Path((WORK / "uts-path").read_text())
    require(sha(TMP / "uts-benchmark-code.zip") == uts.SHA256, "UTS source mismatch")
    spec = specs("UTS", name, "UTS", "Native C", [name], [ref, *flags.split()], work,
                 hashlib.sha256(flags.encode()).hexdigest(),
                 "UTS 2.1 sequential DFS. Give emits branching rules. Host stack, SHA-1 and extra checksum differ from upstream recursion and BRG SHA-1.",
                 351 if name == "T1" else 353)

    def validate(arm, result):
        text = result["stdout"]
        require(not result["stderr"], "UTS diagnostics")
        if arm == "ref":
            matches = re.findall(r"Tree size = (\d+), tree depth = (\d+), num leaves = (\d+)", text)
            require("UTS - Unbalanced Tree Search 2.1" in text and
                    matches == [(str(nodes), str(depth), str(leaves))], "UTS reference")
        else:
            require(text.strip() == f"{nodes} {leaves} {depth} {checksum}", "UTS managed work")
    return spec, validate
