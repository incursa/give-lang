# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check ordinal search against Python Unicode scalar indices in public Give callers."""
import json
from itertools import product
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from check import HERE, LIB, SOURCES, pack, run, serve

TEXT = [*SOURCES[2:], HERE / "Substring.gv"]
CLIENT = HERE / "checks/SearchText.gv"
LINK = HERE / "checks/Find.gv"
ENTRIES = ["--entry", "SearchText.First", "--entry", "SearchText.Has", "--entry", "SearchText.Last"]


def pairs():
    yield from [
        ("", ""), ("", "x"), ("a", ""), ("a", "a"), ("ab", "abc"),
        ("🎸🎸é", "🎸"), ("A🍏🎸🎸é", "🎸🎸"), ("A🍏🎸🎸é", "🎸é"),
        ("e\u0301", "é"), ("é", "e\u0301"), ("A\u0301\u0301B", "\u0301B"),
        ("x👩\u200d💻👩\u200d💻", "\u200d💻"), ("a\0b\0c", "\0b\0"),
        ("\U0010ffff\uffff\0", "\uffff\0"), ("a\r\nb\r\n", "\r\n"), ("ÄBC", "ä"),
        ("ß", "ss"), ("Σσς", "σς"), ("aaaaa", "aaa"), ("ababa", "aba"),
        ("aaaabaaaab", "aab"), ("abcabcabc", "abcabc"), ("ababababx", "ababx"),
        ("b" * 40 + "a" * 40, "ba" * 8), ("baaaaaa", "aaaaaa"), ("aaaaab", "baaaa"),
    ]
    yield from [("a\0b\0", "\0"), ("\U0001f3b8x\U0001f3b8y", "\U0001f3b8"),
                ("\U0001f3b8x", "\U0001f34f"), ("e\u0301e\u0301", "\u0301")]
    rng = Random(2701)
    for alphabet in ("ab", "🙂á\0🙂a\u0301界"):
        for _ in range(48):
            text = "".join(rng.choices(alphabet, k=rng.randrange(2, 28)))
            if rng.randrange(2):
                left = rng.randrange(len(text))
                needle = text[left:rng.randrange(left + 1, len(text) + 1)]
            else:
                needle = "".join(rng.choices(alphabet, k=rng.randrange(1, 10)))
            yield text, needle


def first(text, needle, start, value, failure=None):
    return "SearchText.First", [text, needle, str(start)], value, failure


def cases():
    for text, needle in pairs():
        yield "SearchText.Has", [text, needle], needle in text, None
        yield "SearchText.Last", [text, needle], str(text.rfind(needle)), None
        for start in sorted({0, len(text) // 2, len(text), text.find(needle) + 1}):
            if start <= len(text):
                yield first(text, needle, start, str(text.find(needle, start)))
    for text, needle in [("", ""), ("a🎸", ""), ("🎸", "🎸"), ("x", "ab")]:
        for bad in (-2147483648, -1, len(text) + 1, 2147483647):
            yield first(text, needle, bad, None, "Contract")


def demand():
    yield first("🎸é", "", 2, "2")
    yield first("🎸é", "", 3, None, "Contract")
    yield first("ab", "abc", 0, "-1")
    yield first("ab", "ab", 0, None, "IterationLimit")
    yield "SearchText.Has", ["a", ""], True, None
    yield "SearchText.Last", ["🎸é", ""], "2", None


def bounded():
    # A restart at each candidate would exceed this visit budget.
    text = "a" * 512 + "b"
    needle = "a" * 96 + "b"
    yield first(text, needle, 0, str(text.find(needle)))
    yield "SearchText.Last", [text, needle[:-1]], str(text.rfind(needle[:-1])), None
    yield "SearchText.Has", [text, "c" + needle[:-1]], False, None
    repeated = "🎸ab" * 160
    for pattern in ("🎸ab" * 33 + "x", "🎸ab" * 33):
        yield first(repeated, pattern, 1, str(repeated.find(pattern, 1)))
        yield "SearchText.Last", [repeated, pattern], str(repeated.rfind(pattern)), None
        yield "SearchText.Has", [repeated, pattern], pattern in repeated, None


def overlaps():
    # Include every rotation of small binary blocks, even nonminimal ones.
    for size in range(1, 5):
        for letters in product("ab", repeat=size):
            block = "".join(letters)
            for text, needle in [(block * 4, block * 3),
                                 (block * 5 + "x", block * 3 + "x"),
                                 (block * 4 + "xy", block * 3 + "xz")]:
                yield first(text, needle, 1, str(text.find(needle, 1)))
                yield "SearchText.Last", [text, needle], str(text.rfind(needle)), None
                yield "SearchText.Has", [text, needle], needle in text, None


def large_scalar():
    # Each value fits the text limit but its UTF-8 representation exceeds 1 MiB.
    text = "\u754c" * 349526
    for needle in ("\u754c", "x"):
        yield "SearchText.Last", [text, needle], str(text.rfind(needle)), None
    wide = text + "🎸a🎸a🎸"
    for source, needle in [(wide, "🎸a🎸"), ("abc", text)]:
        yield "SearchText.Last", [source, needle], str(source.rfind(needle)), None
        yield "SearchText.Has", [source, needle], needle in source, None
    # Exactly 1,048,576 UTF-16 units, four bytes over the UTF-8 limit.
    boundary = "🎸🎸" + "x" * ((1 << 20) - 4)
    yield "SearchText.Has", [boundary, "🎸🎸"], True, None
    yield first(boundary, "🎸🎸", 0, "0")
    yield first(wide, "界界", 1, "1")
    yield first("abc", text, 0, "-1")
    yield first(wide, "🎸a🎸", len(text), str(len(text)))
    yield first(wide, "🎸a🎸", -1, None, "Contract")


def clients(folder):
    yield "First", LINK
    for name, kind, operation in (("Last", "int", "LastIndexOf"), ("Has", "bool", "ContainsText")):
        client = folder / (name + ".gv")
        client.write_text(f"""namespace Find;
import Give.Text;
public record Query {{ string text; string needle; }}
public {kind} main(Query query) {{ return {operation}(query.text, query.needle); }}
""")
        client.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))
        yield name, client


