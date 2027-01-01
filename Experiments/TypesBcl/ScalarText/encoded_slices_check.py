# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run after building Library and RequestHost in Release."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, SOURCES, pack, run, serve
from expansion_check import unit
from substring_check import TEXT
from units_check import large

SCALAR = "Extract.main"
ENTRY = "Extract.Read"
UNITS_PIN = "55b226c4b892dd14ce8dc43e11aa37991680818213d31ac5dc731423957ec9c0"


def row(scalar, text, start, end, utf8, value=None, failure=None):
    fields = dict(text=text, start=str(start), end=str(end), utf8=utf8)
    if scalar:
        return SCALAR, [dict(type="Selection", fields=fields)], value, failure
    return ENTRY, list(fields.values()), value, failure


def cases(scalar):
    for text in ("", "abc", "a\0é界🎸", "e\u0301", "👩\u200d💻", "\ufeff\U0010ffff"):
        for utf8, codec, width in [(False, "utf-16-le", 2), (True, "utf-8", 1)]:
            encoded = text.encode(codec)
            size = len(encoded) // width
            for start in range(size + 2):
                for end in range(size + 2):
                    if not start <= end <= size:
                        yield row(scalar, text, start, end, utf8, failure="Contract")
                        continue
                    lo, hi = start * width, end * width
                    try:
                        # Decoding the slice alone accepts an empty range
                        # inside a scalar. Validate both boundaries separately.
                        encoded[:lo].decode(codec)
                        encoded[:hi].decode(codec)
                        expected = encoded[lo:hi].decode(codec)
                    except UnicodeDecodeError:
                        yield row(scalar, text, start, end, utf8, failure="Contract")
                    else:
                        yield row(scalar, text, start, end, utf8, expected)
            for start, end in [(-1, 0), (-1, -1), (-2147483648, 2147483647),
                               (0, 2147483647), (2147483647, 2147483647)]:
                yield row(scalar, text, start, end, utf8, failure="Contract")


def limited(scalar, visits):
    text = "🎸x" + "界" * 1024
    for utf8, width in [(False, 2), (True, 4)]:
        if visits == 0:
            yield row(scalar, text, 0, 0, utf8, "")
            yield row(scalar, text, -1, width, utf8, failure="Contract")
            yield row(scalar, text, width, 0, utf8, failure="Contract")
            yield row(scalar, text, 0, width, utf8, failure="IterationLimit")
        elif visits == 1:
            yield row(scalar, text, 0, width, utf8, "🎸")
            yield row(scalar, text, width, width, utf8, "")
            yield row(scalar, text, 1, 1, utf8, failure="Contract")
            yield row(scalar, text, 1, width + 1, utf8, failure="Contract")
            yield row(scalar, text, 0, width + 1, utf8, failure="IterationLimit")
        elif visits == 3:
            yield row(scalar, text, width, width + 1, utf8, "x")


def verify(folder):
    units = unit(folder, HERE / "Units.gv")
    slices = unit(folder, HERE / "EncodedSlices.gv")
    client = unit(folder, HERE / "checks/Extract.gv")
    old = pack(folder / "units.json", "Give.Text", units)
    if old[2] != UNITS_PIN:
        raise AssertionError("Prior Units.gv pin changed")
    module = pack(folder / "slices.json", "Give.Text", units, slices)
    run(LIB, "link", module[1], UNITS_PIN, client, rejected=b"incorrect SHA-256 pin")
    direct = run(LIB, "package", "--entry", ENTRY, units, slices, client)
    pinned = run(LIB, "package", *module, "--entry", ENTRY, client)
    if direct != pinned:
        raise AssertionError("Source and pinned packages differ")
    linked = run(LIB, "link", *module[1:], client)
    body = json.loads(linked)["body"]
    operations = {step["activity"]["name"] for export in body["exports"] for step in export["plan"]["steps"]}
    if "CodePointRange" not in operations or operations.intersection({"Utf8", "DecodeUtf8", "CodePointCount"}):
        raise AssertionError(("Expected scalar slicing with prefix scans", operations))

    chars = pack(folder / "chars.json", "Give.Characters", *(unit(folder, f) for f in SOURCES[:2]))
    full = pack(folder / "full.json", *chars, "Give.Text", *TEXT, units, slices)
    combined = run(LIB, "package", *full, *chars, "--entry", ENTRY, client)
    total = 0
    for name, data in [("source", direct), ("pinned", pinned), ("combined", combined), ("linked", linked)]:
        plan = folder / (name + ".plan.json")
        plan.write_bytes(data)
        scalar = name == "linked"
        flags = ["--scalar", SCALAR] if scalar else []
        for mode in (["--checked"], ["--workers", "2"]):
            total += serve(plan, cases(scalar), *flags, *mode)
            for visits in (0, 1, 3):
                total += serve(plan, limited(scalar, visits), *flags, *mode, "--iteration-limit", str(visits))
        if scalar:
            prefix = "🎸" * (1 << 18) + "a"
            first = len(prefix.encode("utf-8"))
            total += large(plan, SCALAR, [row(True, prefix + "界x", first, first + 3, True, "界")])
        print("PASS", name, flush=True)
    print("PASS", total, "encoded slice replies, Give.Text units + slices", module[2])


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        verify(Path(tmp))
