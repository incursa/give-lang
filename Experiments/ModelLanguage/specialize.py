# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run python3 -B Experiments/ModelLanguage/specialize.py [NEW_DIRECTORY] from the checkout root."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
LIB = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
MODEL = "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"

TRANSIT = """namespace Transit;
public record Rate { int mode; int legacy; int per; }
public record Ticket { int obsolete; Rate rate; int baseCost; }
private int Accumulate(int per, int n) {
    var total = 0;
    for (var i = 0; i < n; i++) { total = total + per; }
    return total;
}
private int Legacy(int price, int n) { return price + n; }
public int Charge(Ticket t, int n) {
    return if (t.rate.mode == 1) { Accumulate(t.rate.per, n) + t.baseCost } else { Legacy(t.rate.legacy, n) };
}
"""
CLIENT = """namespace Fare;
import Transit;
public int Fixed(int n) {
    return Charge(Ticket(1/0, Rate(1, 1/0, 3), 8), n);
}
public int Dynamic(int n, int mode) {
    return Charge(Ticket(1/0, Rate(mode, 10/(mode*(mode-1)), 3), 8), n);
}
"""
FIXED = "Fare.Fixed"
DYNAMIC = "Fare.Dynamic"
# At mode 1 the legacy price would divide by zero. At mode 0 it is demanded.
CASES = {
    FIXED: [([-1], 8), ([0], 8), ([1], 11), ([3], 17), ([4], "IterationLimit"), ([2], 14)],
    DYNAMIC: [([0, 1], 8), ([3, 1], 17), ([4, 1], "IterationLimit"), ([4, 2], 9),
              ([4, 0], "DivisionByZero"), ([2, -1], 7), ([2147483647, 2], "Overflow"),
              ([1, -2147483648], "Overflow"), ([2, 1], 14)],
}


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def run(*args, data=b"", reject=None):
    p = subprocess.run(["dotnet", *args], cwd=ROOT, input=data, capture_output=True)
    if reject:
        require(p.returncode == 1 and not p.stdout and reject in p.stderr, (args, p.stderr[:500]))
    else:
        require(p.returncode == 0 and not p.stderr, (args, p.stderr[:500], p.stdout[:500]))
    return p.stdout


def pack(folder, text):
    folder.mkdir()
    src = folder / "Transit.gv"
    src.write_text(text, encoding="utf-8")
    (folder / "Transit.gv.json").write_text('{"schema":"give.project.v3","source":"Transit.gv"}')
    raw = run(LIB, "pack", "Transit", src)
    module = folder / "Transit.json"
    module.write_bytes(raw)
    return src, module, sha256(raw).hexdigest()


def inspect(raw, entries, optimized):
    doc = json.loads(raw)
    require(doc["schema"] == "give.entries.v7" and doc["exports"] == sorted(entries), "Entry contract")
    bodies = {e["name"]: [s["activity"] for s in e["plan"]["steps"]]
              for b in doc["bodies"] for e in b["exports"]}
    slots = [a for body in bodies.values() for a in body]
    fixed = optimized and DYNAMIC not in entries
    # Shared dynamic callers still need the mode and the dormant alternative.
    expected = set(entries) | {"Transit.Accumulate", "Transit.Charge", "Transit.Loop0"}
    if not fixed:
        expected.add("Transit.Legacy")
    require(set(bodies) == expected, ("Reachable bodies", list(bodies)))
    rate = "Rate.per.int" if fixed else "Rate.mode.int.legacy.int.per.int"
    obsolete = "" if optimized else "obsolete.int."
    ticket = f"Ticket.{obsolete}rate.({rate}).baseCost.int"
    ports = {s["type"] for s in slots if s["type"].startswith("record.")}
    require(ports == {f"record.{t}@unit.Transit" for t in (rate, ticket)}, ("Record layouts", ports))
    ops = [a["name"] for a in bodies["Transit.Charge"]]
    require(("Select" in ops) == ("call.Transit.Legacy" in ops) == (not fixed), ops)
    # Field indices count flattened leaves. Moving the child also moves baseCost.
    offsets = [op for op in ops if op.startswith("Field.")]
    if fixed:
        require(offsets == ["Field.0", "Field.0", "Field.1"], offsets)
        require(not any(a["name"] == "Div" for a in slots), "Dormant fault retained")
    else:
        require(("Field.3" if optimized else "Field.4") in offsets, offsets)
        require(any(a["name"] == "Div" for a in slots), "Missing fault control")
    require(any(a["name"] == "Iterate.Transit.Loop0" for a in bodies["Transit.Accumulate"])
            and bodies["Transit.Loop0"][-1]["name"] == "IterationResult", "Loop edge")
    return dict(bodies=len(bodies), activities=len(slots), bytes=len(raw), sha256=sha256(raw).hexdigest())


