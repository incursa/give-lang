# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Print the Give character ranges, or compare them with the checked-in table."""
import argparse
from pathlib import Path
from unicodedata import category, decimal, unidata_version

VERSION = "17.0.0"


def ranges():
    if unidata_version != VERSION:
        raise ValueError(f"Expected Unicode {VERSION}, found {unidata_version}")
    previous = None
    result = bytearray()
    for value in range(0x110000):
        symbol = chr(value)
        group = category(symbol)
        kind = 1 if group.startswith("L") else 2 if group.startswith("M") else 3 if group == "Nd" else 0
        # Adjacent alphabets of decimal digits need separate starting points.
        if kind != previous or (kind == 3 and decimal(symbol) == 0):
            first = value
            result.extend(((value << 2) | kind).to_bytes(3, "big"))
            previous = kind
        if kind == 3 and decimal(symbol) != value - first:
            raise ValueError(f"Nonconsecutive decimal value at U+{value:04X}")
    return result.hex().upper()


def source():
    return ("namespace Give.Characters;\n\n"
            f"// Unicode {VERSION} from generate_ranges.py. See ../../ConsolePortable/Unicode-LICENSE.txt.\n"
            "// Each big-endian triple holds the first code point shifted left two bits and its class.\n"
            f'private const bytes ClassRanges = Unhex("{ranges()}");\n')


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    if parser.parse_args().check:
        path = Path(__file__).with_name("ClassRanges.gv")
        if path.read_text(encoding="utf-8") != source():
            raise ValueError(f"Unexpected contents in {path.name}")
        print(f"PASS character ranges for Unicode {VERSION}")
    else:
        print(source(), end="")
