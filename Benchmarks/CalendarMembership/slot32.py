"""Calendar membership gate. Freeze verifies inputs without invoking any workload."""
import argparse
import fcntl
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "SmallQuotients"))
import slot31 as s
from reconstruct import schedule as calendar_order
from slot31 import digest, guard, need, read, save, sha

PARENT = "7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129"
PATCH = "a1e4eca605282da5a9d1063448077502598a15d13f153c238a0acd8b55212ea0"
KERNEL = "a5778f182e0bc06f2c01196c1686c68f8e5779576d76d6f11e90474918c1a817"
EXE = "628fb854ba412f6ac640b919d8e315526748f005f270acef47723b6be7bbccee"
SYMBOL = "d7f73ecab12fed7989fe8bbf26ca0c130e344d887e91b8961418427f1333cca6"
ORDER = "7cf63eb222b21cadf6a6aea7c5db39bb3351d614794c49e2d443fe379236ba60"


def schedule():
    check, blocks = s.schedule()
    checks = [r for r in check if r[0] == "civil"]
    rows = [[r for r in block if r[0] == "civil"] for block in blocks]
    earlier = calendar_order()
    need([r[1:] for r in checks] == earlier["checks"] and
         [[r[1:] for r in b] for b in rows] == earlier["blocks"], "order drift")
    return checks, rows


def commands():
    checks, rows = schedule()
    timed = [[s.argv(*r, False) for r in b] for b in rows]
    need(digest(timed) == ORDER, "command drift")
    return dict(check=[s.argv(*r, True) for r in checks], blocks=timed)


def tools():
    return s.tools() | {p: sha(HERE / p) for p in ("Protocol.md", "slot32.py", "report32.py")}


def deployment(lab, parent):
    # Rebase the old arm to the exact Slot 31 candidate. Change only the
    # reviewed CIL output and the two reports containing its new digest.
    files = {}
    for key, value in parent["files"].items():
        if key.startswith("civil/new/"):
            files[key.replace("/new/", "/old/")] = value
            files[key] = value
        elif key.startswith("civil/") and not key.startswith("civil/old/"):
            files[key] = value
    new = "civil/new/"
    files[new+"aot/Measure"] = EXE
    files[new+"aot/Measure.dSYM/Contents/Resources/DWARF/Measure"] = SYMBOL
    for k in ("kernel/", s.IL):
        files[new+k+"GiveNumeric.dll"] = KERNEL
    for k in ("lowering.json", "kernel/api.json"):
        prev = read(lab/"civil/old"/k)
        item = prev if k == "kernel/api.json" else prev["api"]
        need(item["assemblySha256"] == s.NEW["civil"][0], "wrong .38")
        item["assemblySha256"] = KERNEL
        need(read(lab/new/k) == prev, "changed ABI, proof or plan")
        files[new+k] = sha(lab/new/k)
    for case in (*s.CASES, "boundary"):
        rows = s.probes("civil") if case == "boundary" else s.labels("civil", case)
        meta = parent["work"]["civil"][case]
        need(len(rows) == 2048 and s.sha256(s.csv(rows)).hexdigest() == meta["labels"]
             == files["civil/"+case+".csv"] and
             s.sha256(s.csv([r[-2:] for r in rows])).hexdigest() == meta["answers"], case)
    return files


def build_inputs(root, parent):
    pins = parent["build"]
    inputs = {k: v for k, v in pins.items() if k.startswith((
        "production/Benchmarks/Matched/Give/civil.", "production/Benchmarks/Matched/Host/",
        "production/Benchmarks/Matched/Reference/", "provenance/")) and not k.endswith(".dll")}
    inputs.update({"provenance/old.dll": pins["provenance/calendar-compiler.dll"],
                   "provenance/new.dll": "fe25fe2e70b7718254facab4dfdd74c026d73f14ed3ce7858e7e7a276ed20924",
                   "provenance/quotient.patch": s.PATCH, "provenance/membership.patch": PATCH})
    sources = ("Cil.Numeric.cs", "NumericInstructions.cs", "NumericTarget.cs", "NumericTarget.Membership.cs")
    for name in sources:
        current = "production/Experiments/Library/" + name
        inputs[current] = inputs["provenance/new/"+name] = sha(root/current)
        if name != sources[-1]:
            inputs["provenance/old/"+name] = pins[current]
    return inputs


def verify_inputs(lab, frozen):
    need(frozen["tools"] == tools() and frozen["commands"] == commands()
         and frozen["env"] == s.prior.ENV and frozen["parent"] == PARENT, "tools or policy")
    for root, key in ((lab, "files"), (lab.parent, "build")):
        for name, expected in frozen[key].items():
            path = root / name
            need(not path.is_symlink() and path.resolve().is_relative_to(root) and sha(path) == expected, name)
    need(all(os.access(lab/"civil"/p, os.X_OK) for p in s.PATHS.values()), "execute bit")


