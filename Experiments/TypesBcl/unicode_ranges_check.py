# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the full Unicode table and exercise every transition in the Give reader."""
from pathlib import Path
from tempfile import TemporaryDirectory
from unicodedata import category

from Characters.generate_ranges import ranges, source
from ScalarText.check import CHARS, LIB, run, serve
from text_binary_check import case


def boundaries():
    if (CHARS / "ClassRanges.gv").read_text(encoding="utf-8") != source():
        raise AssertionError("Regenerate the Unicode property table first")
    data = bytes.fromhex(ranges())
    starts = [int.from_bytes(data[i:i + 3], "big") for i in range(0, len(data), 3)]
    if len(data) % 3 or starts[0] != 0 or any(a >> 2 >= b >> 2 for a, b in zip(starts, starts[1:])):
        raise AssertionError("Expected ascending three-byte ranges from zero")
    selected = {0x10ffff}
    i = 0
    for n in range(0x110000):
        if i + 1 < len(starts) and starts[i + 1] >> 2 == n:
            i += 1
            selected.update((n - 1, n))
        c = chr(n)
        kind = starts[i] & 3
        actual = kind == 1, kind == 2, kind == 3, n - (starts[i] >> 2) if kind == 3 else -1
        expected = properties(c)
        if actual != expected:
            raise AssertionError((hex(n), actual, expected))
        if c.isdecimal():
            selected.add(n)
    print("PASS", len(starts), "ranges covering all Unicode code points", flush=True)
    return sorted(n for n in selected if not 0xd800 <= n <= 0xdfff)


def properties(c):
    return c.isalpha(), category(c).startswith("M"), c.isdecimal(), int(c) if c.isdecimal() else -1


def check(folder):
    points = boundaries()
    methods = ["Give.Characters." + name for name in ("IsLetter", "IsMark", "IsDecimalDigit", "DecimalDigitValue")]
    inputs = [CHARS / name for name in ("Scalars.gv", "Categories.gv", "ClassRanges.gv")]
    options = [flag for method in methods for flag in ("--entry", method)]
    plan = folder / "categories.json"
    plan.write_bytes(run(LIB, "package", *options, *inputs))
    rows = [case(method, [chr(n)], value) for n in points for method, value in zip(methods, properties(chr(n)))]
    batch = 768
    for mode in (["--checked"], ["--workers", "2"]):
        # Eleven bisections and one stop visit for the Unicode 17 table.
        total = sum(serve(plan, rows[i:i + batch], *mode, "--iteration-limit", "12")
                    for i in range(0, len(rows), batch))
        print("PASS", len(points), "boundary and digit scalars,", total, "replies", *mode, flush=True)


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give-ranges-") as tmp:
        check(Path(tmp))
