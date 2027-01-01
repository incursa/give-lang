# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent profile 17 bytes and offline conversion checks for retained lengths."""
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

import ranges
from columns import require
from lines import HOST, convert

HERE = Path(__file__).resolve().parent
HEADER = b"give.model.0 checked.lengths.1\n"
READY = bytes([104, 0, 1, 5])
APPEND = bytes([102 | 128, 0, 2, 1, 2, 2, 1, 6])  # after %6
REPLACE = bytes([103, 0, 2, 7, 3])


def binary():
    # Pair is the first local record, after fourteen primitive types.
    # Four empty tables, then one export with three i32 inputs and five steps.
    return (b"GML\0\x11\x01\x07Lengths\x04Pair\x02\x03key\0\x05value\0" + bytes(4) +
            b"\x01\x0cLengths.Edit" + bytes([1, 3, 0, 0, 0, 0, 5]) +
            bytes([22, 0, 2, 2, 3, 60, 14, 2, 1, 4]) + READY + APPEND + REPLACE + bytes([8, 0]))


DORMANT = HEADER + b"""
export Probe.Skip(%1: i32) -> i32
  %2: i32 = const 0
  %3: i32 = const -1
  %4: i32 = count.replace(%1, %3) when (+%2) after (%3)
  %5: i32 = select(%2, %4, %1)
  result %5
end
"""

ITERATION = HEADER + b"""type t0 = "iteration.int"

private Probe.Advance(%1: i32, %2: i32) -> t0
  %3: i32 = const 0
  %4: bool = truth(%3)
  %5: i32 = count.append(%1, %2)
  %6: t0 = iteration.result(%4, %5)
  result %6
end

export Probe.Apply(%1: i32, %2: i32) -> i32
  %3: i32 = iterate.count Probe.Advance pure(%1, %2)
  result %3
end
"""

LINKED = HEADER + b"""
part Probe.Fold
  main(%1: i32) -> i32
    %2: i32 = const 1
    %3: i32 = fold.count Step(%2, %1)
    result %3
  end
  step Step(%1: i32, %2: i32) -> i32
    %3: i32 = count.replace(%1, %2)
    result %3
  end
end
route Probe.Run(Probe.Fold)

export Probe.Read(%1: i32) -> i32
  %2: i32 = use Probe.Run(%1)
  result %2
end
"""

# A real scalar record input is legal here. RecordReady on it is not.
SCALAR = HEADER + b"""type t0 = "record.Pair.left.int.right.int"

part Probe.Make
  main(%1: i32) -> t0
    %2: t0 = publish.record(%1, %1)
    result %2
  end
end

part Probe.Read
  main(%1: t0) -> i32
    %2: i32 = field 0(%1)
    %3: i32 = count.replace(%2, %2)
    result %3
  end
end
route Probe.Run(Probe.Make, Probe.Read)

export Probe.Use(%1: i32) -> i32
  %2: i32 = use Probe.Run(%1)
  result %2
end
"""

READY_ONLY = HEADER + b"""record Probe.Pair(left: i32, right: i32)

export Probe.Ready(%1: i32) -> i32
  %2: Probe.Pair = make(%1, %1)
  %3: i32 = record.ready(%2)
  result %3
end
"""


def roundtrip(folder, listing, expected=None):
    raw = convert(folder, "gasm", listing, "gmb", "lengths")
    if expected is not None:
        require(raw == expected, "Independent compact bytes differ")
    data = convert(folder, "gmb", raw, "json", "lengths")
    require(convert(folder, "json", data, "gmb", "lengths") == raw, "Compact encoding changed")
    require(convert(folder, "json", data, "gasm", "lengths") == listing, "Listing changed")
    require(convert(folder, "gasm", listing, "json", "lengths") == data, "Package changed")
    doc = json.loads(data)
    require(doc["schema"] == "give.entries.v17", "Length profile missing")
    return doc


