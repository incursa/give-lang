"""Measure stream demand independently of the Jq timing runs."""
import argparse
from datetime import datetime, timezone
from itertools import islice
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from Domain.measure import ROOT, RUNTIME, digest, publish, tool
from resources import observe, require

SIZES = (16384, 262144, 4194304)
WORKERS = (1, 4)


def data(folder, rows, jq):
    source = folder / f"{rows}.jsonl"
    stream = jq.generate(rows, 90)
    total, prefix = 0, b""
    with source.open("xb") as out:
        while block := b"".join(f"{n}\n".encode() for n in islice(stream, 16384)):
            total += jq.oracle(block, "full")["sum"]
            if not prefix:
                early = jq.oracle(block, "take10")
                prefix = b"".join(block.splitlines(True)[:early["rows_needed"]])
            out.write(block)
    size = source.stat().st_size
    facts = dict(rows=rows, size=size, input=digest(source),
                 full=dict(decoded=rows, consumed=size, sum=total),
                 take10=dict(decoded=early["rows_needed"], consumed=len(prefix), sum=early["sum"]))
    return source, facts, prefix


def launch(command, folder, source, mode, workers):
    with observe() as usage:
        response = subprocess.check_output([*command, folder / (mode + ".json"), source, str(workers)],
                                           env=os.environ | dict(DOTNET_PROCESSOR_COUNT=str(workers),
                                                                 DOTNET_TieredCompilation="0"), timeout=180)
    return json.loads(response) | usage[0]


def validate(row, mode, workers, facts):
    require(all(row[k] == v for k, v in facts[mode].items()) and row["error"] is None, (facts, row))
    bound = 16384 if mode == "take10" else workers << 20
    require(0 < row["maxOutstanding"] <= bound and row["consumed"] <= row["bytes"] <= facts["size"],
            ("Read-ahead exceeded", row))
    if mode == "take10":
        require(row["bytes"] - row["consumed"] < bound and row["reads"] == 1, row)
    else:
        require(row["bytes"] == row["consumed"], row)


def measure(folder, smoke):
    # Only acquisition needs the jq driver's Unix process accounting.
    sys.path.insert(0, str(ROOT / "Benchmarks"))
    from Jq import run as jq

    result = dict(started=datetime.now(timezone.utc).isoformat(), smoke=smoke)
    if smoke:
        tool("dotnet", "build", HERE, "-m:2", "-c", "Release", "-v:q")
        command = ["dotnet", HERE / "bin/Release/net10.0/Demand.dll"]
    else:
        publish(HERE, folder / "host")
        command = [folder / "host/Demand"]
    tool("dotnet", "build", ROOT / "Experiments/Library", "-m:2", "-c", "Release", "-v:q")
    jq.prepare(folder, ROOT / "Experiments/Library/bin/Release/net10.0", False)
    result["plans"] = {mode: digest(folder / (mode + ".json")) for mode in jq.MODES}
    cases, tasks = {}, []
    for size in (SIZES[:1] if smoke else SIZES):
        path, facts, prefix = data(folder, size, jq)
        cases[size] = facts
        tasks.extend((path, size, mode, workers) for mode in jq.MODES for workers in WORKERS)
    result["cases"] = list(cases.values())
    # The malformed record begins in the read-ahead buffer, immediately
    # after the tenth survivor. Moving it to the front must raise an error.
    damaged = folder / "bad.jsonl"
    damaged.write_bytes(prefix + b"invalid\n")
    valid = launch(command, folder, damaged, "take10", 1)
    validate(valid, "take10", 1, facts | dict(size=damaged.stat().st_size))
    bad_tail = launch(command, folder, damaged, "full", 1)
    require(bad_tail["error"].startswith(f"At byte {len(prefix)}:") and bad_tail["sum"] is None, bad_tail)
    damaged.write_bytes(b"invalid\n" + prefix)
    bad_first = launch(command, folder, damaged, "take10", 4)
    require(bad_first["error"].startswith("At byte 0:") and bad_first["decoded"] == 1, bad_first)
    result["controls"] = dict(dormant=valid, demanded=bad_tail, first=bad_first)
    rng = random.Random(1409)
    result["samples"] = []
    for trial in range(0 if smoke else -1, 1 if smoke else 9):
        rng.shuffle(tasks)
        for path, size, mode, workers in tasks:
            row = launch(command, folder, path, mode, workers)
            validate(row, mode, workers, cases[size])
            require(smoke or row["runtime"] == RUNTIME, row["runtime"])
            if trial >= 0:
                result["samples"].append(row | dict(rows=size, mode=mode, workers=workers, trial=trial))
        print("PASS", trial, len(tasks), "bounded reads, completed work and sums", flush=True)
    result["finished"] = datetime.now(timezone.utc).isoformat()
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--smoke", action="store_true")
    args = parser.parse_args()
    require(args.smoke or args.out, "Specify --smoke or an output file")
    require(not args.out or not args.out.exists(), "Choose a new output file")
    os.chdir(ROOT)
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="demand-") as tmp:
        report = measure(Path(tmp), args.smoke)
    if args.out:
        args.out.write_text(json.dumps(report, separators=(",", ":"), allow_nan=False))
