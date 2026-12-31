"""Slot 31 admission and acquisition. Only collect can launch timed work."""
import argparse
from collections import Counter
import fcntl
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
BENCH = HERE.parent
sys.path.insert(0, str(BENCH / "CalendarFollowup"))
import admission as prior
from reconstruct import ARCHIVES, paired, retest
from campaign import CASES, csv, labels, need, read, sha, work
from challenge import probes
from slot import conditions
from replay import RATIOS, describe

bridge = retest.d
encode = paired.original.encode
digest = paired.digest
guard = prior.guard
save = prior.save
DOMAINS = ("civil", "alpha")
ROLES = ("baseline", "candidate", "native", "cs-aot")
PATHS = dict(zip(ROLES, ("old/aot/Measure", "new/aot/Measure", "native", "cs-aot/Measure")))
PATCH = "b37b36eee765a1a5443462700e08b3cad61b59d3619e92699102a369c3717927"
TAR = "f74db4b359f5a3ae84a3ef43719b37e04bb160f69524f2415746506c2db73d14"
SLOT29 = "ab934e7b71eaaf1637952f9b1bce171da4eea6731d77b45c66481baeb90d7b9f"
NEW = {
    "civil": ("e1d1a8411168c0ec52d0f358e4d99acefa663c7d89b9901c019741c60328e483",
              "84a3248c3d2ae7faf2769bd29ce83e271bc23b40df9451157e3aa9022b86ee9d"),
    "alpha": ("9b6096208636aa23d55f75e59e570b7fd8082c239dee97f856f4c7642909b68d",
              "2e1c462f5f3e9f8799031cc5732be9eb140791853a220537bcd04a2cd3eedada"),
}
IL = "build/bin/Measure/release_osx-arm64/"
LINK = {"runtime.json": "bc0436590662ab42c75002d41af26da0d8dbe80a373a1241156b32a226f24d91",
        "ilc.rsp": "2faec7d8e874385321b6d8006f2a8bcb64ba2a400086b173c38f7a13620ace53",
        "refs.json": "5666daa32e4a2bc379164414a58c94914843a2593d0a3bf848e1bba52a67244f"}


def schedule():
    blocks = []
    for i in range(4):
        roles = ROLES if i < 2 else (ROLES[1], ROLES[0], ROLES[3], ROLES[2])
        names = dict(zip(("old", "new", "native", "cs-aot"), roles))
        rows = [(f, c, names[r]) for f, c, a, r in paired.order(2*(i % 2))
                if a == "aot" and f in DOMAINS]
        groups = [[row for row in rows if row[0] == f] for f in dict.fromkeys(r[0] for r in rows)]
        block = [row for start in (0, 4) for group in groups for row in group[start:start+4]]
        blocks.extend([block, block[::-1]])
    for f in DOMAINS:
        for c in CASES:
            orders = [[r for domain, case, r in b if (domain, case) == (f, c)] for b in blocks]
            for order in orders:
                need(len(order) == 4 and set(order) == set(ROLES)
                     and abs(order.index("candidate") - order.index("baseline")) == 1, "pair")
            for pos in zip(*orders, strict=True):
                need(Counter(pos) == {r: 2 for r in ROLES}, "imbalance")
    checks = [(f, c, r) for f in DOMAINS for c in (*CASES, "boundary") for r in ROLES]
    return checks, blocks


def argv(f, case, role, check):
    return [f + "/" + PATHS[role], f"{f}/{case}.csv", "1024", "0" if check else "9"]


def validate(row, f, case, role, check):
    need((row["family"], row["case"], row["role"]) == (f, case, role)
         and row["argv"] == argv(f, case, role, check), "wrong cell or invocation")
    arm = role if role in ("native", "cs-aot") else "aot"
    # Adapt only the already verified paths to the frozen Bridge validator.
    args = bridge.relative(bridge.command(f, case, arm, check))
    return bridge.validate(dict(row, arm=arm, argv=args), f, case, arm, check)


def tools():
    files = [HERE / p for p in ("slot31.py", "review.py", "Protocol.md")]
    files += [Path(sys.modules[m].__file__) for m in (
        "admission", "slot", "replay", "reconstruct", "paired", "retest", "diagnose",
        "build", "challenge", "report", "campaign", "fixtures")]
    return {p.relative_to(BENCH).as_posix(): sha(p) for p in files}


