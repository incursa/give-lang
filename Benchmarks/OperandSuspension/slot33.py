"""Guarded Slot 33 collector. Only collect launches timed workloads."""
import argparse
from datetime import datetime, timezone
import fcntl
import json
import os
from pathlib import Path
import re

import stage33 as stage
from stage33 import LAB, SIDES, a, digest, encode, guard, old, p, read, require, sha


def formal(manifest, raw, approval):
    require(sha(raw) == approval, "receipt pin")
    data = json.loads(raw)
    require(data["manifest"] == sha(encode(manifest)) and data["order"] == p.ORDER, "scope")
    stamps = datetime.fromisoformat(data["utc"].replace("Z", "+00:00"))
    require(stamps.tzinfo == timezone.utc, "receipt UTC")
    for side in SIDES:
        row = data["pair"][side]
        link = manifest["deployment"]["files"]["links"][side]
        image = manifest["deployment"]["files"]["deployments"][side]["aot"]["JoinRun"]
        require(row["flows/Monad.Runtime.dll"] == link["runtime"] and row["native"] == image
                and row["caller"] == link["caller"] and row["flows/MatchedFlows.dll"] == link["service"]
                and row["flows.json"] == a.INSPECTION, "formal deployment")
    return stamps


def reservation(out, pin):
    require(os.environ.get("GIVE_OPERAND_APPROVED") == pin and re.fullmatch("[0-9a-f]{64}", pin), "grant")
    hold, lock = (Path(os.environ["GIVE_LAB_"+key]) for key in ("HOLD", "LOCK"))
    for path in hold, lock:
        require(path.is_absolute() and path.is_file() and not path.is_symlink()
                and not path.resolve().is_relative_to(out.parent), "external path")
    require(not hold.samefile(lock) and digest(hold) == os.environ["GIVE_LAB_RESERVATION"], "reservation")
    return lock


def confirm(out, pin, receipt, approval):
    manifest = read(out/"manifest.json")
    require(digest(out/"manifest.json") == pin and sha(encode(manifest)) == pin, "manifest")
    dep = manifest["deployment"]
    require(dep["managed"] == stage.MANAGED and dep["order"] == p.ORDER and dep["tools"] == stage.tool_pins(),
            "harness")
    require(digest(out/"cold33.json.gz") == manifest["archive"], "cold archive")
    require(stage.artifacts(out) == dep["files"], "deployed bytes")
    formal(manifest, receipt.read_bytes(), approval)


def store(path, data):
    with path.open("xb") as stream:
        stream.write(encode(data))


def collect(out, pin, receipt, approval):
    lock = reservation(out, pin)
    dest = out/"capture"
    with lock.open("rb") as file:
        fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)

        def active():
            require(reservation(out, pin) == lock and os.path.samestat(lock.stat(), os.fstat(file.fileno())),
                    "reservation changed")

        active()
        confirm(out, pin, receipt, approval)
        active()
        dest.mkdir()
        store(dest/"reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"],
                                           receipt=approval))
        for i, key in enumerate(stage.managed()["schedule"]):
            b, mode, engine, side, arm = key
            active()
            if i % 24 == 0:
                store(dest/f"before-{b}.json", old.legacy.snapshot())
            active()
            row = dict(key=key, utc=datetime.now(timezone.utc).isoformat())
            try:
                proc = a.old.launch(out, side, engine, "measure", arm, mode, out/"ids.bin")
                row.update(output=proc.stdout, code=proc.returncode, error=proc.stderr)
            except BaseException as exc:
                row.update(output=str(getattr(exc, "stdout", "")), error=repr(exc),
                           stderr=str(getattr(exc, "stderr", "")), code=None)
                raise
            finally:
                store(dest/f"row-{i:04}.json", row)
            old.legacy.observe(row, key)
            require(row["output"].splitlines()[2].startswith("1000000000|"), "elapsed clock")
            if i % 24 == 23:
                active()
                store(dest/f"after-{b}.json", old.legacy.snapshot())
                print("block", b, flush=True)
        active()
        confirm(out, pin, receipt, approval)
        active()
        store(dest/"complete.json", dict(manifest=pin, rows=288, blocks=12))
    print("released", dest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("check", "collect"))
    parser.add_argument("pin")
    parser.add_argument("receipt", type=Path)
    parser.add_argument("approval")
    args = parser.parse_args()
    if args.mode == "check":
        guard()
        stage.replay(LAB/"cold33.json.gz", read(LAB/"manifest.json"), args.pin)
        require(stage.freeze(LAB) == read(LAB/"manifest.json")["deployment"], "machine or files")
        confirm(LAB, args.pin, args.receipt, args.approval)
        print("checked", args.pin, args.approval)
    else:
        collect(LAB, args.pin, args.receipt, args.approval)
