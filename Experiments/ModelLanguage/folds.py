# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent compact folds producer (--compact) and offline conversion checks."""
from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

from columns import require
from lengths import ITERATION, LINKED
from lines import HOST, convert

HERE = Path(__file__).resolve().parent
HEADER = b"give.model.0 checked.folds.1\n"
STEP = b"\x0eTotals.Advance"


def binary():
    # One record (code 14), four empty tables, three definitions.
    header = (b"GML\0\x12\x01\x06Totals\x04Pair\x02\x03sum\0\x06visits\0" +
              bytes(4) + b"\x03")
    advance = STEP + bytes([0, 2, 14, 0, 14, 6,
                            61, 0, 0, 1, 1, 61, 0, 1, 1, 1,  # field sum, visits
                            5, 0, 2, 3, 2, 0, 0, 2, 5, 0, 2, 4, 6,
                            60, 14, 2, 5, 7, 8, 0])

    def export(name, source, opcode):
        return (bytes([len(name)]) + name + bytes([1, 2, source, 0, 0, 4,
                0, 0, 0, 60, 14, 2, 2, 3, opcode, 14]) + STEP +
                bytes([2, 1, 4, 61, 0, 0, 1, 5, 6, 0]))

    return header + advance + export(b"Totals.Bytes", 4, 64) + export(b"Totals.Count", 0, 63)


# Keep a qualified step key in a private body behind a false guard.
DORMANT = HEADER + b"""
private Sample.Add(%1: i32, %2: i32) -> i32
  %3: i32 = add.checked(%1, %2)
  result %3
end

private Sample.Hidden(%1: i32) -> i32
  %2: i32 = const 0
  %3: i32 = fold.count Sample.Add(%1, %2) when (+%2)
  %4: i32 = select(%2, %3, %1)
  result %4
end

export Sample.Read(%1: i32) -> i32
  %2: i32 = call Sample.Hidden(%1)
  result %2
end
"""


def row(n, port="i32"):
    fields = ", ".join(f"f{i}: {port}" for i in range(n))
    values = ", ".join(["%2"] * n)
    return HEADER + f"""record Unit.Row({fields})

private Unit.Keep(%1: Unit.Row, %2: i32) -> Unit.Row
  result %1
end

export Unit.Read(%1: i32, %2: {port}) -> {port}
  %3: Unit.Row = make({values})
  %4: Unit.Row = fold.count Unit.Keep(%1, %3)
  %5: {port} = field f0(%4)
  result %5
end
""".encode()


def roundtrip(folder, listing, expected=None):
    raw = convert(folder, "gasm", listing, "gmb", "folds")
    if expected is not None:
        require(raw == expected, "Independent compact encoding differs")
    data = convert(folder, "gmb", raw, "json", "folds")
    require(json.loads(data)["schema"] == "give.entries.v18", "Wrong entry schema")
    require(convert(folder, "json", data, "gmb", "folds") == raw, "Compact round trip")
    require(convert(folder, "json", data, "gasm", "folds") == listing, "Text round trip")
    return data


def execute(folder, data, cases):
    model = folder / "test.json"
    model.write_bytes(data)
    frames = ""
    for i, (entry, args, _, _) in enumerate(cases):
        inputs = [str(a) if isinstance(a, int) else a for a in args]
        frames += json.dumps(dict(id=str(i), entry=entry, args=inputs)) + "\n"
    expected = [dict(id=str(i), value=value, failure=error, calls=[], publication=None)
                for i, (_, _, value, error) in enumerate(cases)]
    # Folds enforce their own bound even when ordinary iteration is disabled.
    for flags in ([], ["--checked"]):
        out = subprocess.check_output(["dotnet", HOST, "--serve", model, "--iteration-limit", "0", *flags],
                                      input=frames.encode(), timeout=30)
        rows = [json.loads(line) for line in out.splitlines()]
        require(rows == expected, (flags, rows, expected))


def older(folder):
    # Original scalar fold in a linked part and one whose step uses count.replace.
    for profile, listing, digest in [
            ("linked", (HERE / "examples/Quota.gasm").read_bytes(),
             "eb7d89bb2832de61eb8531960b3e8c7b0b5e38e0bfec3c31b661086bdcd1ee7f"),
            ("lengths", LINKED,
             "6d373170c0b491d4f181cebe3406a6f405da5661c287ca059677768ebc3ff586")]:
        raw = convert(folder, "gasm", listing, "gmb", profile)
        require(sha256(raw).hexdigest() == digest, profile)
        data = convert(folder, "gmb", raw, "json", profile)
        require(convert(folder, "json", data, "gmb", profile) == raw, profile)
        convert(folder, "gmb", b"GML\0\x12" + raw[5:], "json", "folds", reject=True)
        convert(folder, "json", data, "gmb", "folds", reject=True)
        convert(folder, "json", data.replace(json.loads(data)["schema"].encode(), b"give.entries.v18"),
                "gmb", "folds", reject=True)