def controls(folder, listing):
    doc = roundtrip(folder, listing, binary())
    require(ranges.bodies(doc) == ["monad.computation.v8"], "Wrong length body")
    steps = doc["bodies"][0]["exports"][0]["plan"]["steps"]
    actual = [s["activity"] for s in steps[-3:]]
    require([(a["name"], a["inputs"], a["after"]) for a in actual] ==
            [("RecordReady", [5], []), ("CountAppend", [1, 2], [6]), ("CountReplace", [7, 3], [])] and
            all((a["form"], a["effect"], a["type"]) == ("apply", "pure", "int") for a in actual),
            "Length operations or operand order changed")
    require(ranges.bodies(roundtrip(folder, READY_ONLY)) == ["monad.computation.v8"], "Ready alone")
    dormant = roundtrip(folder, DORMANT)
    site = dormant["bodies"][0]["exports"][0]["plan"]["steps"][3]["activity"]
    require(site["guards"] == [2] and site["after"] == [3], "Lost dormant obligations")
    require(ranges.bodies(roundtrip(folder, ITERATION)) == ["monad.computation.v8", "monad.computation.v1"],
            "Private iteration step did not select its own schema")
    linked = roundtrip(folder, LINKED)
    part = linked["library"]["parts"][0]["plan"]
    require(linked["library"]["schema"] == "give.composition.v13" and part["schema"] == "give.scalar.v19"
            and part["body"]["schema"] == "monad.computation.v8" and ranges.bodies(linked) == ["monad.computation.v1"],
            "Linked step labels")
    roundtrip(folder, SCALAR)
    previous = (HERE / "examples/Ranges.gasm").read_bytes()
    require(convert(folder, "gasm", previous, "gmb", "ranges") == ranges.binary(), "Profile 16 changed")
    mixed = roundtrip(folder, HEADER + ranges.MIXED[len(ranges.HEADER):] + DORMANT[len(HEADER):])
    require(ranges.bodies(mixed) == ["monad.computation.v7", "monad.computation.v8"], "Mixed profiles")
    sibling = roundtrip(folder, HEADER + ranges.LINKED[len(ranges.HEADER):] + DORMANT[len(HEADER):])
    require(sibling["library"]["schema"] == "give.composition.v12" and
            sibling["library"]["parts"][0]["plan"]["schema"] == "give.scalar.v18", "Upgraded sibling")
    combined = change(HEADER + ranges.MIXED[len(ranges.HEADER):], b"  result %9",
                      b"  %10: i32 = count.replace(%8, %7)\n  %11: text = copy(%9) after (%10)\n  result %11")
    require(ranges.bodies(roundtrip(folder, combined)) == ["monad.computation.v8"], "Mixed operations")
    for name in (b"CountAppend", b"CountReplace", b"RecordReady"):
        ordinary = ranges.ORDINARY.replace(b"CodePointRange", name)
        old = json.loads(convert(folder, "gasm", ordinary, "json", "owned"))
        require(old["schema"] == "give.entries.v1", "Ordinary call activated length profile")
    return doc, linked, previous


def change(data, before, after):
    require(before in data and before != after, "Invalid mutation")
    return data.replace(before, after)


def mutations(folder, listing, doc, linked, previous):
    raw = binary()
    data = json.dumps(doc).encode()
    prior = convert(folder, "gmb", ranges.binary(), "json", "ranges")
    for ext, new, old, high, low in [
            ("gasm", listing, previous, HEADER, ranges.HEADER),
            ("gmb", raw, ranges.binary(), b"GML\0\x11", b"GML\0\x10"),
            ("json", data, prior, b"give.entries.v17", b"give.entries.v16")]:
        yield ext, new, "ranges"
        yield ext, change(new, high, low), "ranges"
        yield ext, change(new, high, low), "lengths"
        yield ext, change(old, low, high), "lengths"
    nested = json.dumps(linked).encode()
    for new, old in [(b"give.composition.v13", b"give.composition.v12"),
                     (b"give.scalar.v19", b"give.scalar.v18"),
                     (b"monad.computation.v8", b"monad.computation.v7")]:
        yield "json", change(nested, new, old), "lengths"
    yield "json", change(data, b"monad.computation.v8", b"monad.computation.v7"), "lengths"
    yield "json", change(data, b'"pure"', b'"read"'), "lengths"
    yield "json", change(data, b"CountReplace", b"CountReplace.int"), "lengths"
    for source, before, after in [
            (listing, b"record.ready(%5)", b"record.ready(%4)"),
            (listing, b"record.ready(%5)", b"record.ready(%5, %5)"),
            (listing, b"count.append(%1, %2)", b"count.append(%5, %2)"),
            (listing, b"count.replace(%7, %3)", b"count.replace(%7)"),
            (listing, b"count.replace", b"CountReplace"),
            (listing, b"count.append", b"count.append.i32"),
            (DORMANT, b"count.replace(%1, %3)", b"count.replace(%1)"),
            (ITERATION, b"count.append(%1, %2)", b"count.append(%1, %4)"),
            (LINKED, b"count.replace(%1, %2)", b"count.replace(%1)"),
            (SCALAR, b"field 0(%1)", b"record.ready(%1)")]:
        yield "gasm", change(source, before, after), "lengths"
    for site, bad in [(READY, [104, 0, 1, 4]), (READY, [104, 0, 2, 5, 5]),
                      (APPEND, [102, 0, 1, 1]), (APPEND, [230, 0, 2, 1, 2, 0]),
                      (APPEND, [230, 0, 2, 1, 2, 2, 1, 7]),
                      (REPLACE, [105, 0, 2, 7, 3]), (REPLACE, [103, 0, 2, 7, 8]),
                      (REPLACE, [103, 0, 130, 0, 7, 3])]:
        yield "gmb", change(raw, site, bytes(bad)), "lengths"
    yield "gmb", raw[:-1], "lengths"
    yield "gmb", raw + b"\0", "lengths"


