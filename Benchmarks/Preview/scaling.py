"""Extend an already verified N12 ScoreCapture build to four and eight workers."""
from datetime import datetime, timezone
import argparse
import json
import os
from pathlib import Path
import random
import sys

from resources import load, observe, require

ENGINES = ("bots-omp", "jit", "aot")
WORKERS = (1, 4, 8)


def run(lab, out):
    require(not out.exists(), "Provide a fresh output path")
    os.chdir(lab)
    sys.path.insert(0, str(lab / "Benchmarks/ScoreCapture"))
    import queens as q
    require(q.files() == load(q.OUT / "queens.json")["files"], "Changed Queens deployment")
    score = load("tmp/scorecard.json")
    work = q.expected(12)
    require(all(r["work"] == work for r in score["rows"] if r["case"] == "N12"), "Work differs")
    result = dict(revision=score["revision"], host=score["host"], runtime=score["runtime"],
                  work=work, cutoff=q.DEPTH, started=datetime.now(timezone.utc).isoformat(), samples=[])
    rng = random.Random(1006)
    for trial in range(-1, 9):
        arms = [(mode, workers) for mode in ENGINES for workers in WORKERS]
        rng.shuffle(arms)
        for mode, workers in arms:
            with observe() as usage:
                row = (q.q.native(12, q.DEPTH, workers, False) if mode == "bots-omp"
                       else q.managed(12, mode, workers))
            q.validate(dict(size=12, block=trial, mode=mode, workers=workers, **row),
                       (12, trial, mode, workers))
            if trial >= 0:
                result["samples"].append(dict(trial=trial, engine=mode, workers=workers, regionMs=row["A_ms"],
                                              processMs=row["B_process_ns"] / 1e6,
                                              mapThreads=row.get("output", {}).get("mapThreads"), **usage[0]))
        print("PASS N12", trial, len(arms), "validated arms", flush=True)
    result["finished"] = datetime.now(timezone.utc).isoformat()
    out.write_text(json.dumps(result, separators=(",", ":"), allow_nan=False))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("lab", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    run(args.lab.resolve(), args.out.resolve())
