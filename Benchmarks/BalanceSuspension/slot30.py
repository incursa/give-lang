"""Freeze the cold deployment. Measurement requires a separate approved reservation."""
import argparse
from datetime import datetime, timezone
import fcntl
import json
import os
from pathlib import Path
import platform
import re

import cold30
import admission30 as a
from deploy import HERE, encode, digest, require, sha, guard, write, plan
import series as legacy

ORDER = plan.project()
SCHEMA = "give.balance.suspension.v1"
TOOLS = ("plan.py", "Protocol.md", "deploy.py", "admission30.py", "cold30.py", "cold30.json.gz",
         "slot30.py", "Admission.md")


def inputs():
    cold = cold30.replay()
    return dict(schema=SCHEMA, order=ORDER, files=cold["files"], host=cold["host"],
                controls=cold["controls"], feed=cold["feed"], patch=plan.PATCH, sources=plan.SOURCE,
                baseTar=a.ARCHIVE36, cold=cold30.PAYLOAD,
                harness={k: digest(HERE / k) for k in TOOLS})


def freeze(out):
    guard()
    a.verify(out.parent)
    record = inputs()
    require(a.host() == record["host"] and digest(out / "cold30.json.gz") == cold30.RAW, "host/receipt drift")
    require(record["files"] == a.files(out), "changed deployment")
    record["python"] = platform.python_version()
    write(out / "manifest.json", encode(record))
    print("deployment", sha(encode(record)))


def validate(data, pin):
    # Historical validation uses only archived inputs and the original harness.
    require(sha(encode(data)) == pin, "deployment pin")
    expected = inputs()
    require(all(encode(data[k]) == encode(v) for k, v in expected.items()), "frozen harness drift")


def verify(out, pin):
    require(digest(out / "manifest.json") == pin, "manifest")
    record = json.loads((out / "manifest.json").read_bytes())
    validate(record, pin)
    require(record["files"] == a.files(out) and record["python"] == platform.python_version(), "deployment")
    return record


def reservation(out, pin):
    require(os.environ.get("GIVE_BALANCE_APPROVED") == pin and re.fullmatch("[0-9a-f]{64}", pin),
            "separate authorization")
    hold, lock = [Path(os.environ["GIVE_LAB_" + k]) for k in ("HOLD", "LOCK")]
    for p in hold, lock:
        require(p.is_absolute() and p.is_file() and not p.is_symlink()
                and not p.resolve().is_relative_to(out.parent), "external reservation")
    require(not hold.samefile(lock) and digest(hold) == os.environ["GIVE_LAB_RESERVATION"], "reservation")
    return lock


def store(path, data):
    with path.open("xb") as handle:
        handle.write(encode(data))


def collect(out, pin):
    lock = reservation(out, pin)
    dest = out / "capture"
    with lock.open("rb") as file:
        fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
        def active():
            require(reservation(out, pin) == lock and os.path.samestat(lock.stat(), os.fstat(file.fileno())),
                    "reservation changed")
        active()
        data = verify(out, pin)
        active()
        dest.mkdir()
        store(dest / "reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"]))
        for i, key in enumerate(ORDER):
            b, mode, rt, build, arm = key
            active()
            if i % 24 == 0:
                store(dest / f"before-{b}.json", legacy.snapshot())
            active()
            row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
            try:
                p = a.old.launch(out, build, rt, "measure", arm, mode, out / "ids.bin")
                row.update(output=p.stdout, code=p.returncode, error=p.stderr)
            except BaseException as exc:
                row.update(output=str(getattr(exc, "stdout", "")), error=repr(exc),
                           stderr=str(getattr(exc, "stderr", "")), code=None)
                raise
            finally:
                store(dest / f"row-{i:04}.json", row)
            legacy.observe(row, key)
            if i % 24 == 23:
                active()
                store(dest / f"after-{b}.json", legacy.snapshot())
                print("block", b, flush=True)
        active()
        require(data == verify(out, pin), "terminal drift")
        active()
        store(dest / "complete.json", dict(manifest=pin, rows=len(ORDER), blocks=12))
    print("released", dest)


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("action", choices=("freeze", "verify", "collect"))
    cli.add_argument("lab", type=Path)
    cli.add_argument("pin", nargs="?")
    args = cli.parse_args()
    out = args.lab.resolve()
    if args.action == "collect":
        collect(out, args.pin)
        return
    guard()
    if args.action == "freeze":
        freeze(out)
    else:
        verify(out, args.pin)
        print("verified", args.pin)


if __name__ == "__main__":
    main()