def execute(file, entries):
    cases = [(e, args, v) for e in entries for args, v in CASES[e]]
    request = b"".join((json.dumps(dict(id=str(i), entry=e, args=list(map(str, args)))) + "\n").encode()
                       for i, (e, args, _) in enumerate(cases))
    for flags in (["--checked"], []):
        raw = run(HOST, "--serve", file, "--workers", "1", "--iteration-limit", "3", *flags, data=request)
        replies = [json.loads(line) for line in raw.splitlines()]
        require(len(replies) == len(cases), (file, flags, len(replies)))
        for i, ((e, args, v), row) in enumerate(zip(cases, replies)):
            value, failure = (str(v), None) if isinstance(v, int) else (None, v)
            require((row["id"], row["value"], row["failure"], row["calls"], row["publication"])
                    == (str(i), value, failure, [], None), (file, flags, e, args, v, row))


def roundtrip(folder, raw, entries):
    folder.mkdir()
    original, listing, compact, decoded = (folder / f for f in ("package.json", "view.gasm", "model.gmb", "read.json"))
    original.write_bytes(raw)
    for src, dest in ((original, listing), (listing, compact), (compact, decoded)):
        run(MODEL, "loops", src, dest)
    require(listing.read_bytes().startswith(b"give.model.0 checked.loops.1\n"), listing)
    require(compact.read_bytes().startswith(b"GML\0\x07"), compact)
    require(decoded.read_bytes() == raw, "GML changed the package")
    for first in (listing, compact):
        again = folder / ("again" + first.suffix)
        run(MODEL, "loops", decoded, again)
        require(first.read_bytes() == again.read_bytes(), ("Noncanonical GML", first))
    wrong = folder / "older.gasm"
    run(MODEL, "views", original, wrong, reject=b"loops profile")
    require(not wrong.exists(), "Older profile wrote an output")
    for file in (original, decoded):
        execute(file, entries)


def test(folder):
    client = folder / "Fare.gv"
    client.write_text(CLIENT, encoding="utf-8")
    src, module, pin = pack(folder / "first", TRANSIT)
    _, changed, new_pin = pack(folder / "changed", TRANSIT.replace("price + n", "price - n"))
    require(new_pin != pin, "Expected a distinct producer")
    for entries in ([FIXED], [DYNAMIC], [FIXED, DYNAMIC]):
        stats = []
        for optimized in (False, True):
            flags = ["--specialize"] if optimized else []
            for name in entries:
                flags.extend(["--entry", name])
            raw = run(LIB, "package", *flags, src, client)
            pinned = run(LIB, "package", *flags, "--module", module, pin, client)
            require(raw == pinned, ("Source and module disagree", entries, flags))
            run(LIB, "package", *flags, "--module", changed, pin, client, reject=b"incorrect SHA-256 pin")
            if entries == [FIXED]:
                revised = run(LIB, "package", *flags, "--module", changed, new_pin, client)
                require((raw == revised) == optimized, "Changed dormant helper must disappear only after specialization")
            stats.append(inspect(raw, entries, optimized))
            name = "-".join(entries) + ("-specialized" if optimized else "-original")
            roundtrip(folder / name, raw, entries)
        require(stats[1]["activities"] < stats[0]["activities"], stats)
        print(json.dumps(dict(entries=entries, original=stats[0], specialized=stats[1])))
    print("PASS specialized source and pinned packages, nested layouts, GML 7, checked and guided calls")


if __name__ == "__main__":
    if len(sys.argv) > 2:
        sys.exit("Usage: python3 -B Experiments/ModelLanguage/specialize.py [NEW_DIRECTORY]")
    for project in ("Library", "ModelLanguage/Tool", "RequestHost"):
        run("build", "Experiments/" + project, "-m:2", "-nr:false", "-c", "Release", "-p:NuGetAudit=false", "-v:q")
    if len(sys.argv) == 2:
        output = Path(sys.argv[1]).resolve()
        output.mkdir()
        test(output)
    else:
        (ROOT / "tmp").mkdir(exist_ok=True)
        with TemporaryDirectory(prefix="specialize.", dir=ROOT / "tmp") as tmp:
            test(Path(tmp))
