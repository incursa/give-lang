# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check retained column execution. The two Give sources do all input and array work."""
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
SETS = ROOT / "examples/bitset/Bitsets.gv"
BITS = ROOT / "Experiments/TypesBcl/Binary/BitOperations.gv"
MAX = 2147483647


def cli(*args, error=None):
    p = subprocess.run(["dotnet", LIB, *map(str, args)], capture_output=True, text=True,
                       stdin=subprocess.DEVNULL, timeout=45)
    if error is None:
        if p.returncode or p.stderr:
            raise AssertionError((args, p))
        return p.stdout
    if p.returncode != 1 or p.stdout or error not in p.stderr:
        raise AssertionError((args, error, p))
    return p.stderr


def package(folder, entry, *files):
    path = folder / (entry + ".json")
    path.write_text(cli("package", "--entry", entry, *files), encoding="utf-8")
    return path


def expect(path, inputs, answer, *, reference=True):
    for flags in ([[], ["--interpret"]] if reference else [[]]):
        fault = answer if isinstance(answer, str) else None
        actual = cli("run-columns", *flags, path, *inputs, error=fault)
        if actual != f"{answer}\n":
            raise AssertionError((path, flags, inputs, answer, actual))


def bitsets(folder):
    def build(name):
        return package(folder, "Sets." + name, SETS, BITS)

    app = build("main")
    expect(app, (), 2502005, reference=False)
    cli("run-columns", app, 999, error="Expected 0 integer arguments")
    joint = build("Joint")
    for offset, count in [(998, 2502049), (1000, 2503014)]:
        expect(joint, (offset,), count, reference=False)

    # Keep the original assertion while changing only the shift in Give.
    changed = folder / SETS.name
    changed.write_text(SETS.read_text().replace("Joint(999)", "Joint(1000)"))
    expect(package(folder, "Sets.main", changed, BITS), (), "Contract", reference=False)
    size = build("Size")
    expect(size, (0,), 5001479, reference=False)
    expect(size, (999,), 5001486, reference=False)

    page = build("PageCount")
    for words, answer in [(0, 0), (1, 15), (2, 27), (3, 44), (16, 238), (64, 958), (1024, 16491)]:
        expect(page, (0, words, 999), answer, reference=words <= 16)
    expect(page, (0, 78125, 999), 1249406, reference=False)
    expect(page, (5000000, 78125, 999), 1252599, reference=False)

    # Cardinalities cannot distinguish reversed bit positions or a missing final right bit.
    sample, common = build("Sample"), build("Common")
    for index, left, right, both in [
        (0,      0x0d658c7c7b1211fd, 0x010ec02e5daba4d1, 0x0104802c590200d1),
        (15,     0xd5d268a073974f49, 0xcf47035047603e7f, 0xc542000043000e49),
        (78125,  0xbe30b549942bcf39, 0xf2354cbbf9f2b70b, 0xb230040990228709),
        (156249, 0x05910bc56d176662, 0xb1ce16a7a35627a5, 0x0180028521162620),
    ]:
        expect(sample, (index, 0), left)
        expect(sample, (index, 999), right)
        expect(common, (index, 999), both)
    expect(sample, (0, -1), "Overflow")
    # The normal sets never exercise the first right shift of the mixer.
    expect(sample, (0, 1073741824), 17572244620254869908)
    expect(sample, (0, 2147483584), 15672788336667446036)
    expect(sample, (0, 2147483585), "Overflow")
    print("PASS Give bitsets: 10,000,000 bits per set, positions, pages, shifts and checksum 2502005")


def controls(folder):
    def build(name):
        return package(folder, "Bins." + name, HERE / "Bins.gv")

    for method, cases in [
        ("SumSquares", [((2, 3), 29), ((-2, 3), 5), ((50000, 1), "Overflow")]),
        ("Last", [((4, 0), "Bounds"), ((4, 2), 5)]),
        ("Nested", [((3, 2), 12), ((4, 0), 0)]),
        ("NestedFault", [((0, MAX), "Bounds"), ((1, MAX), "Overflow")]),
        ("Ignore", [((MAX,), MAX)]),
        ("Delayed", [((MAX, 0), 0), ((MAX, 1), "Overflow")]),
        ("Need", [((MAX,), "Contract"), ((0,), 1)]),
        ("Shift", [((63,), 0x8000000000000000), ((64,), "Bounds"), ((-1,), "Bounds")]),
        ("Earlier", [((MAX, 64), "Overflow"), ((0, 64), "Bounds")]),
        ("Multiply", [((0xffffffffffffffff, 1), 0xffffffffffffffff), ((0xffffffffffffffff, 2), "Overflow")]),
        # At the first excess append the element itself can fail before the capacity check.
        ("High", [((131067, 2147352582), "Overflow")]),
    ]:
        path = build(method)
        for args, result in cases:
            expect(path, args, result)

    extent = build("Extent")
    for count, expected in [(-1, 0), (131066, 131066), (131067, "InvalidValue"), (MAX, "InvalidValue")]:
        expect(extent, (count,), expected)
    cli("run-columns", extent, 2147483648, error="decimal int")
    for name in ("Expose", "Branch"):
        cli("run-columns", build(name), 4, error="Unsupported run-columns")
    external = folder / "External.gv"
    external.write_text("namespace External; read int Sample(int x); public int Run(int n) { return Sample(n); }")
    cli("run-columns", package(folder, "External.Run", external), 2, error="host requirements")
    wrong = json.loads(extent.read_text())
    for body in wrong["bodies"]:
        for entry in body["exports"]:
            for step in entry["plan"]["steps"]:
                if step["activity"]["name"] == "ColumnCount.ulong":
                    step["activity"]["name"] = "ColumnCount.int"
    confused = folder / "wrong-count.json"
    confused.write_text(json.dumps(wrong))
    cli("run-columns", confused, 0, error="column type")
    # A valid empty int column is not a valid ulong seed, even for zero trips.
    def seed(doc):
        return next(step["activity"] for body in doc["bodies"] for entry in body["exports"]
                    for step in entry["plan"]["steps"] if step["activity"]["name"] == "Bytes")
    doc = json.loads(extent.read_text())
    seed(doc)["bytes"] = seed(json.loads(build("Last").read_text()))["bytes"]
    extent.write_text(json.dumps(doc))
    cli("run-columns", extent, 0, error="fresh typed append loop")
    doc["schema"] = "give.entries.v1"
    extent.write_text(json.dumps(doc))
    cli("run-columns", extent, 1, error="schema")
    print("PASS column controls: checked demand, nested visits, serial failures, typed buffers and refusals")