def execute(folder, listing):
    # Demand the same field explicitly at construction in the second export.
    strict = change(change(listing, b"Lengths.Edit", b"Lengths.Strict"),
                    b"make(%1, %4)", b"make(%1, %4) after (%4)")
    program = listing + strict[strict.index(b"\nexport"):] + DORMANT[len(HEADER):] + b"""
export Probe.Replace(%1: i32, %2: i32) -> i32
  %3: i32 = count.replace(%1, %2)
  result %3
end
"""
    model = folder / "test.json"
    compact = convert(folder, "gasm", program, "gmb", "lengths")
    model.write_bytes(convert(folder, "gmb", compact, "json", "lengths"))
    cases = [
        ("Lengths.Edit", [2, 3, 0], "3", None),
        ("Lengths.Strict", [2, 3, 0], None, "DivisionByZero"),
        ("Lengths.Strict", [3, 3, 0], None, "DivisionByZero"),
        ("Lengths.Edit", [0, 1, 0], "1", None),
        ("Lengths.Edit", [1048531, 1048532, 1048531], "1048532", None),
        ("Lengths.Edit", [0, 1048533, 0], None, "InvalidValue"),
        ("Lengths.Edit", [3, 3, -1], None, "InvalidValue"),
        ("Lengths.Edit", [-1, 1, 0], None, "InvalidValue"),
        ("Lengths.Edit", [2, 3, 3], None, "Bounds"),
        ("Probe.Replace", [-1, -1], None, "InvalidValue"),
        ("Probe.Replace", [1048533, 0], None, "InvalidValue"),
        ("Probe.Replace", [0, 0], None, "Bounds"),
        ("Probe.Replace", [1, -1], None, "Bounds"),
        ("Probe.Skip", [6], "6", None),
    ]
    requests = "".join(json.dumps(dict(id=str(i), entry=name, args=list(map(str, args)))) + "\n"
                       for i, (name, args, _, _) in enumerate(cases))
    expected = [dict(id=str(i), value=value, failure=error, calls=[], publication=None)
                for i, (_, _, value, error) in enumerate(cases)]
    for flags in ([], ["--checked"]):
        result = subprocess.run(["dotnet", HOST, "--serve", model, *flags], input=requests.encode(),
                                capture_output=True, check=True, timeout=30)
        rows = [json.loads(line) for line in result.stdout.splitlines()]
        require(rows == expected, (flags, rows))
    return len(cases)


def check(folder):
    feed = folder / "offline"
    feed.mkdir()
    for project in (HERE / "Tool", HERE.parent / "RequestHost"):
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-m:2", "-nr:false", "-v:q",
                        "-p:NuGetAudit=false", "--source", feed], check=True, timeout=180)
    listing = (HERE / "examples/Lengths.gasm").read_bytes()
    calls = execute(folder, listing)
    docs = controls(folder, listing)
    rejected = 0
    for ext, data, profile in mutations(folder, listing, *docs):
        convert(folder, ext, data, "gmb" if ext == "json" else "json", profile, reject=True)
        rejected += 1
    print(f"PASS Lengths, independent bytes, profile selection, private and linked steps, {calls} cases in both modes, {rejected} rejections")


if __name__ == "__main__":
    if sys.argv[1:] == ["--compact"]:
        sys.stdout.buffer.write(binary())
    elif not sys.argv[1:]:
        with TemporaryDirectory() as tmp:
            check(Path(tmp))
    else:
        sys.exit("Usage: lengths.py [--compact]")
