"""Private staging and separate, one-shot cold and timed gates for Slot 34."""
import argparse
import fcntl
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

import portfolio as p
from portfolio import FAMILIES, ROLES, digest, need, read, s, save, sha

guard = s.guard


def verify_link(record, refs, inspected):
    binary = Path(record["path"])
    managed = "plan" in record
    arm = binary.parent.parent
    build = arm / ("build" if managed else "build-cs-aot")
    il = build/"bin/Measure/release_osx-arm64"
    kernel = arm/("kernel" if managed else "reference")/"GiveNumeric.dll"
    symbol = Path(str(binary)+".dSYM/Contents/Resources/DWARF/Measure")
    need(sha(il/"Measure.dll") == record["host"] and sha(il/"Measure.runtimeconfig.json") == record["rtc"]
         and sha(kernel) == sha(il/"GiveNumeric.dll") == record["kernel"]
         and sha(symbol) == record["symbol"], "linked input drift")
    if managed:
        need(sha(arm/"plan.json") == record["plan"] and sha(arm/"proof.json") == record["proof"], "plan")
    response = (build/"obj/Measure/release_osx-arm64/native/Measure.ilc.rsp").read_bytes()
    root = Path(response.splitlines()[3][3:].decode().split("/packages/")[0])
    norm = response.replace(str(arm).encode(), b"@arm").replace(
        str(root).encode()+b"/packages/", b"@root/packages/")
    need(p.sha256(norm).hexdigest() == record["rsp"], "ILC arguments")
    if root not in inspected:
        guard()
        need(len(refs) == 175 and all(sha(root/name) == h for name, h in refs.items()), "framework refs")
        inspected.add(root)


def paths(arms):
    records = {}
    for f in FAMILIES:
        for role, key in zip(ROLES, ("baseline", "candidate", "native", "csharp"), strict=True):
            path = p.argv(f, "valid", role, True)[0]
            record = arms[f][key]
            need(records.setdefault(path, record) == record, "different A/A images")
        for c in p.ALL:
            records[f"{f}/{c}.csv"] = arms[f]["fixtures"][c]
    need(len(records) == 32, "17 executables and 15 CSVs")
    return records


def check_sources(locator, frozen):
    guard()
    need(sha(locator) == p.PLAN, "unreviewed locator")
    plan = json.loads(locator.read_bytes())
    need(p.project(plan) == frozen["pins"] and digest(plan["schedule"]) == p.ORDER, "locator drift")
    for k, h in (plan["archives"] | plan["lowerings"]).items():
        guard()
        path = Path(k) if Path(k).is_absolute() else p.BENCH.parent / k.removeprefix("source/")
        need(sha(path) == h, "archive, lowering or patch drift")
    original = s.retest.read(p.BENCH/"Matched/evidence/evidence.json.gz")["pins"]["files"]
    need(all(sha(p.BENCH.parent/k) == v for k, v in original.items()
             if k.startswith("Benchmarks/Matched/")), "matched source drift")
    refs = Path(plan["arms"]["alpha"]["baseline"]["path"]).parents[1]/"refs.json"
    need(sha(refs) == plan["refs"], "reference manifest")
    records, inspected = paths(plan["arms"]), set()
    for record in records.values():
        guard()
        path = Path(record["path"])
        need(not path.is_symlink() and sha(path) == record.get("exe", record.get("sha")), "held image")
        if "kernel" in record:
            verify_link(record, json.loads(refs.read_bytes()), inspected)
    return records


def host(active):
    active()
    need(s.prior.host() == {k: v for k, v in p.HOST.items() if k != "sdk"}, "host drift")
    # Only the untimed gate needs the SDK. The measured binaries are self-contained.
    if active is guard:
        active()
        need(subprocess.check_output(["dotnet", "--version"], text=True).strip() == p.HOST["sdk"], "SDK")


def frozen_inputs():
    return p.inputs(read(p.HERE/"pins.json"))


def verify(lab, pin, active):
    active()
    frozen = read(lab/"inputs.json")
    need(digest(frozen) == pin and frozen == frozen_inputs(), "input drift")
    host(active)
    media = lab/"media"
    records = paths(frozen["pins"]["arms"])
    need(not media.is_symlink() and (lab/"temp").is_dir() and not (lab/"temp").is_symlink(), "paths")
    need(all(not f.is_symlink() and (f.is_dir() or str(f.relative_to(media)) in records)
             for f in media.rglob("*")), "extra media")
    for name, record in records.items():
        path = media/name
        need(path.is_file() and sha(path) == record.get("exe", record.get("sha"))
             and (path.stat().st_mode & 0o777) == (0o555 if "exe" in record else 0o444), name)
    active()
    return frozen


def stage(lab, locator):
    guard()
    frozen = frozen_inputs()
    records = check_sources(locator, frozen)
    guard()
    lab.mkdir()
    guard()
    (lab/"temp").mkdir()
    for name, record in records.items():
        target = lab/"media"/name
        guard()
        target.parent.mkdir(parents=True, exist_ok=True)
        guard()
        shutil.copyfile(record["path"], target)
        guard()
        target.chmod(0o555 if "exe" in record else 0o444)
    guard()
    save(lab/"inputs.json", frozen)
    pin = digest(frozen)
    verify(lab, pin, guard)
    print("staged", pin)