def snapshot(lab):
    guard()
    path = s.HERE / "manifest.json"
    need(sha(path) == PARENT, "Slot 31 manifest")
    parent = read(path)
    s.validate_manifest(parent, PARENT)
    inputs = parent["inputs"]
    guard()
    host = s.prior.host()
    guard()
    host["sdk"] = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    need(host == inputs["host"], "host changed")
    record = dict(schema="give.membership.inputs.v1", parent=PARENT, host=host, env=s.prior.ENV,
                  files=deployment(lab, inputs), build=build_inputs(lab.parent, inputs),
                  work=inputs["work"]["civil"], tar=inputs["tar"], tree=inputs["tree"],
                  feed=inputs["feed"], tools=tools(), commands=commands())
    verify_inputs(lab, record)
    return record


def validate(data, pin):
    need(digest(data) == pin and data["schema"] == "give.membership.slot32.v1", "manifest drift")
    frozen = data["inputs"]
    need(digest(frozen) == data["freeze"] and frozen["parent"] == PARENT and frozen["tools"] == tools()
         and frozen["commands"] == commands() and frozen["env"] == s.prior.ENV, "preflight drift")
    for row, item in zip(data["checks"], schedule()[0], strict=True):
        s.validate(row, *item, True)


def admit(lab, pin):
    guard()
    need(sha(lab/"freeze.json") == pin, "unapproved inputs")
    frozen = snapshot(lab)
    need(digest(frozen) == pin, "deployment drift")
    directory = lab/"checks"
    guard()
    directory.mkdir()
    rows = []
    for i, item in enumerate(schedule()[0]):
        guard()
        row = s.execute(lab, item, True)
        guard()
        save(directory/f"{i:02}.json", row)
        s.validate(row, *item, True)
        rows.append(row)
    need(snapshot(lab) == frozen, "admission drift")
    data = dict(schema="give.membership.slot32.v1", freeze=pin, inputs=frozen, checks=rows)
    validate(data, digest(data))
    guard()
    save(lab/"manifest.json", data)
    print("verified", len(rows), "checks", digest(data))


def confirm(lab, pin):
    need(sha(lab/"manifest.json") == pin, "wrong admission")
    data = read(lab/"manifest.json")
    validate(data, pin)
    need(sha(lab/"freeze.json") == data["freeze"], "freeze drift")
    verify_inputs(lab, data["inputs"])
    return data["inputs"]


def reservation(lab, pin):
    need(pin and len(pin) == 64 and os.environ.get("GIVE_MEMBERSHIP_APPROVED") == pin, "no grant")
    hold, lock = (Path(os.environ["GIVE_LAB_"+k]) for k in ("HOLD", "LOCK"))
    for p in (hold, lock):
        need(p.is_absolute() and p.is_file() and not p.is_symlink()
             and not p.resolve().is_relative_to(lab.parent), "external reservation required")
    need(not hold.samefile(lock) and sha(hold) == os.environ["GIVE_LAB_RESERVATION"], "reservation")
    return lock


def collect(lab, pin):
    lock = reservation(lab, pin)
    dest = lab/"capture"
    with lock.open("rb") as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)

        def active():
            need(reservation(lab, pin) == lock and os.path.samestat(lock.stat(), os.fstat(stream.fileno())),
                 "reservation changed")

        active()
        frozen = confirm(lab, pin)
        need(all(frozen["host"][k] == v for k, v in s.prior.host().items()), "host changed")
        active()
        dest.mkdir()
        save(dest/"reservation.json", dict(manifest=pin, hold=os.environ["GIVE_LAB_RESERVATION"]))
        for i, block in enumerate(schedule()[1]):
            active()
            save(dest/f"{i}-before.json", s.conditions())
            for j, item in enumerate(block):
                active()
                row = s.execute(lab, item, False)
                save(dest/f"{i}-{j}.json", row)
                need(row["argv"] == frozen["commands"]["blocks"][i][j], "order")
                s.validate(row, *item, False)
            save(dest/f"{i}-after.json", s.conditions())
        active()
        confirm(lab, pin)
        active()
        save(dest/"complete.json", dict(blocks=8, rows=64, manifest=pin))
    print("released", dest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("freeze", "admit", "verify", "collect"))
    parser.add_argument("lab", type=Path)
    parser.add_argument("pin", nargs="?")
    args = parser.parse_args()
    lab = args.lab.resolve()
    if args.mode == "collect":
        collect(lab, args.pin)
    else:
        guard()
        if args.mode == "freeze":
            inputs = snapshot(lab)
            guard()
            save(lab/"freeze.json", inputs)
            print("frozen", digest(inputs))
        elif args.mode == "admit":
            admit(lab, args.pin)
        else:
            need(confirm(lab, args.pin) == snapshot(lab), "drift")
            print("verified", args.pin)
