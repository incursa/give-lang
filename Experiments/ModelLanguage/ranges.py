# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent text-range wire fixture and offline GML conversion checks."""
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

from columns import HEADER as COLUMN_HEADER, LINKED as COLUMN_LINKED, binary as column_binary, require
from lines import convert

HERE = Path(__file__).resolve().parent
HEADER = b"give.model.0 checked.ranges.1\n"
SITE = bytes([101, 3, 3, 1, 2, 3])


def binary():
    # Profile 16, five empty tables, one public function. Three inputs,
    # one pure instruction, result slot four, no completion roots.
    return (b"GML\0\x10" + bytes(5) + b"\x01\x0cRanges.Slice" +
            bytes([1, 3, 3, 0, 0, 3, 1]) + SITE + bytes([4, 0]))


def roundtrip(folder, listing, expected=None):
    raw = convert(folder, "gasm", listing, "gmb", "ranges")
    if expected is not None:
        require(raw == expected, "Independent compact encoding differs")
    data = convert(folder, "gmb", raw, "json", "ranges")
    require(convert(folder, "json", data, "gmb", "ranges") == raw, "Changed compact encoding")
    require(convert(folder, "json", data, "gasm", "ranges") == listing, "Changed canonical listing")
    require(convert(folder, "gasm", listing, "json", "ranges") == data, "Changed JSON bytes")
    doc = json.loads(data)
    require(doc["schema"] == "give.entries.v16", "Expected ranges profile")
    return doc


ORDINARY = b"""give.model.0 checked.owned.1

private Guest.CodePointRange(%1: text, %2: i32, %3: i32) -> text
  result %1
end

export Guest.Read(%1: text, %2: i32, %3: i32) -> text
  %4: text = call Guest.CodePointRange(%1, %2, %3)
  result %4
end
"""
DORMANT = HEADER + b"""
export Probe.Skip(%1: text) -> text
  %2: i32 = const 0
  %3: i32 = const -1
  %4: text = scalar.range(%1, %3, %2) when (+%2) after (%3)
  %5: text = select(%2, %4, %1)
  result %5
end
"""
MIXED = HEADER + b"""
export Probe.Read(%1: bytes, %2: text) -> text
  %3: i32 = column.count.text(%1)
  %4: bytes = column.append.text(%1, %2)
  %5: bytes = column.set.text(%4, %3, %2)
  %6: text = column.get.text(%5, %3)
  %7: i32 = const 0
  %8: i32 = scalar.count(%6)
  %9: text = scalar.range(%6, %7, %8)
  result %9
end
"""
ITERATION = HEADER + b"""type t0 = "iteration.text"

private Probe.Advance(%1: text, %2: i32) -> t0
  %3: i32 = const 0
  %4: bool = truth(%3)
  %5: text = scalar.range(%1, %3, %2)
  %6: t0 = iteration.result(%4, %5)
  result %6
end

export Probe.Apply(%1: i32, %2: text) -> text
  %3: text = iterate.count Probe.Advance pure(%1, %2)
  result %3
end
"""
LINKED = HEADER + b"""
part Probe.Fold
  main(%1: text) -> text
    %2: i32 = const 1
    %3: text = fold.count Cut(%2, %1)
    result %3
  end
  step Cut(%1: text, %2: i32) -> text
    %3: i32 = scalar.count(%1)
    %4: text = scalar.range(%1, %2, %3)
    result %4
  end
end
route Probe.Run(Probe.Fold)

export Probe.Read(%1: text) -> text
  %2: text = use Probe.Run(%1)
  result %2
end
"""


def bodies(doc):
    return [body["schema"] for body in doc["bodies"]]


def controls(folder, listing):
    ordinary = json.loads(convert(folder, "gasm", ORDINARY, "json", "owned"))
    require(ordinary["schema"] == "give.entries.v1" and bodies(ordinary) == ["monad.computation.v1"] * 2,
            "A named call was mistaken for a range")
    primary = roundtrip(folder, listing, binary())
    require(bodies(primary) == ["monad.computation.v7"], "Range body label")
    op = primary["bodies"][0]["exports"][0]["plan"]["steps"][-1]["activity"]
    require((op["name"], op["form"], op["effect"], op["type"], op["inputs"]) ==
            ("CodePointRange", "apply", "pure", "text", [1, 2, 3]), "Wrong range instruction")
    previous = (HERE / "examples/Columns.gasm").read_bytes()
    require(convert(folder, "gasm", previous, "gmb", "columns") == column_binary(), "Profile 15 changed")
    combo = roundtrip(folder, HEADER + previous[len(COLUMN_HEADER):] + listing[len(HEADER):])
    require(bodies(combo) == ["monad.computation.v6", "monad.computation.v7"], "Mixed body labels")
    require(bodies(roundtrip(folder, MIXED)) == ["monad.computation.v7"], "Mixed operation precedence")
    # A range in an entry leaves unrelated embedded scalar labels alone.
    split = roundtrip(folder, HEADER + COLUMN_LINKED[len(COLUMN_HEADER):] + listing[len(HEADER):])
    require(split["library"]["schema"] == "give.composition.v11" and
            split["library"]["parts"][0]["plan"]["schema"] == "give.scalar.v17", "Upgraded sibling")
    dormant = roundtrip(folder, DORMANT)
    # Bit 7 marks obligations. Flags 3 encode a guard +%2 followed by after %3.
    obligation = bytes([229, 3, 3, 1, 3, 2, 3, 1, 4, 1, 3])
    require(obligation in convert(folder, "gasm", DORMANT, "gmb", "ranges"), "Guard encoding")
    site = dormant["bodies"][0]["exports"][0]["plan"]["steps"][3]["activity"]
    require(site["guards"] == [2] and site["after"] == [3], "Lost obligations")
    step = roundtrip(folder, ITERATION)
    require(bodies(step) == ["monad.computation.v7", "monad.computation.v1"], "Step labels")
    linked = roundtrip(folder, LINKED)
    part = linked["library"]["parts"][0]["plan"]
    require(linked["library"]["schema"] == "give.composition.v12" and part["schema"] == "give.scalar.v18"
            and part["body"]["schema"] == "monad.computation.v7" and bodies(linked) == ["monad.computation.v1"],
            "Linked range labels")
    return primary, linked