def deployment(lab, f, pins, original):
    files, totals = {}, {}
    for case in (*CASES, "boundary"):
        rows = probes(f) if case == "boundary" else labels(f, case)
        name = case + ".csv"
        files[name] = pins["challenges"][f] if case == "boundary" else original["tmp/matched/"+f+"/"+name]
        need(sha256(csv(rows)).hexdigest() == files[name] and len(rows) == 2048, "fixture")
        totals[case] = dict(rows=len(rows), labels=files[name],
                            answers=sha256(csv([r[-2:] for r in rows])).hexdigest(),
                            statuses=dict(Counter(str(r[-2]) for r in rows)),
                            payload=sum(r[-1] for r in rows) % 2**64)
        if case != "boundary":
            w = work(f, case)
            totals[case]["batch"] = [w["status_sum"]*1024, w["failures"]*1024,
                                     w["payload_sum"]*1024 % 2**64]
    for i, (a, b) in enumerate(zip(labels(f, "valid"), labels(f, "mixed"), strict=True)):
        need(a[-2] == 0 and (b[-2:] == (4, 0) if i % 16 == 15 else a == b), "failure order")
    for name in ("native", "cs-aot/Measure"):
        files[name] = original[f"tmp/matched/{f}/{name}"]
    base = pins["domains"][f]["new"]
    old = (prior.DLL, prior.DEPLOY[prior.CAND]) if f == "civil" else (base["aot-input"], base["aot/Measure"])
    proofs, lower = [], []
    for version, (kernel, binary) in (("old", old), ("new", NEW[f])):
        p = lab / f / version
        arm = dict(LINK)
        for name in ("aot/Measure.dSYM/Contents/Resources/DWARF/Measure", "proof.json",
                     "lowering.json", "kernel/api.json", "kernel/GiveNumeric.wasm"):
            arm[name] = sha(p / name)
        arm.update({"aot/Measure": binary, "kernel/GiveNumeric.dll": kernel,
                    IL+"GiveNumeric.dll": kernel, IL+"Measure.dll": prior.HOST, "plan.json": base["plan.json"]})
        proof, lowering = read(p / "proof.json"), read(p / "lowering.json")
        proofs.append(dict({"usesDynamicChecks": False}, **proof))
        need(not proofs[-1]["usesDynamicChecks"] and lowering["numeric"]["checks"] ==
             [{k: item[k] for k in ("slot", "operation", "proven")} for item in proof["checks"]], "proof")
        api = dict(base["api"], assemblySha256=kernel, wasmSha256=arm["kernel/GiveNumeric.wasm"],
                   planSha256=arm["plan.json"])
        need(read(p / "kernel/api.json") == api, "emitted API")
        if f == "civil" and version == "old":
            need(all(arm[k.removeprefix("candidate/")] == v for k, v in prior.DEPLOY.items()), "Slot 29")
            api["wasmSha256"] = "f3cc2a2580da77984e235a8d4ce68c887dec7a5d65b5aeb77ecac4519c7afcbe"
        need(lowering["api"] == api, "production lowering")
        del lowering["api"]["assemblySha256"]
        lower.append(lowering)
        files.update({version+"/"+key: val for key, val in arm.items()})
    need(lower[0] == lower[1] and proofs[0] == proofs[1] and old[1] != NEW[f][1], "arm drift")
    return {f+"/"+key: val for key, val in files.items()}, totals


def snapshot(lab):
    guard()
    archives = {k: v for k, v in ARCHIVES.items() if k in (
        "Matched/evidence/evidence.json.gz", "MatchedDelta/evidence.json.gz")}
    archives["CalendarFollowup/slot29.json.gz"] = SLOT29
    need(all(sha(BENCH / p) == h for p, h in archives.items()), "archives")
    pins = retest.read(BENCH/"MatchedDelta/evidence.json.gz")["pins"]
    original = retest.read(paired.original.ARCHIVED_BUNDLE)["pins"]["files"]
    need(pins["candidate"] == retest.CANDIDATE, "Alpha origin")
    files, worksets = {}, {}
    for f in DOMAINS:
        extra, worksets[f] = deployment(lab, f, pins, original)
        files.update(extra)
    root = lab.parent
    sources = {p: h for p, h in original.items() if p.startswith((
        "Benchmarks/Matched/Give/civil.", "Benchmarks/Matched/Give/alpha.",
        "Benchmarks/Matched/Host/", "Benchmarks/Matched/Reference/"))}
    build = {"production/"+k: v for k, v in sources.items()}
    build["full.patch"] = PATCH
    for p in ("compiler/bin/Library/release/Monad.Library.dll", "provenance/calendar-compiler.dll",
              "provenance/env.sh", "provenance/kernel.sh", "provenance/publish.sh",
              "production/Experiments/Library/NumericTarget.cs", "production/Experiments/Library/Cil.Numeric.cs",
              "production/Experiments/Library/NumericInstructions.cs"):
        build[p] = sha(root / p)
    packs = read(BENCH/"ScoreCapture/packages.json")
    for pattern in ("feed/*.nupkg", "packages/*/10.0.16/*.nupkg"):
        need({p.name: sha(p) for p in root.glob(pattern)} == packs, "offline feed")
    guard()
    host = prior.host()
    guard()
    host["sdk"] = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    need(all(pins["environment"][k] == v for k, v in host.items()), "different host")
    inputs = dict(files=files, work=worksets, build=build, host=host, env=prior.ENV, archives=archives,
                  tar=TAR, tree="5ef7ff34e2de2728229f9c42896f4ed76e1425e4", feed=packs)
    verify_files(lab, inputs)
    return inputs


