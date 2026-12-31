"""Keep both short captures in a single lock interval after both builds pass."""
import argparse
import fcntl
import gzip
from pathlib import Path

import service
import run


def main(archives):
    inputs = {c: service.oracle(c) for c in service.cases()}
    ready = []
    for archive in archives:
        source = run.origin(archive)
        key = source["revision"][:7]
        parent = run.OUT / key
        work = run.OUT / "service" / key
        fixed = run.load(work / "pins.json")
        run.require(fixed == service.pins(parent, work, inputs, source, archive), "changed pins")
        run.validate(run.read_rows(work, "check"), "check", inputs)
        run.require(not any((work / (p + ".jsonl")).exists() for p in "AB"), "already measured")
        ready.append((archive, source, parent, work, fixed))
    run.require(ready[0][1] != ready[1][1], "same revision")
    for k in ("host", "controls", "fixtures", "harness"):
        run.require(ready[0][-1][k] == ready[1][-1][k], "mismatched " + k)
    print("waiting for lock", flush=True)
    run.LOCK.parent.mkdir(parents=True, exist_ok=True)
    with run.LOCK.open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        for _, _, _, work, _ in ready:
            for phase in "AB":
                run.collect(work, phase, inputs)
    print("RELEASED", flush=True)
    for archive, source, parent, work, fixed in ready:
        run.require(fixed == service.pins(parent, work, inputs, source, archive), "changed during capture")
        raw = dict(pins=fixed)
        for phase in ("check", "A", "B"):
            raw[phase] = run.read_rows(work, phase)
            run.validate(raw[phase], phase, inputs)
        with (work / "evidence.json.gz").open("xb") as out:
            out.write(gzip.compress(run.encode(raw), mtime=0))
        print("PASS", work.name, run.sha(run.encode(raw)), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("archives", nargs=2, type=Path)
    main(parser.parse_args().archives)
