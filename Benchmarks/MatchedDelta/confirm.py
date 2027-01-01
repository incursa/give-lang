"""Independent confirmation of the capacity JIT signal using the original binaries.

Use both cases, 16 pairs each, alternating order within and between cases.
No observations replace or supplement the score. Report all process medians.
"""
import argparse
import gzip
from pathlib import Path
from statistics import median

import capture as lab
from capture import c, p

WORK = "capacity"
SAMPLES = 16


def order():
    for i in range(SAMPLES):
        for case in c.CASES[::1 if i % 2 == 0 else -1]:
            yield case, p.ROLES[::1 if i % 2 == 0 else -1]


def summarize(study, rows):
    values = {case: [] for case in c.CASES}
    for (case, roles), pair in zip(order(), rows, strict=True):
        times = {}
        for role, row in zip(roles, pair, strict=True):
            c.need((row["family"],row["case"],row["pair"],row["label"]) == (WORK,case,"jit",role),
                   "incorrect confirmation order")
            times[role] = median(p.lines(row, study["pins"]["environment"]))
        values[case].append(times["new"]/times["old"])
    return {case:dict(median=median(ratios), over10=sum(v > 1.1 for v in ratios), ratios=ratios)
            for case,ratios in values.items()}


def main():
    import json
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("study", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--capture", action="store_true")
    args = parser.parse_args()
    study = json.loads(gzip.decompress(args.study.read_bytes()))
    pins = study["pins"]
    check = p.summarize(study)["evidence"]
    if args.capture:
        import fcntl
        base = lab.LAB/pins["candidate"]
        with c.LOCK.open() as lock:
            fcntl.flock(lock,fcntl.LOCK_EX)
            c.need(lab.identity(base,pins["candidate"]) == pins, "different build")
            pairs = [[lab.launch(base,pins,WORK,case,"jit",role) for role in roles] for case,roles in order()]
            c.need(lab.identity(base,pins["candidate"]) == pins, "changed build")
        with args.output.open("xb") as file:
            file.write(gzip.compress(p.original.encode(dict(study=check,pairs=pairs)), mtime=0))
    raw = json.loads(gzip.decompress(args.output.read_bytes()))
    c.need(raw["study"] == check, "different study")
    for case, line in summarize(study,raw["pairs"]).items():
        print(case, round(line["median"],4), line["over10"], "above 1.1x", [round(r,3) for r in line["ratios"]])


if __name__ == "__main__":
    main()
