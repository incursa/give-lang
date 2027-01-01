# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent GML column producer (--compact) and offline codec checks."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

import lines

HERE = Path(__file__).resolve().parent
HEADER = b"give.model.0 checked.columns.1\n"
PREFIX = b"GML\0\x0f" + bytes(5)  # no records, descriptors, parts, routes or imports
PORTS = "int long bool text bytes lines sbyte byte short ushort uint ulong bit char".split()
LABELS = "i32 i64 bool text bytes lines i8 u8 i16 u16 u32 u64 bit char".split()


def window(port):
    def digest(*fields):
        return sha256("\0".join(("give.frozen.type.v1", *fields)).encode()).digest()
    scalar = digest("owned-tree-le.v1", "scalar", port)
    return b"GIVECOL1" + digest("collection-le.v1", "Array", scalar.hex(), "") + bytes(4)


def binary():
    # Export Edit(i32, i32), result i32. Each column tag is followed by
    # result code, element code, input count and slot IDs. No obligations.
    return (PREFIX + b"\x01\x0cColumns.Edit" + bytes([1, 2, 0, 0, 0, 5, 95, 4, 44])
            + window("int") + bytes([97, 0, 0, 1, 3, 99, 4, 0, 2, 3, 1,
                                      100, 4, 0, 3, 5, 4, 2, 98, 0, 0, 2, 6, 4, 7, 0]))


def convert(folder, source, data, target, profile="columns", reject=False):
    return lines.convert(folder, source, data, target, profile, reject)


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def roundtrip(folder, listing, expected=None):
    raw = convert(folder, "gasm", listing, "gmb")
    if expected is not None:
        require(raw == expected, "Independent compact encoding differs")
    doc = convert(folder, "gmb", raw, "json")
    require(convert(folder, "json", doc, "gmb") == raw, "Compact round trip")
    require(convert(folder, "json", doc, "gasm") == listing, "Listing round trip")
    model = json.loads(doc)
    require(model["schema"] == "give.entries.v15", "Expected columns package")
    return model


def matrix(folder):
    # Independent compact and text constructions, including Count where the
    # element type cannot be derived from the operands or the result.
    definitions = []
    listing = HEADER
    for code, label in enumerate(LABELS):
        for tag, op, result, args in [
                (97, "Count", 0, [4]), (98, "Get", code, [4, 0]),
                (99, "Append", 4, [4, code]), (100, "Set", 4, [4, 0, code])]:
            name = f"Check.P{code:02d}{tag:03d}{op}"
            params = ", ".join(f"%{i}: {LABELS[a]}" for i, a in enumerate(args, 1))
            refs = list(range(1, len(args) + 1))
            operands = ", ".join(f"%{i}" for i in refs)
            slot = len(args) + 1
            listing += (f"\nexport {name}({params}) -> {LABELS[result]}\n"
                        f"  %{slot}: {LABELS[result]} = column.{op.lower()}.{label}({operands})\n"
                        f"  result %{slot}\nend\n").encode()
            body = bytes([1, len(args), *args, result, 1, tag, result, code, len(refs), *refs, slot, 0])
            definitions.append((bytes([len(name)]) + name.encode() + body, f"Column{op}.{PORTS[code]}"))
    compact = PREFIX + bytes([len(definitions)]) + b"".join(d for d, _ in definitions)
    doc = roundtrip(folder, listing, compact)
    require(len(doc["bodies"]) == len(definitions), "Missing column cases")
    for body, (_, operation) in zip(doc["bodies"], definitions):
        step = body["exports"][0]["plan"]["steps"][-1]["activity"]
        require(body["schema"] == "monad.computation.v6" and step["name"] == operation and
                step["form"] == "apply" and step["effect"] == "pure", operation)


GUARDED = HEADER + b"""
export Probe.Guard() -> i32
  %1: i32 = const 0
  %2: bytes = bytes "ff"
  %3: i32 = column.count.text(%2) when (+%1)
  %4: i32 = select(%1, %3, %1)
  result %4
end
"""
LINKED = HEADER + b"""
part Probe.Fold
  main(%1: i32) -> bytes
    %2: bytes = bytes "EMPTY"
    %3: bytes = fold.count Add(%1, %2)
    result %3
  end
  step Add(%1: bytes, %2: i32) -> bytes
    %3: bytes = column.append.i32(%1, %2)
    result %3
  end
end
route Probe.Make(Probe.Fold)

export Probe.Build(%1: i32) -> bytes
  %2: bytes = use Probe.Make(%1)
  result %2
end
""".replace(b"EMPTY", window("int").hex().encode())
RECOVERY = HEADER + b"""
export Probe.Observe(%1: bytes) -> i32
  %2: lines = lines("a", "")
  %3: bytes = column.append.lines(%1, %2)
  %4: i32 = column.count.lines(%3) after (%2)
  %5: i32 = error(%4)
  result %5
end
"""
ITERATION = HEADER + b"""type t0 = "iteration.bytes"

private Probe.Add(%1: bytes, %2: i32) -> t0
  %3: i32 = const 0
  %4: bool = truth(%3)
  %5: bytes = column.append.i32(%1, %2)
  %6: t0 = iteration.result(%4, %5)
  result %6
end

export Probe.Apply(%1: i32, %2: bytes) -> bytes
  %3: bytes = iterate.count Probe.Add pure(%1, %2)
  result %3
end
"""