def run_one(lab, item, cold, file, active):
    f, c, r = item
    args = p.argv(*item, cold)
    row = dict(family=f, case=c, role=r, argv=args)
    active()
    if not cold:
        start = time.monotonic_ns()
    try:
        proc = subprocess.run(args, cwd=lab/"media", env=s.prior.ENV, capture_output=True, timeout=90)
        row.update(code=proc.returncode, stdout=proc.stdout.decode(errors="replace"),
                   stderr=proc.stderr.decode(errors="replace"))
    except (OSError, subprocess.TimeoutExpired) as e:
        row.update(code=None, error=str(e), stdout=(getattr(e, "stdout", None) or b"").decode(errors="replace"),
                   stderr=(getattr(e, "stderr", None) or b"").decode(errors="replace"))
    if not cold:
        row["process_ns"] = time.monotonic_ns()-start
    # The exclusive directory is the terminal attempt marker even after interruption.
    save(file, row)
    active()
    p.validate(row, item, cold)
    return row


def admit(lab, pin, receipt, receipt_hash):
    need(os.environ.get("GIVE_PORTFOLIO_COLD") == p.pin(pin), "cold grant")
    guard()
    frozen = verify(lab, pin, guard)
    clearance = read(receipt)
    p.authorize(frozen, clearance, receipt_hash)
    dest = lab/"checks"
    guard()
    dest.mkdir()
    guard()
    save(dest/"receipt.json", clearance)
    checks = [run_one(lab, item, True, dest/f"{i:02}.json", guard)
              for i, item in enumerate(p.schedule()[0])]
    verify(lab, pin, guard)
    manifest = dict(inputs=frozen, receipt=clearance, checks=checks)
    p.validate_manifest(manifest, digest(manifest), receipt_hash)
    guard()
    save(lab/"manifest.json", manifest)
    print("60 admitted", digest(manifest))


def confirm(lab, pin, receipt_hash, active):
    active()
    m = read(lab/"manifest.json")
    p.validate_manifest(m, pin, receipt_hash)
    verify(lab, digest(m["inputs"]), active)
    expected = {f"{i:02}.json": row for i, row in enumerate(m["checks"])}
    expected["receipt.json"] = m["receipt"]
    dest = lab/"checks"
    need(not dest.is_symlink() and {x.name for x in dest.iterdir()} == set(expected), "cold files")
    for name, record in expected.items():
        need(not (dest/name).is_symlink() and sha(dest/name) == digest(record), "cold records")
    active()


def reserve(lab, pin):
    need(os.environ.get("GIVE_PORTFOLIO_APPROVED") == p.pin(pin), "timed grant")
    hold, lock = (Path(os.environ["GIVE_LAB_"+k]) for k in ("HOLD", "LOCK"))
    for file in (hold, lock):
        need(file.is_absolute() and file.is_file() and not file.is_symlink()
             and not file.resolve().is_relative_to(lab.parent), "external HOLD and lock required")
    need(not hold.samefile(lock) and sha(hold) == p.pin(os.environ["GIVE_LAB_RESERVATION"]), "reservation")
    return lock


def collect(lab, pin, receipt_hash):
    lock = reserve(lab, pin)
    dest = lab/"capture"
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)

        def active():
            need(reserve(lab, pin) == lock and os.path.samestat(lock.stat(), os.fstat(stream.fileno())),
                 "lock replaced")

        active()
        dest.mkdir()
        save(dest/"reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"]))
        confirm(lab, pin, receipt_hash, active)
        stamp = None

        def snapshot(i, when):
            nonlocal stamp
            active()
            snap = s.conditions()
            save(dest/f"{i}-{when}.json", snap)
            stamp = p.check_snapshot(snap, stamp)

        for i, block in enumerate(p.schedule()[1]):
            snapshot(i, "before")
            for j, item in enumerate(block):
                run_one(lab, item, False, dest/f"{i}-{j}.json", active)
            snapshot(i, "after")
        confirm(lab, pin, receipt_hash, active)
        save(dest/"complete.json", dict(blocks=8, rows=320, manifest=pin))
    print("released", dest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    for mode in ("inspect", "stage", "admit", "verify", "collect"):
        cmd = commands.add_parser(mode)
        if mode != "inspect":
            cmd.add_argument("lab", type=Path)
        if mode in ("stage", "inspect"):
            cmd.add_argument("locator", type=Path)
        else:
            cmd.add_argument("pin")
            cmd.add_argument("receipt_hash")
        if mode == "admit":
            cmd.add_argument("receipt", type=Path)
    args = parser.parse_args()
    if args.mode != "collect":
        guard()
    if args.mode != "inspect":
        need(args.lab.is_absolute() and args.lab.resolve() == args.lab, "canonical absolute lab")
    if args.mode == "inspect":
        data = frozen_inputs()
        check_sources(args.locator, data)
        print("static only", digest(data))
    elif args.mode == "stage":
        stage(args.lab, args.locator)
    elif args.mode == "admit":
        admit(args.lab, args.pin, args.receipt, args.receipt_hash)
    elif args.mode == "verify":
        confirm(args.lab, args.pin, args.receipt_hash, guard)
        print("confirmed", args.pin)
    else:
        collect(args.lab, args.pin, args.receipt_hash)