def mutations(listing, data):
    yield "gasm", row(65), "folds"
    yield "gasm", HEADER + b"""
private Unit.Keep(%1: lines, %2: i32) -> lines
  result %1
end

export Unit.Read(%1: i32, %2: lines) -> lines
  %3: lines = fold.count Unit.Keep(%1, %2)
  result %3
end
""", "folds"
    yield "gasm", listing.replace(HEADER, b"give.model.0 checked.lengths.1\n"), "lengths"
    yield "gmb", b"GML\0\x11" + binary()[5:], "lengths"
    yield "json", data, "lengths"
    yield "json", data.replace(b"give.entries.v18", b"give.entries.v17"), "lengths"
    yield "gmb", binary().replace(b"\x40\x0e" + STEP, b"\x3f\x0e" + STEP), "folds"
    yield "gmb", binary()[:-1], "folds"
    for target in (b"Add", b"Sample.Absent", b"Sample.Read", b"Sample..Add"):
        yield "gasm", DORMANT.replace(b"fold.count Sample.Add", b"fold.count " + target), "folds"
    yield "gasm", listing.replace(b"fold.bytes", b"fold.count"), "folds"
    yield "gasm", listing.replace(b"Totals.Advance(%1, %4)", b"Totals.Advance(%1, %2)"), "folds"
    nested = DORMANT.replace(b"add.checked(%1, %2)", b"fold.count Sample.More(%1, %2)")
    yield "gasm", nested + b"""
private Sample.More(%1: i32, %2: i32) -> i32
  %3: i32 = add.checked(%1, %2)
  result %3
end
""", "folds"
    linked = LINKED.replace(b"checked.lengths.1", b"checked.folds.1")
    hidden = DORMANT.replace(b"add.checked(%1, %2)", b"use Probe.Run(%1)")
    yield "gasm", linked + hidden[len(HEADER):], "folds"
    loop = ITERATION.replace(b"checked.lengths.1", b"checked.folds.1")
    indirect = DORMANT.replace(b"add.checked(%1, %2)", b"call Probe.Apply(%1)")
    yield "gasm", loop + indirect[len(HEADER):], "folds"
    yield "gasm", DORMANT.replace(HEADER, HEADER + b"import host.Hook(i32, i32) -> i32 pure\n").replace(
        b"add.checked", b"invoke host.Hook"), "folds"


def check(folder):
    feed = folder / "offline"
    feed.mkdir()
    for project in (HERE / "Tool", HERE.parent / "RequestHost"):
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-m:2", "-nr:false", "-v:q",
                        "-p:NuGetAudit=false", "--source", feed], check=True, timeout=180)
    older(folder)
    listing = (HERE / "examples/Folds.gasm").read_bytes()
    data = roundtrip(folder, listing, binary())
    doc = json.loads(data)
    names = [step["activity"]["name"] for body in doc["bodies"] for export in body["exports"]
             for step in export["plan"]["steps"] if step["activity"]["name"].startswith("Fold")]
    require(names == ["FoldBytes.Totals.Advance", "Fold.Totals.Advance"], "Qualified targets changed")
    require(all(body["schema"] == "monad.computation.v1" for body in doc["bodies"]), "Body schema changed")
    oversized = b64encode(bytes(65537)).decode()
    execute(folder, data, [
        ("Totals.Count", [0, 9], "9", None),
        ("Totals.Count", [4, 9], "15", None),
        ("Totals.Count", [-1, 0], None, "Bounds"),
        ("Totals.Count", [65537, 0], None, "Bounds"),
        # Overflow at index 1 witnesses admission at the bound without a long run.
        ("Totals.Count", [65536, 2147483647], None, "Overflow"),
        ("Totals.Bytes", ["", -2], "-2", None),
        ("Totals.Bytes", [oversized, 0], None, "Bounds"),
        ("Totals.Bytes", [b64encode(bytes([0, 128, 255])).decode(), -2], "381", None),
    ])
    # Even an unprojected state field must succeed at every step.
    strict = listing.replace(b"const 0", b"const 2147483647")
    execute(folder, roundtrip(folder, strict), [
        ("Totals.Count", [0, 9], "9", None), ("Totals.Count", [1, 9], None, "Overflow")])
    # Validate the source first. Even an empty valid source demands the entire seed.
    failed = listing.replace(b"%3: i32 = const 0", b"%3: i32 = div.checked(%2, %2)")
    execute(folder, roundtrip(folder, failed), [
        ("Totals.Count", [0, 0], None, "DivisionByZero"),
        ("Totals.Count", [-1, 0], None, "Bounds"),
        ("Totals.Bytes", ["", 0], None, "DivisionByZero"),
        ("Totals.Bytes", [oversized, 0], None, "Bounds")])
    execute(folder, roundtrip(folder, row(64)), [("Unit.Read", [2, 7], "7", None)])
    lines = ["", "a\nb", "💡"]
    execute(folder, roundtrip(folder, row(1, "lines")), [("Unit.Read", [1, lines], lines, None)])
    execute(folder, roundtrip(folder, DORMANT), [("Sample.Read", [-1], "-1", None)])
    active = DORMANT.replace(b"const 0", b"const 1")
    execute(folder, roundtrip(folder, active), [
        ("Sample.Read", [4], "7", None), ("Sample.Read", [-1], None, "Bounds")])
    # Scalar step keys can still begin with a digit in a mixed package.
    mixed = LINKED.replace(b"checked.lengths.1", b"checked.folds.1").replace(b"Step", b"1Step")
    mixed += DORMANT[len(HEADER):]
    combined = roundtrip(folder, mixed)
    require(json.loads(combined)["library"]["schema"] == "give.composition.v13", "Linked schema changed")
    execute(folder, combined, [
        ("Probe.Read", [1], "1", None), ("Sample.Read", [65537], "65537", None)])
    rejected = 0
    for ext, bad, profile in mutations(listing, data):
        convert(folder, ext, bad, "gmb" if ext == "json" else "json", profile, reject=True)
        rejected += 1
    print(f"PASS folds, independent compact bytes, both runners, two legacy pins, {rejected + 6} rejections")


if __name__ == "__main__":
    if sys.argv[1:] == ["--compact"]:
        sys.stdout.buffer.write(binary())
    elif not sys.argv[1:]:
        with TemporaryDirectory() as tmp:
            check(Path(tmp))
    else:
        sys.exit("Usage: folds.py [--compact]")