def immutable(folder):
    from hashlib import sha256

    collections = ROOT / "examples/collections"
    source = collections / "growth/ParcelDesk.gv"
    old, imports = [], []
    for name, filename in (("Give.Stacks", "Stack.gv"), ("Give.Sequences", "Sequences.gv")):
        lib = collections / filename
        module = folder / (name + ".json")
        module.write_bytes(cli("pack", name, lib).encode())
        old.append(lib)
        imports.extend(["--module", module, sha256(module.read_bytes()).hexdigest()])
    direct = package(folder, "ParcelDesk.main", source, *old)
    pinned = cli("package", *imports, "--entry", "ParcelDesk.main", source)
    assert direct.read_text() == pinned
    cases = json.loads(Path(str(source) + ".tests.json").read_text())["cases"]
    for case in cases:
        for mode in ("--interpret", "--immutable"):
            actual = cli("run-columns", mode, direct, case["input"], error=case.get("failure"))
            assert actual == case.get("failure", case.get("value")) + "\n", case

    # Replacing one cell keeps both aliases. Whole completion observes
    # the sibling field even when plain projection would skip it.
    sample = folder / "Branched.gv"
    sample.write_text("""
        namespace Bench;
        private record Item { int label; int spare; }
        public int Tick(int n) {
            var original=Append(int[](),n);
            var other=ReplaceAt(original,0,5);
            return original[0]*10+other[0];
        }
        private Item Make(int n){return Item(42,1/n);}
        public int Project(int n){return Make(n).label;}
        public serial int Strict(int n){return Make(n).label;}
        public int Find(int n){return Append(int[](),17)[n];}
        """)
    for name, arg, expected in (("Tick", 11, 115), ("Tick", MAX, "Overflow"),
                                ("Project", 0, 42), ("Strict", 0, "DivisionByZero"),
                                ("Find", 0, 17), ("Find", 1, "Bounds")):
        path = package(folder, "Bench." + name, sample)
        for mode in ("--immutable", "--interpret"):
            result = cli("run-columns", mode, path, arg, error=expected if isinstance(expected, str) else None)
            assert result == f"{expected}\n"

    # Eligibility checks must precede invocation. No silent fallback.
    external = folder / "Lookup.gv"
    external.write_text("namespace Lookup;read int Key(int i);public int Run(int n){return Key(n);}")
    cli("run-columns", "--immutable", package(folder, "Lookup.Run", external), 1, error="host requirements")
    cli("run-columns", "--immutable", direct, error="Expected 1 integer arguments")
    words = package(folder, "Sets.Sample", SETS, BITS)
    for row in ((1, 1), (4, 0), (712, 63)):
        assert cli("run-columns", "--immutable", words, *row) == cli("run-columns", "--interpret", words, *row)
    mixed = folder / "Mixed.gv"
    mixed.write_text("namespace Mixed; public ulong Next(ulong n, byte b){return n+(ulong)b;}"
                     "public string Reject(int n){return FormatInt(n);}")
    integer = package(folder, "Mixed.Next", mixed)
    for mode in ("--immutable", "--interpret"):
        assert cli("run-columns", mode, integer, 2**64-256, 255) == f"{2**64-1}\n"
        cli("run-columns", mode, integer, 2**64-255, 255, error="Overflow")
        cli("run-columns", mode, integer, -1, 0, error="decimal ulong")
        cli("run-columns", mode, integer, 0, 256, error="decimal byte")
        cli("run-columns", mode, package(folder, "Mixed.Reject", mixed), 1, error="expected integer inputs")
    print("PASS compiled immutable columns, saved parcel cases, pinned and editable sources, faults and refusals")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give columns ") as tmp:
        bitsets(Path(tmp))
        controls(Path(tmp))
        immutable(Path(tmp))
