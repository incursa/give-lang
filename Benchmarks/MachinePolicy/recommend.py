"""Offline CIL encoder policy replay from one StreamParity/rolling.py report."""
import argparse
from collections import Counter
from hashlib import sha256
import json
import math
from pathlib import Path
import re
from statistics import median
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "DedupReference"))
try:
    from run import PIN, PTHREADS
    from prepare import OFFICIAL
finally:
    sys.path.pop(0)

ENCODE = "489094fcbe462bca510772585fb0254a1fc01b678c1e40934457020ca69aa758"
SCHEDULES = ("adaptive", "owned", "rolling", "window")
# Digests of DedupReference/prepare.py inputs. No data files required for replay.
INPUTS = {
    **{case: item[2] for case, item in OFFICIAL.items()},
    "unique": "6132f7c30cb26c5384674b723bcf2d4cd9b8cf14292031842787d02b790d4e76",
    "mixed": "7185bbef2dcccb5d0d4d921070be4908dd412c199f213544d614b48f6beed04e",
    "aligned": "f652e242fbb3898c2bc409e36444c402afabdb410e1d4bcbac4e644c4ea6ddc7",
    "zeros": "de2f256064a0af797747c2b97505dc0b9f3df0de4f489eac731c23ae9ca9cc31",
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def integer(n, low=0, high=2**63 - 1):
    require(type(n) is int and low <= n <= high, "Invalid count or duration")
    return n


def digest(value):
    require(re.fullmatch("[0-9a-f]{64}", value), "Expected a SHA-256 digest")
    return value


def unique(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "Duplicate JSON property")
    return result


def measure(row, run, zlib):
    r = row["result"]
    workers = row["workers"]
    chunks, literals = run["chunks"], run["literals"]
    expected = dict(track="B", mode="cil", cuts="pthreads", scheduler="cil-stream",
                    schedule=row["schedule"], workers=workers, window=64, zlib=zlib,
                    input_sha256=run["inputSha256"], output_sha256=run["archiveSha256"],
                    decisions_sha256=run["decisionSha256"], verified=True, chunks=chunks,
                    unique=literals, compressions=literals, duplicates=chunks - literals)
    require(all(type(r[k]) is type(v) and r[k] == v for k, v in expected.items()),
            "Inconsistent identity, verification or work")
    m = r["metrics"]
    require(integer(m["skipped_deflate"]) == chunks - literals, "Incorrect skip count")
    if row["schedule"] != "window":
        require(integer(m["inline_kernels"]) + integer(m["dispatched_kernels"]) == chunks + literals,
                "Incorrect kernel count")
    elapsed = integer(row["encode_ns"], 1, row["process_ns"])
    require(round(integer(m["encode_ticks"], 1) * 1e9 / integer(m["frequency"], 1)) == elapsed,
            "Inconsistent encoder clock")
    cpu = m["cpu_ms"]
    require(type(cpu) in (int, float) and math.isfinite(cpu) and 0 < cpu <= 1e12,
            "Missing or invalid encoder CPU time")
    peak = integer(r["peak_workers"], 1, workers)
    return elapsed, integer(round(cpu * 1e6), 1), peak


def matrix(run, zlib, holdout):
    require(PTHREADS.get(run["case"]) == run["decisionSha256"], "Unknown decision oracle")
    require(INPUTS[run["case"]] == run["inputSha256"], "Input differs from the pinned workload")
    digest(run["archiveSha256"])
    integer(run["literals"], 1, integer(run["chunks"], 1))
    blocks, limits = {}, set()
    # In v1 the context belongs to the entire report. Refuse row-level overrides.
    context = {"machine", "profile", "host", "cpus", "sha256", "sdk", "runtimes", "planSha256"}
    require(context.isdisjoint(run), "Unexpected workload context")
    for row in run["rows"]:
        require(context.isdisjoint(row) and context.isdisjoint(row.get("result", {})),
                "Unexpected trial context")
        b = integer(row["block"])
        schedule, width = row["schedule"], integer(row["workers"], 1, 256)
        key = (schedule, width)
        block = blocks.setdefault(b, {})
        require(key not in block, "Repeated schedule/width in block")
        integer(row["process_ns"], 1)
        if schedule == "pthreads":
            require(width == 8 and "result" not in row and "encode_ns" not in row,
                    "Unexpected native control")
            block[key] = None
        else:
            require(schedule in SCHEDULES, "Unknown managed schedule")
            block[key] = measure(row, run, zlib)
            r = row["result"]
            limits.add(tuple(integer(r[k], 1) for k in ("input_bytes", "output_bytes", "byte_limit")))
    require(len(limits) == 1, "Mixed sizes or memory budgets")
    require(sorted(blocks) == list(range(len(blocks))) and len(blocks) >= holdout + 3,
            "Need contiguous blocks, at least three training blocks and reserved trials")
    widths = {n for s, n in blocks[0] if s in SCHEDULES}
    keys = sorted((s, n) for s in SCHEDULES for n in widths)
    expected = set(keys) | {("pthreads", 8)}
    require(keys and all(block.keys() == expected for block in blocks.values()), "Incomplete matrix")
    return {k: [blocks[b][k] for b in range(len(blocks))] for k in keys}, limits.pop()


def candidate(key):
    return dict(schedule=key[0], workers=key[1])


def stats(trials, price):
    scores = [elapsed + price * cpu for elapsed, cpu, _ in trials]
    center = median(scores)
    return dict(count=len(scores), scoreNs=center, madNs=median(abs(x - center) for x in scores),
                minScoreNs=min(scores), maxScoreNs=max(scores),
                elapsedNs=median(t[0] for t in trials), cpuNs=median(t[1] for t in trials),
                cpuPerWall=median(cpu / elapsed for elapsed, cpu, _ in trials),
                peakWorkers=max(t[2] for t in trials))


def choose(summary, keys):
    best = min(keys, key=lambda k: (summary[k]["scoreNs"], k[1], k[0]))
    cutoff = summary[best]["scoreNs"] + summary[best]["madNs"]
    pick = min((k for k in keys if summary[k]["scoreNs"] <= cutoff),
               key=lambda k: (k[1], summary[k]["scoreNs"], k[0]))
    return best, pick


def advise(train, price, limit):
    eligible = [k for k in train if k[1] <= limit]
    require(eligible, "No measured width within the requested limit")
    summary = {k: stats(rows, price) for k, rows in train.items()}
    best, pick = choose(summary, eligible)
    by_schedule = [candidate(choose(summary, [k for k in eligible if k[0] == s])[1])
                   for s in SCHEDULES]
    # Omit a whole matched block each time. This is sensitivity, not a probability.
    votes = Counter()
    for i in range(len(train[pick])):
        reduced = {k: stats(train[k][:i] + train[k][i + 1:], price) for k in eligible}
        votes[choose(reduced, eligible)[1]] += 1
    decision = dict(cpuPrice=price, recommended=candidate(pick), lowestScore=candidate(best),
                    bySchedule=by_schedule, leaveOneBlockOut=[
                        dict(**candidate(k), votes=v) for k, v in sorted(votes.items())],
                    stable=len(votes) == 1 and pick in votes)
    return decision, summary, pick, eligible


def evaluate(decision, held):
    advice, summary, pick, eligible = decision
    scored = {k: stats(rows, advice["cpuPrice"]) for k, rows in held.items()}
    best, _ = choose(scored, eligible)
    regret = scored[pick]["scoreNs"] - scored[best]["scoreNs"]
    return dict(**advice, bestHeldOut=candidate(best), regretNs=regret,
                regretPct=100 * regret / scored[best]["scoreNs"],
                candidates=[dict(**candidate(k), eligible=k in eligible, training=summary[k],
                                 holdout=scored[k]) for k in summary])


def replay(data, args):
    require(data["schema"] == "monad.stream-comparison.v1" and data["track"] == "B" and
            data["reference"] == PIN, "Expected a pinned Track B rolling.py report")
    require(data.get("planSha256", ENCODE) == ENCODE, "Report names a different plan")
    host = {k: data[k] for k in ("host", "machine", "cpus")}
    integer(host["cpus"], 1)
    profile = {k: data[k] for k in ("sdk", "runtimes", "zlib", "sha256", "reference", "timing", "seed")}
    require(isinstance(data["runtimes"], list) and data["runtimes"] and
            all(isinstance(s, str) and s.strip() for s in
                (host["host"], host["machine"], *data["runtimes"], data["sdk"], data["zlib"],
                 data["timing"], args.machine, args.profile)), "Missing host or runtime identity")
    require({"Dedup.dll", "DedupRules.dll", "pthreads", "rolling.py"} <= data["sha256"].keys(),
            "Missing binary or driver identity")
    for sha in data["sha256"].values():
        digest(sha)
    integer(data["seed"])
    runs = data["runs"]
    require(runs and len({r["case"] for r in runs}) == len(runs), "Missing or repeated workloads")
    results = []
    split = None
    for run in runs:
        samples, (source, archive, budget) = matrix(run, data["zlib"], args.holdout)
        count = len(next(iter(samples.values())))
        layout = (count, tuple(samples), budget)
        require(split in (None, layout), "Mixed block counts, widths or budgets")
        split = layout
        cut = count - args.holdout
        train = {k: rows[:cut] for k, rows in samples.items()}
        frozen = [advise(train, price, args.limit) for price in args.cpu_price]
        held = {k: rows[cut:] for k, rows in samples.items()}
        identity = {k: run[k] for k in ("case", "inputSha256", "archiveSha256", "decisionSha256",
                                        "chunks", "literals")}
        results.append(dict(**identity, inputBytes=source, archiveBytes=archive,
                            trainingCpuNs=sum(t[1] for rows in train.values() for t in rows),
                            holdoutCpuNs=sum(t[1] for rows in held.values() for t in rows),
                            recommendations=[evaluate(d, held) for d in frozen]))
    return dict(schema="monad.rolling-policy.v1", track="B", export="Encode", planSha256=ENCODE,
                machine=dict(id=args.machine, **host), profile=dict(id=args.profile, **profile),
                objective="encode_ns + cpuPrice * encoder_cpu_ns", workerLimit=args.limit,
                window=64, byteLimit=budget, trainingBlocks=list(range(cut)),
                holdoutBlocks=list(range(cut, count)), workloads=results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("policy", type=Path)
    parser.add_argument("plan", type=Path)
    parser.add_argument("report", type=Path)
    parser.add_argument("--machine", required=True)
    parser.add_argument("--profile", required=True)
    parser.add_argument("--limit", required=True, type=int)
    parser.add_argument("--holdout", type=int, default=2)
    parser.add_argument("--cpu-price", type=float, nargs="+", default=[0, 1])
    parser.add_argument("--report-sha256")
    args = parser.parse_args()
    try:
        require(1 <= args.limit <= 256 and args.holdout >= 2 and
                all(0 <= p <= 1000 for p in args.cpu_price) and
                len(set(args.cpu_price)) == len(args.cpu_price), "Invalid limit, holdout or prices")
        plan = subprocess.check_output(["dotnet", args.policy, "fingerprint", args.plan, "Encode"],
                                       text=True, timeout=15).strip()
        require(plan == ENCODE, "Expected the reviewed Dedup Encode plan")
        raw = args.report.read_bytes()
        report_hash = sha256(raw).hexdigest()
        require(args.report_sha256 in (None, report_hash), "Report digest mismatch")
        result = replay(json.loads(raw, object_pairs_hook=unique), args)
        print(json.dumps(dict(**result, reportSha256=report_hash), indent=2, allow_nan=False))
    except (OSError, ValueError, KeyError, TypeError, AttributeError, OverflowError,
            subprocess.SubprocessError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