def verify_files(lab, inputs):
    for root, key in ((lab, "files"), (lab.parent, "build")):
        for path, value in inputs[key].items():
            p = root / path
            need(not p.is_symlink() and p.resolve().is_relative_to(root) and sha(p) == value, path)
    need(all(os.access(lab/f/p, os.X_OK) for f in DOMAINS for p in PATHS.values()), "mode")


def execute(lab, item, check):
    f, case, role = item
    args = argv(*item, check)
    row = dict(family=f, case=case, role=role, argv=args)
    if not check:
        start = time.monotonic_ns()
    try:
        result = subprocess.run(args, cwd=lab, env=prior.ENV, capture_output=True, timeout=90)
        row.update(code=result.returncode, stdout=result.stdout.decode(errors="replace"),
                   stderr=result.stderr.decode(errors="replace"))
    except (OSError, subprocess.TimeoutExpired) as e:
        row.update(code=None, error=str(e), stdout=(getattr(e, "stdout", None) or b"").decode(errors="replace"),
                   stderr=(getattr(e, "stderr", None) or b"").decode(errors="replace"))
    if not check:
        row["process_ns"] = time.monotonic_ns() - start
    return row


def commands():
    return [[argv(*item, False) for item in block] for block in schedule()[1]]


def validate_manifest(data, pin):
    need(len(pin) == 64 and digest(data) == pin and data["schema"] == "give.small.slot31.v1", "pin")
    need(data["tools"] == tools() and data["inputs"]["env"] == prior.ENV, "tool or env drift")
    need(data["commands"] == commands(), "schedule drift")
    for row, item in zip(data["checks"], schedule()[0], strict=True):
        validate(row, *item, True)


def admit(lab):
    inputs = snapshot(lab)
    checks, blocks = schedule()
    receipt = dict(schema="give.small.slot31.v1", tools=tools(), inputs=inputs, commands=commands(), checks=[])
    need(len(checks) == 24 and len(blocks) == 8 and all(len(b) == 16 for b in blocks), "count")
    guard()
    directory = lab / "checks"
    directory.mkdir()
    guard()
    save(directory / "before.json", receipt)
    for index, item in enumerate(checks):
        guard()
        row = execute(lab, item, True)
        guard()
        save(directory / f"{index:02}.json", row)
        validate(row, *item, True)
        receipt["checks"].append(row)
    need(snapshot(lab) == inputs, "admission drift")
    pin = digest(receipt)
    validate_manifest(receipt, pin)
    guard()
    save(lab / "manifest.json", receipt)
    print("24 checked, frozen", pin)


def confirm(lab, pin):
    path = lab / "manifest.json"
    need(sha(path) == pin, "manifest drift")
    data = read(path)
    validate_manifest(data, pin)
    verify_files(lab, data["inputs"])
    return data


def reserve(lab, pin):
    need(os.environ.get("GIVE_QUOTIENT_APPROVED") == pin and len(pin) == 64, "approval")
    hold, lock = (Path(os.environ["GIVE_LAB_"+k]) for k in ("HOLD", "LOCK"))
    for p in (hold, lock):
        need(p.is_absolute() and p.is_file() and not p.is_symlink()
             and not p.resolve().is_relative_to(lab.parent), "external lock and reservation required")
    need(not hold.samefile(lock) and sha(hold) == os.environ["GIVE_LAB_RESERVATION"], "reservation")
    return lock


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
        need(all(data["inputs"]["host"][k] == v for k, v in prior.host().items()), "host drift")
        active()
        dest.mkdir()
        save(dest/"reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"]))
        for i, block in enumerate(schedule()[1]):
            active()
            save(dest/f"{i}-before.json", conditions())
            for j, item in enumerate(block):
                active()
                row = execute(lab, item, False)
                save(dest/f"{i}-{j}.json", row)
                need(row["argv"] == data["commands"][i][j], "order drift")
                validate(row, *item, False)
            save(dest/f"{i}-after.json", conditions())
        active()
        confirm(lab, pin)
        active()
        save(dest/"complete.json", dict(blocks=8, rows=128, manifest=pin))
    print("released", dest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("admit", "verify", "collect"))
    parser.add_argument("lab", type=Path)
    parser.add_argument("pin", nargs="?")
    args = parser.parse_args()
    lab = args.lab.resolve()
    if args.mode == "collect":
        collect(lab, args.pin)
    else:
        guard()
        if args.mode == "admit":
            admit(lab)
        else:
            need(confirm(lab, args.pin)["inputs"] == snapshot(lab), "preflight drift")
            print("verified", args.pin)