def mutations(listing, primary, linked, prior_json):
    raw = binary()
    data = json.dumps(primary).encode()
    for ext, original, downgraded in [
            ("gasm", listing, listing.replace(HEADER, COLUMN_HEADER)),
            ("gmb", raw, raw[:4] + b"\x0f" + raw[5:]),
            ("json", data, data.replace(b"give.entries.v16", b"give.entries.v15"))]:
        require(downgraded != original, "Missed downgrade")
        yield ext, original, "columns"
        yield ext, downgraded, "columns"
        yield ext, downgraded, "ranges"

    yield "gasm", ORDINARY.replace(b"checked.owned.1", b"checked.ranges.1"), "ranges"
    # Merely relabelling a column-only document does not supply a range.
    yield "json", prior_json.replace(b"give.entries.v15", b"give.entries.v16"), "ranges"
    prior = column_binary()
    yield "gmb", prior[:4] + b"\x10" + prior[5:], "ranges"
    yield "gasm", (HERE / "examples/Columns.gasm").read_bytes().replace(COLUMN_HEADER, HEADER), "ranges"
    for new, old in [(b"give.composition.v12", b"give.composition.v11"),
                     (b"give.scalar.v18", b"give.scalar.v17"),
                     (b"monad.computation.v7", b"monad.computation.v6")]:
        nested = json.dumps(linked).encode()
        require(new in nested, "Missing linked label")
        yield "json", nested.replace(new, old), "ranges"
    yield "json", data.replace(b"monad.computation.v7", b"monad.computation.v6"), "ranges"
    yield "json", data.replace(b'"pure"', b'"read"'), "ranges"
    yield "json", data.replace(b'CodePointRange', b'CodePointRange.text'), "ranges"
    for bad in (b"scalar.range.i32", b"scalar.Range", b"CodePointRange", b"scalar.at"):
        yield "gasm", listing.replace(b"scalar.range", bad), "ranges"
    yield "gasm", DORMANT.replace(b"range(%1, %3, %2)", b"range(%1, %3, %1)"), "ranges"
    yield "gasm", MIXED.replace(b"column.get.text", b"column.get.i32"), "ranges"
    yield "gasm", ITERATION.replace(b"range(%1, %3, %2)", b"range(%1, %3, %4)"), "ranges"
    yield "gasm", LINKED.replace(b"range(%1, %2, %3)", b"range(%1, %2)"), "ranges"
    require(raw.count(SITE) == 1, "Missing range instruction")
    for bad in ([102, 3, 3, 1, 2, 3], [101, 0, 3, 1, 2, 3], [101, 3, 2, 1, 2],
                [101, 3, 3, 2, 1, 3], [101, 3, 3, 1, 2, 4], [101, 3, 131, 0, 1, 2, 3],
                [229, 3, 3, 1, 2, 3, 0]):
        yield "gmb", raw.replace(SITE, bytes(bad)), "ranges"
    yield "gmb", raw[:-1], "ranges"
    yield "gmb", raw + b"\0", "ranges"


def check(folder):
    feed = folder / "offline"
    feed.mkdir()
    subprocess.run(["dotnet", "build", HERE / "Tool", "-c", "Release", "-m:2", "-nr:false", "-v:q",
                    "-p:NuGetAudit=false", "--source", feed], check=True, timeout=180)
    listing = (HERE / "examples/Ranges.gasm").read_bytes()
    primary, linked = controls(folder, listing)
    rejected = 0
    prior = convert(folder, "gmb", column_binary(), "json", "columns")
    for ext, data, profile in mutations(listing, primary, linked, prior):
        convert(folder, ext, data, "gmb" if ext == "json" else "json", profile, reject=True)
        rejected += 1
    print(f"PASS Ranges, independent bytes, mixed columns, guarded, private and linked steps, {rejected} rejections")


if __name__ == "__main__":
    if sys.argv[1:] == ["--compact"]:
        sys.stdout.buffer.write(binary())
    elif not sys.argv[1:]:
        with TemporaryDirectory() as tmp:
            check(Path(tmp))
    else:
        sys.exit("Usage: ranges.py [--compact]")
