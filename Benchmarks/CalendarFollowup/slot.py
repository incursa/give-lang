"""Pin a Calendar slot. Only an independently authorized collect invokes timed arms."""
import argparse
from datetime import datetime, timezone
import fcntl
import json
import os
from pathlib import Path
import time

import admission as a
from reconstruct import HERE, need, paired, schedule, sha

INPUTS = "f68e609e85c7072c5b3d708037b638c0ba5df02a958bb143082da556ab59c10a"


def tools():
    return {k: sha(HERE / k) for k in ("slot.py", "Admission.md", "Protocol.md",
                                       "admission.py", "reconstruct.py")}


def manifest(lab):
    checks = lab / "checks"
    need(sha(checks / "inputs.json") == INPUTS, "admission inputs")
    inputs = json.loads((checks / "inputs.json").read_bytes())
    rows = []
    layout = schedule()
    need(inputs["archive"]["scheduleSha256"] == paired.digest(layout), "order")
    for i, (case, role) in enumerate(layout["checks"]):
        row = json.loads((checks / f"{i:02}.json").read_bytes())
        a.validate(row, case, role, True)
        rows.append(row)
    argv = [[a.command(case, role, False) for case, role in block] for block in layout["blocks"]]
    return dict(schema="give.calendar.slot.v1", tools=tools(), inputs=inputs, checks=rows, commands=argv)


def confirm(lab, pin):
    need(sha(lab / "manifest.json") == pin, "unreviewed manifest")
    data = manifest(lab)
    need(paired.digest(data) == pin, "manifest drift")
    inputs = data["inputs"]
    for name, value in (inputs["archive"]["files"] | inputs["deployment"]).items():
        need(sha(lab / name) == value, "file drift " + name)
    for name, value in inputs["build"].items():
        need(sha(lab.parent / name) == value, "compiler source drift")
    need(inputs["env"] == a.ENV, "launch environment")
    return data


def reserve(lab, pin):
    need(os.environ.get("GIVE_CALENDAR_APPROVED") == pin and len(pin) == 64, "approval")
    hold, lock = [Path(os.environ["GIVE_LAB_" + k]) for k in ("HOLD", "LOCK")]
    for path in (hold, lock):
        need(path.is_absolute() and path.is_file() and not path.is_symlink()
             and not path.resolve().is_relative_to(lab.parent), "external reservation required")
    need(not hold.samefile(lock) and sha(hold) == os.environ["GIVE_LAB_RESERVATION"], "reservation")
    return lock


def conditions():
    return dict(utc=datetime.now(timezone.utc).isoformat(), load=os.getloadavg())


def collect(lab, pin):
    lock = reserve(lab, pin)
    dest = lab / "capture"
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        def active():
            need(reserve(lab, pin) == lock and os.path.samestat(lock.stat(), os.fstat(stream.fileno())),
                 "reservation changed")
        active()
        data = confirm(lab, pin)
        env = data["inputs"]["archive"]["host"]
        need(all(env[k] == v for k, v in a.host().items()), "machine changed")
        active()
        dest.mkdir()
        a.save(dest / "reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"]))
        for i, block in enumerate(schedule()["blocks"]):
            active()
            a.save(dest / f"{i}-before.json", conditions())
            for j, (case, role) in enumerate(block):
                active()
                start = time.monotonic_ns()
                row = a.execute(lab, case, role, False)
                row["process_ns"] = time.monotonic_ns() - start
                a.save(dest / f"{i}-{j}.json", row)
                need(row["argv"] == data["commands"][i][j], "command drift")
                a.validate(row, case, role, False)
            a.save(dest / f"{i}-after.json", conditions())
        active()
        confirm(lab, pin)
        active()
        a.save(dest / "complete.json", dict(blocks=8, rows=64, manifest=pin))
    print("released", dest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("freeze", "verify", "collect"))
    parser.add_argument("lab", type=Path)
    parser.add_argument("pin", nargs="?")
    args = parser.parse_args()
    lab = args.lab.resolve()
    if args.mode == "collect":
        collect(lab, args.pin)
        return
    a.guard()
    if args.mode == "freeze":
        data = manifest(lab)
        need(paired.digest(a.snapshot(lab)) == INPUTS, "admission drift")
        a.guard()
        a.save(lab / "manifest.json", data)
        print("frozen", paired.digest(data))
    else:
        confirm(lab, args.pin)
        print("verified", args.pin)


if __name__ == "__main__":
    main()
