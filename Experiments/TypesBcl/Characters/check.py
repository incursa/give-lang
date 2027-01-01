# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the Give character library to an independent Unicode category check."""
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from unicodedata import category

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]


def cases():
    points = set(range(256)) | set(range(0x1ff0, 0x2061))
    points.update([0x1680, 0x180e, 0x3000, 0xd7ff, 0xe000, 0xfeff, 0xff10, 0x1f3b8, 0x10ffff])
    for i in sorted(points):
        c = chr(i)
        yield "ToUpperAscii", c, c.upper() if c.isascii() else c
        yield "ToLowerAscii", c, c.lower() if c.isascii() else c
        yield "IsAsciiWhiteSpace", c, c in " \t\v\f\r\n"
        yield "IsWhiteSpace", c, category(c).startswith("Z") or i in (9, 10, 11, 12, 13, 133)
        yield "AsciiDigitValue", c, str(int(c, 36) if c.isascii() and c.isalnum() else -1)


def test(directory):
    plan = directory / "chars.json"
    plan.write_bytes(subprocess.check_output(
        [ROOT / "give", "package", HERE / "Characters.gv", HERE / "Search.gv"], cwd=ROOT))
    rows = [(name, [c], expected) for name, c, expected in cases()]
    for text in ("", "A🎸A", "A🎸e\u0301é", "\0😀\0", "\U0010ffffa", "a"*65536+"🎸"):
        for needle in ("A", "a", "🎸", "é", "\u0301", "\0", "\U0010ffff", "z"):
            rows.extend(search(text,needle))
    verify(plan, rows)
    # The first match must stop before a supplementary suffix. The quota
    # counts visited scalars, so even one additional item would fail.
    verify(plan, list(search("🎸!"+"😀"*65537,"!")), "--iteration-limit", "2")
    verify(plan, list(search("", "X")), "--iteration-limit", "0")


def search(text, needle):
    yield "IndexOf", [text,needle], str(text.find(needle))
    yield "Contains", [text,needle], needle in text


def verify(plan, rows, *flags):
    payload = "".join(json.dumps(dict(id=str(i), entry="Give.Characters." + name, args=args)) + "\n"
                      for i, (name, args, _) in enumerate(rows)).encode()
    for options in (["--checked", *flags], ["--workers", "4", *flags]):
        pending = {str(i): row for i, row in enumerate(rows)}
        out = subprocess.check_output([ROOT / "give", "serve", plan, *options], input=payload, cwd=ROOT, timeout=180)
        for line in out.splitlines():
            answer = json.loads(line)
            name, arg, expected = pending.pop(answer["id"])
            if answer != dict(id=answer["id"], value=expected, failure=None, calls=[], publication=None):
                raise AssertionError((name, repr(arg), expected, answer))
        if pending:
            raise AssertionError(("Missing replies", len(pending)))
        print("PASS", len(rows), "character checks", *options)


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        test(Path(tmp))