def controls(folder):
    # Identical magic and digest in a raw Bytes value authorize no new operation.
    plain = (b'\nexport Raw.Only() -> bytes\n  %1: bytes = bytes "'
             + window("int").hex().encode() + b'"\n  result %1\nend\n')
    old = b"give.model.0 checked.bytes.1\n" + plain
    raw = convert(folder, "gasm", old, "gmb", "bytes")
    require(raw[:5] == b"GML\0\r" and window("int") in raw, "Changed Bytes framing")
    convert(folder, "gmb", raw[:4] + b"\x0f" + raw[5:], "json", reject=True)
    previous = (HERE / "examples/Lines.gasm").read_bytes()
    require(convert(folder, "gasm", previous, "gmb", "lines") == lines.binary(), "Changed Lines framing")
    mixed = roundtrip(folder, HEADER + previous.split(b"\n", 1)[1] + GUARDED[len(HEADER):] + plain)
    versions = [b["schema"] for b in mixed["bodies"]]
    require(versions == ["monad.computation.v5"] * 2 + ["monad.computation.v6", "monad.computation.v4"],
            versions)
    guarded = roundtrip(folder, GUARDED)
    require(guarded["bodies"][0]["exports"][0]["plan"]["steps"][2]["activity"]["guards"] == [1],
            "Dropped guard")
    roundtrip(folder, RECOVERY)
    step = roundtrip(folder, ITERATION)
    require([b["schema"] for b in step["bodies"]] == ["monad.computation.v6", "monad.computation.v1"],
            "Private step did not select columns independently")
    linked = roundtrip(folder, LINKED)
    scalar = linked["library"]["parts"][0]["plan"]
    require(linked["library"]["schema"] == "give.composition.v11", "Linked composition label")
    require(scalar["schema"] == "give.scalar.v17" and scalar["body"]["schema"] == "monad.computation.v6"
            and linked["bodies"][0]["schema"] == "monad.computation.v1", "Linked step label")
    return linked


def mutations(listing, doc, linked):
    raw = binary()
    for ext, data, downgrade in [
            ("gasm", listing, listing.replace(b"checked.columns.1", b"checked.lines.1")),
            ("gmb", raw, raw[:4] + b"\x0e" + raw[5:]),
            ("json", doc, doc.replace(b"give.entries.v15", b"give.entries.v14"))]:
        require(downgrade != data, "Missing downgrade target")
        yield ext, data, "lines"
        yield ext, downgrade, "lines"
        yield ext, downgrade, "columns"

    old = lines.binary()
    yield "gmb", old[:4] + b"\x0f" + old[5:], "columns"
    yield "json", doc.replace(b"monad.computation.v6", b"monad.computation.v5"), "columns"
    for new, old in [(b"give.composition.v11", b"give.composition.v10"),
                     (b"give.scalar.v17", b"give.scalar.v16"),
                     (b"monad.computation.v6", b"monad.computation.v4")]:
        yield "json", json.dumps(linked).encode().replace(new, old), "columns"
    wrong_effect = json.loads(doc)
    wrong_effect["bodies"][0]["exports"][0]["plan"]["steps"][-1]["activity"]["effect"] = "read"
    yield "json", json.dumps(wrong_effect).encode(), "columns"
    yield "json", json.dumps(lines.package()).encode().replace(b"give.entries.v14", b"give.entries.v15"), "columns"
    for name in (b"ColumnGet", b"ColumnGet.i32", b"ColumnGet.long", b"ColumnGet.int.more"):
        yield "json", doc.replace(b"ColumnGet.int", name), "columns"
    for replacement in (b"column.get", b"column.get.int", b"column.get.i64", b"column.get.I32",
                        b"column.get.i32.extra", b"column.set.i32", b"column.get.view"):
        yield "gasm", listing.replace(b"column.get.i32", replacement), "columns"
    yield "gasm", RECOVERY.replace(b"append.lines", b"append.text"), "columns"
    yield "gasm", GUARDED.replace(b"count.text(%2)", b"count.text(%1)"), "columns"
    yield "gasm", LINKED.replace(b"append.i32", b"append.u32"), "columns"
    yield "gasm", ITERATION.replace(b"append.i32", b"append.bool"), "columns"
    # Change the compact opcode, result type, element code, varint, arity or index type.
    marker = bytes([98, 0, 0, 2, 6, 4])
    require(raw.count(marker) == 1, "Unexpected Get encoding")
    for replacement in ([101, 0, 0, 2, 6, 4], [98, 1, 0, 2, 6, 4], [98, 0, 1, 2, 6, 4],
                        [98, 0, 14, 2, 6, 4], [98, 0, 128, 0, 2, 6, 4], [98, 0, 0, 1, 6],
                        [98, 0, 0, 2, 6, 3]):
        yield "gmb", raw.replace(marker, bytes(replacement)), "columns"
    yield "gmb", raw[:-5], "columns"
    yield "gmb", raw + b"\0", "columns"


def check(folder):
    feed = folder / "offline"
    feed.mkdir()
    subprocess.run(["dotnet", "build", HERE / "Tool", "-c", "Release", "-m:2", "-nr:false", "-v:q",
                    "-p:NuGetAudit=false", "--source", feed], check=True, timeout=180)
    listing = (HERE / "examples/Columns.gasm").read_bytes()
    doc = roundtrip(folder, listing, binary())
    matrix(folder)
    linked = controls(folder)
    rejected = 0
    for ext, data, profile in mutations(listing, json.dumps(doc).encode(), linked):
        convert(folder, ext, data, "gmb" if ext == "json" else "json", profile, reject=True)
        rejected += 1
    print(f"PASS Columns, 56 typed operations, guarded, mixed, recovery, iteration and linked steps, "
          f"{rejected} rejected mutations")


if __name__ == "__main__":
    if sys.argv[1:] == ["--compact"]:
        sys.stdout.buffer.write(binary())
    elif not sys.argv[1:]:
        with TemporaryDirectory() as tmp:
            check(Path(tmp))
    else:
        sys.exit("Usage: columns.py [--compact]")