def rows(name, inputs):
    for entry, args, value, failure in inputs:
        if not name:
            yield entry, args, value, failure
        elif entry == "SearchText." + name:
            query = dict(type="Query", fields=dict(zip(("text", "needle", "start"), args)))
            yield "Find.main", [query], value, failure


def verify(folder):
    units = []
    for source in SOURCES[:2]:
        unit = folder / source.name
        unit.write_bytes(source.read_bytes())
        unit.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=unit.name)))
        units.append(unit)
    chars = pack(folder / "chars.module", "Give.Characters", *units)
    text = pack(folder / "text.module", *chars, "Give.Text", *TEXT)
    if json.loads(text[1].read_bytes())["dependencies"] != [dict(name="Give.Characters", sha256=chars[2])]:
        raise AssertionError("Missing character dependency pin")
    direct = run(LIB, "package", *ENTRIES, *units, *TEXT, CLIENT)
    sealed = run(LIB, "package", *text, *chars, *ENTRIES, CLIENT)
    if direct != sealed:
        raise AssertionError("Source and sealed packages differ")
    # Package entries accept scalar inputs. Exercise the same Find.main
    # record client through a scalar entry with both source and pins.
    adapter = folder / "First.gv"
    adapter.write_text("""namespace Find;
public int First(string text, string needle, int start) {
    return main(Query(text, needle, start));
}
""")
    via_client = run(LIB, "package", "--entry", "Find.First", *units, *TEXT, LINK, adapter)
    if via_client != run(LIB, "package", *chars, *text, "--entry", "Find.First", LINK, adapter):
        raise AssertionError("Find.main source and pinned packages differ")
    adapter_plan = folder / "find-package.json"
    adapter_plan.write_bytes(via_client)
    run(LIB, "link", *chars[:2], "0" * 64, *text[1:], LINK, rejected=b"incorrect SHA-256 pin")
    plans = [("source", direct, None), ("pinned", sealed, None)]
    for name, client in clients(folder):
        plans.append(("scalar" + name, run(LIB, "link", *chars, *text[1:], client), name))
    total = 0
    for mode in (["--checked"], ["--workers", "2"]):
        total += serve(adapter_plan, (("Find.First", args, value, failure)
                       for entry, args, value, failure in large_scalar() if entry == "SearchText.First"),
                       *mode, "--frame-bytes", str(4 << 20))
    for kind, data, name in plans:
        plan = folder / (kind + ".json")
        plan.write_bytes(data)
        flags = ["--scalar", "Find.main"] if name else []
        for mode in (["--checked"], ["--workers", "2"]):
            count = serve(plan, rows(name, cases()), *flags, *mode)
            count += serve(plan, rows(name, demand()), *flags, *mode, "--iteration-limit", "0")
            count += serve(plan, rows(name, bounded()), *flags, *mode, "--iteration-limit", "4096")
            count += serve(plan, rows(name, overlaps()), *flags, *mode)
            count += serve(plan, rows(name, large_scalar()), *flags, *mode, "--frame-bytes", str(4 << 20))
            total += count
            print("PASS", kind, *mode, count, flush=True)
    print("PASS", total, "ordinal search replies")
    print("Give.Characters", chars[2], "Give.Text", text[2])


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        verify(Path(tmp))
