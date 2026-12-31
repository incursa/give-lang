"""One reservation, two separate service schedules. Replay never launches a service."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
import json
import os
from pathlib import Path

import admission
from protocol import (BLOCKS, BUILDS, HOLD, ORDERS, ROOT, execute, quote, require,
                      run, summarize, validate_row)

SCHEMA = "give.service-integrated.v1"


def validate_records(group, rows, snapshots):
    require(len(snapshots) == BLOCKS and all(s["before"] and s["after"] for s in snapshots), "load snapshots")
    stamps = [datetime.fromisoformat(row["utc"]) for row in rows]
    require(all(s.tzinfo is not None and s.utcoffset().total_seconds() == 0 for s in stamps), "UTC")
    require(stamps == sorted(set(stamps)), "clock step or row order")
    return summarize(group, rows)


def replay(path, digest, pin, group):
    require(run.digest(path) == digest, "archive SHA")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    require(raw.get("schema") == SCHEMA and raw.get("group") == group, "different study")
    require(run.sha(run.encode(raw["manifest"]) + b"\n") == pin, "manifest SHA")
    admission.verify(raw["manifest"]["pins"])
    admission.validate_checks(raw["manifest"]["checks"])
    return validate_records(group, raw["rows"], raw["cpu"])


def record(group, roots, folder, hold, reservation):
    size = len(ORDERS[group]) // BLOCKS
    for i, key in enumerate(ORDERS[group]):
        block = key[0]
        require(hold.read_bytes() == reservation, "reservation changed")
        if i % size == 0:
            run.write(folder / f"before-{block}.json", quote.cpu())
        row = dict(key=list(key), utc=datetime.now(timezone.utc).isoformat())
        try:
            p = execute(group, roots, key)
            row.update(code=p.returncode, output=p.stdout, error=p.stderr)
        except BaseException as exc:
            row.update(code=None, error=repr(exc), output=str(getattr(exc, "stdout", "")),
                       stderr=str(getattr(exc, "stderr", "")))
            raise
        finally:
            run.write(folder / f"row-{i:04}.json", row)
        validate_row(group, row, key)
        if i % size == size - 1:
            run.write(folder / f"after-{block}.json", quote.cpu())


def archive(group, folder, manifest, pin):
    rows = [run.load(p) for p in sorted(folder.glob("row-*.json"))]
    snapshots = [{s: run.load(folder / f"{s}-{i}.json") for s in ("before", "after")}
                 for i in range(1, BLOCKS + 1)]
    bundle = dict(schema=SCHEMA, group=group, manifest=manifest, rows=rows, cpu=snapshots)
    path = folder / "evidence.json.gz"
    with path.open("xb") as f:
        f.write(gzip.compress(run.encode(bundle), mtime=0))
    digest = run.digest(path)
    print(group, digest, flush=True)
    run.write(folder / "summary.json", replay(path, digest, pin, group))


def check_reservation(lock, hold):
    # These must refer to the host's shared reservation. A checkout-local
    # lock would allow two private builds to measure on the same host.
    for path, key in ((lock, "GIVE_LAB_LOCK"), (hold, "GIVE_LAB_HOLD")):
        require(path is not None and path.is_absolute() and path.is_file() and
                str(path) == os.environ.get(key) and not path.resolve().is_relative_to(ROOT),
                f"expected shared {key} outside the experiment tree")
    require(hold == HOLD and not hold.samefile(lock), "distinct shared lock and reservation required")


def collect(args, roots):
    lock, hold, dest = args.lock, args.hold, args.approved_output
    check_reservation(lock, hold)
    reservation = hold.read_bytes()
    require(reservation.strip() and run.digest(args.pins) == args.manifest_sha256, "reservation or pin")
    frozen = run.load(args.pins)
    admission.verify(frozen["pins"])
    admission.validate_checks(frozen["checks"])
    dest.mkdir()
    run.write(dest / "pins.json", frozen)
    for group in ORDERS:
        (dest / group).mkdir()
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX)
        try:
            require(hold.read_bytes() == reservation and admission.freeze(args, roots) == frozen["pins"],
                    "preflight drift")
            for group in ORDERS:
                record(group, roots, dest / group, hold, reservation)
                print("CAPTURED", group, flush=True)
            require(hold.read_bytes() == reservation and admission.freeze(args, roots) == frozen["pins"],
                    "drift at completion")
        finally:
            fcntl.flock(stream, fcntl.LOCK_UN)
            print("RELEASED", flush=True)
    for group in ORDERS:
        archive(group, dest / group, frozen, args.manifest_sha256)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in (*BUILDS, "closed", "archive", "seq-patch", "release", "pins",
                "approved-output", "hold", "lock", "replay"):
        parser.add_argument("--" + key, type=Path)
    parser.add_argument("--proof", type=Path, action="append")
    parser.add_argument("--release-sha256")
    parser.add_argument("--manifest-sha256")
    parser.add_argument("--group", choices=ORDERS)
    parser.add_argument("--sha256")
    args = parser.parse_args()
    if args.replay:
        require(args.group and args.sha256 and args.manifest_sha256 and not args.approved_output, "replay pins")
        print(json.dumps(replay(args.replay, args.sha256, args.manifest_sha256, args.group), indent=2))
        return
    require(all((args.signed, args.seq, args.final, args.closed, args.archive, args.seq_patch, args.release,
                 args.release_sha256, args.proof, args.pins)), "supply all artifact and evidence inputs")
    roots = {k: getattr(args, k).resolve() for k in (*BUILDS, "closed")}
    require(len(set(roots.values())) == 4, "separate workspaces")
    if args.approved_output:
        collect(args, roots)
        return
    require(not args.pins.exists() and not HOLD.exists(), "fresh preflight outside reservation")
    fixed = admission.freeze(args, roots)
    admission.verify(fixed)
    evidence = admission.checks(roots)
    admission.validate_checks(evidence)
    require(admission.freeze(args, roots) == fixed, "drift during checks")
    run.write(args.pins, dict(pins=fixed, checks=evidence))
    print("PASS", run.digest(args.pins), {k: len(v) for k, v in ORDERS.items()})


if __name__ == "__main__":
    main()
