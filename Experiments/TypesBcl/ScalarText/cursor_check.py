# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""The Python oracle counts scalar positions and encodes only the desired UTF-16 span."""

from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from check import HERE, LIB, pack, run, serve

CURSOR = HERE / "Cursor.gv"
FIELD = HERE / "checks/FirstField.gv"
PROBE = HERE / "checks/CursorUse.gv"
MAIN = "FirstField.main"
METHODS = "Position Peek Forward FromRead SpanStart SpanWidth SpanValue Direct".split()


def units(text):
    return len(text.encode("utf-16-le")) // 2


def answer(name, args, value, valid):
    return ("CursorUse." + name, args, str(value) if valid else None, None if valid else "Contract")


def probe():
    for text in ("", "\0", "x\u0301", "\U0010ffff", "🐈\r\n€", "a|🎸b", "🇧🇷👩‍💻"):
        n = len(text)
        points = [-(2**31), *range(-1, n + 2), 2**31 - 1]
        for start in points:
            ok = 0 <= start <= n
            args = [text, str(start)]
            yield answer("Position", args, units(text[:start]), ok)
            yield answer("Peek", args, ord(text[start]) if ok and start < n else 0, ok and start < n)
            yield answer("FromRead", args, start + 1, ok and start < n)
            for end in points:
                args = [text, str(start), str(end)]
                section = text[start:end]
                valid = 0 <= start <= end <= n
                yield answer("SpanStart", args, units(text[:start]), valid)
                yield answer("SpanWidth", args, units(section), valid)
                yield answer("SpanValue", args, section, valid)
                yield answer("Direct", args, start, valid)
                yield answer("Forward", args, units(text[start:start+end]), ok and end >= 0 and start + end <= n)


def fields():
    rng = Random(10109)
    rows = ["", "|", "||", "|||", "🎸||A|rest", "a\u0301", "🇧🇷|a|", "a"*63 + "𝄞||é|"]
    rows += ["".join(rng.choices("😀€\r\n\u0301ab\0|||Z", k=rng.randrange(200))) for _ in range(128)]
    for text in rows:
        parts = text.split("|")
        prefix = parts[0]
        i = 1
        while i < len(parts) - 1 and not parts[i]:
            prefix += "||" + parts[i+1]
            i += 2
        yield MAIN, [text], str(units(prefix)), None


def check(work):
    pin = pack(work / "text.pin", "Give.Text", CURSOR)
    scalar = work / "field.scalar"
    scalar.write_bytes(run(LIB, "link", *pin[1:], FIELD))
    retained = work / "field.entries"
    options = ["--entry", MAIN]
    for name in METHODS:
        options.extend(["--entry", "CursorUse." + name])
    plain = run(LIB, "package", *options, CURSOR, FIELD, PROBE)
    pinned = run(LIB, "package", *pin, *options, FIELD, PROBE)
    if plain != pinned:
        raise AssertionError("Cursor source and pin produced different entry plans")
    retained.write_bytes(pinned)
    count = 0
    for mode in ([], ["--checked"]):
        count += serve(retained, probe(), *mode, "--iteration-limit", "0")
        for plan, flags in ((retained, []), (scalar, ["--scalar", MAIN])):
            count += serve(plan, fields(), *flags, *mode)
            # One visit for the delimiter, including one look-ahead. No
            # advance through the suffix and no visits in cursor primitives.
            limited = [(MAIN, ["|" + "ab" * 16384], "0", None),
                       (MAIN, ["||a"], None, "IterationLimit"),
                       (MAIN, [""], "0", None)]
            count += serve(plan, limited, *flags, *mode, "--iteration-limit", "1")
    print("PASS", count, "cursor and source span replies including projections, escaped delimiters and quotas")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give-cursor-") as folder:
        check(Path(folder))
