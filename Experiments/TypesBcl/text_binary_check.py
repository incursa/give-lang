# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run with python3 -B after building Library and RequestHost in Release."""
from base64 import b64encode
from bisect import bisect_right
import json
from pathlib import Path
from random import Random
import re
from tempfile import TemporaryDirectory
from unicodedata import category, decimal

from ScalarText.check import CHARS, HERE, LIB, ROOT, pack, run, serve

BINARY = HERE.parent / "Binary"
MIN, MAX = -(2**31), 2**31 - 1
LIMIT = 1 << 20
SAMPLES = ["", "\0", "abc", "a🎸e\u0301", "\r", "\n", "\r\n", "\r\r\n\n",
           "🎸\r\nΩ\rZ\n", "\r\nA\0\u2028B\u0085C\u2029D", "👩\u200d💻", "\ufeff\U0010ffff",
           "\x7f\x80\u07ff\u0800\ud7ff\ue000\uffff\U00010000"]


def wire(value):
    if type(value) is int:
        return str(value)
    if isinstance(value, bytes):
        return b64encode(value).decode()
    return value


def record(kind, **fields):
    return dict(type=kind, fields={k: wire(v) for k, v in fields.items()})


def case(entry, args, expected=None, failure=None):
    if (expected is None) == (failure is None):
        raise ValueError((entry, "give exactly one value or failure"))
    return entry, list(map(wire, args)), wire(expected), failure


def units(text):
    return len(text.encode("utf-16-le")) // 2


def positions():
    # The two code units in CRLF both belong to the preceding line.
    for text in SAMPLES:
        starts = [0, *(m.end() for m in re.finditer(r"\r\n?|\n", text))]
        offsets = {units(text[:i]): i for i in range(len(text) + 1)}
        for offset in [MIN, -1, *range(units(text) + 2), MAX]:
            if offset in offsets:
                index = offsets[offset]
                number = bisect_right(starts, index) - 1
                column = offset - units(text[:starts[number]])
                point = record("Point", scalar=index, line=number, column=column)
                yield case("TextUse.Locate", [text, offset], point)
            else:
                yield case("TextUse.Locate", [text, offset], failure="Contract")
            for length in [MIN, -1, *range(units(text) + 2), MAX]:
                args = [text, offset, length]
                end = offset + length
                if offset in offsets and length >= 0 and end in offsets:
                    yield case("TextUse.Start", args, offsets[offset])
                    yield case("TextUse.Edit", [*args, "🦊"], text[:offsets[offset]] + "🦊" + text[offsets[end]:])
                else:
                    # Projecting just the first endpoint must still validate the last.
                    yield case("TextUse.Start", args, failure="Contract")
                    yield case("TextUse.Edit", [*args, "!"], failure="Contract")
        for line, begin in enumerate(starts):
            last = line == len(starts) - 1
            end = len(text) if last else starts[line + 1]
            yield case("TextUse.Row", [text, line], text[begin:end].rstrip("\r\n"))
            width = units(text[begin:end])
            for column in [MIN, -1, *range(width + 2), MAX]:
                args = [text, line, column]
                absolute = units(text[:begin]) + column
                if 0 <= column < width + int(last) and absolute in offsets:
                    yield case("TextUse.Offset", args, absolute)
                else:
                    yield case("TextUse.Offset", args, failure="Contract")
        for line in (MIN, -1, len(starts), MAX):
            yield case("TextUse.Row", [text, line], failure="Contract")
            yield case("TextUse.Offset", [text, line, 0], failure="Contract")


def spans():
    for source in ("", "a🎸e\u0301", "🦊\n"):
        n = len(source)
        pairs = [(i, j) for i in range(n + 1) for j in range(i, n + 1)]
        for a, b in pairs:
            for p in (-1, *range(n + 2)):
                yield case("TextUse.Has", [source, a, b, p], a <= p < b)
            for c, d in pairs:
                args = [source, a, b, c, d]
                first, end = max(a, c), min(b, d)
                result = record("Relation", contained=a <= c and d <= b, overlaps=first < end,
                                first=min(a, c), limit=max(b, d))
                yield case("TextUse.Compare", args, result)
                if first <= end:
                    yield case("TextUse.Common", args, source[first:end])
                else:
                    yield case("TextUse.Common", args, failure="Contract")
            for off, count in [(0, b - a), (b - a, 0), (0, 0), (1, 1), (0, b - a + 1),
                               (-1, 1), (1, -1), (MAX, MAX), (MIN, MAX)]:
                args = [source, a, b, off, count]
                if off >= 0 and count >= 0 and off + count <= b - a:
                    yield case("TextUse.Inside", args, source[a + off:a + off + count])
                else:
                    yield case("TextUse.Inside", args, failure="Contract")
        for op, expected in enumerate((n, n, 1, int(n > 0))):
            yield case("TextUse.Across", [source, source, op], expected)
            yield case("TextUse.Across", [source, source + "!", op], failure="Contract")
        for a, b in [(0, n + 1), (1, 0), (-1, n), (0, MAX), (MIN, 0)]:
            yield case("TextUse.Inside", [source, a, b, 0, 0], failure="Contract")
    yield case("TextUse.Across", ["é", "e\u0301", 0], failure="Contract")


def operations():
    rng = Random(512)
    samples = [*SAMPLES, "aaaaa", "::", "🎸::a🎸::", "a\0b\0c"]
    samples += ["".join(rng.choices("a🍎🧪\0:é\u0301 ", k=rng.randrange(32))) for _ in range(24)]
    for s in samples:
        for sep in ("", "::", "aa", "\0", "🎸", s[:2], s[-2:]):
            for last in (False, True):
                args = [s, sep, last]
                if sep == "":
                    yield case("TextUse.Separate", args, failure="Contract")
                    continue
                i = s.rfind(sep) if last else s.find(sep)
                left, right = (s, "") if i < 0 else (s[:i], s[i + len(sep):])
                yield case("TextUse.Separate", args, record("Parts", found=i >= 0, left=left, right=right))
        for sep in ("🎸", "\0", ":", "a"):
            for start in sorted({-1, 0, len(s) // 2, len(s), len(s) + 1, MAX}):
                if 0 <= start <= len(s):
                    yield case("TextUse.Field", [s, start, sep], s[start:].partition(sep)[0])
                else:
                    yield case("TextUse.Field", [s, start, sep], failure="Contract")
            for value in ("", sep * 2, "🍎!"):
                yield case("TextUse.Replace", [s, sep, value], s.replace(sep, value))
        for n in (0, 1, 2, 3, 7, 32, 65):
            yield case("TextUse.Repeat", [s, n], s * n)
    yield case("TextUse.Repeat", ["", MAX], "")
    for count in (-1, MIN):
        yield case("TextUse.Repeat", ["", count], failure="Contract")
    yield case("TextUse.Repeat", ["🎸", LIMIT // 2 + 1], failure="InvalidValue")
    yield case("TextUse.Repeat", ["x", MAX], failure="InvalidValue")
    large = "🍎\u0301;aa;" * 2048
    yield case("TextUse.Replace", [large, ";", "::"], large.replace(";", "::"))


def scalars():
    samples = set(range(256)) | {0x7ff, 0x800, 0xfeff, 0x13a0, 0xffff, 0x10000, 0x1f3b8,
                                0x301, 0x2028, 0x2029, 0x660, 0xff10, 0x10ffff}
    samples.update(map(ord, "Ωאक字𝄞𐐀١۹७５Ⅳ①\u093e\u20dd\U000E0100"))
    samples.update(range(0x1d7cd, 0x1d801))  # Five adjacent decimal alphabets.
    samples.update(range(0xd7fe, 0xd802))
    samples.update(range(0xdbfe, 0xdc02))
    samples.update(range(0xdffe, 0xe002))
    for value in sorted(samples | {MIN, -1, 0x110000, MAX}):
        valid = 0 <= value <= 0x10ffff and not 0xd800 <= value <= 0xdfff
        codes = record("Codes", scalar=valid, high=0xd800 <= value <= 0xdbff, low=0xdc00 <= value <= 0xdfff)
        yield case("BufferUse.Inspect", [value], codes)
        if valid:
            c = chr(value)
            flags = record("Classes", control=category(c) == "Cc", wide=units(c) == 2,
                           asciiLetter=c.isascii() and c.isalpha(), asciiDigit=c.isascii() and c.isdigit(),
                           hex=c in "0123456789abcdefABCDEF", letter=c.isalpha(), mark=category(c).startswith("M"),
                           digit=c.isdecimal(), value=decimal(c, -1))
            yield case("BufferUse.Classify", [c], flags)
    for malformed in ("", "ab", "e\u0301", "\ud800", "\udfff"):
        yield case("BufferUse.Classify", [malformed], failure="InvalidRequest")
    for malformed in ("\ud800", "\udfff", "x\ud800y"):
        yield case("TextUse.Repeat", [malformed, 0], failure="InvalidRequest")


def codecs():
    rng = Random(174)
    texts = [*SAMPLES, "a" * 33, "🎸" * 17 + "a", "🎸" * 511 + "🌱"]
    texts += ["".join(rng.choices("ZÎe\u0301€\0\r\n🎸\U0010ffff", k=rng.randrange(20))) for _ in range(20)]
    for little, codec in [(True, "utf-16-le"), (False, "utf-16-be")]:
        for s in texts:
            data = s.encode(codec)
            yield case("BufferUse.ToUnits", [s, little], data)
            yield case("BufferUse.FromUnits", [data, little], s)
            if s:
                yield case("BufferUse.FromUnits", [data[:-1], little], failure="Contract")
        for bad in ("\ud800", "\udfff", "a\udbff", "\ud800!", "\ud800\ud800",
                    "\udc00\ud800", "x\udbff\ue000", "🎸\udfff", "Z\udc00a"):
            data = bad.encode(codec, errors="surrogatepass")
            yield case("BufferUse.FromUnits", [data, little], failure="Contract")

    # A scalar read accepts any neighboring bytes, including a broken tail.
    for c in sorted(set("".join(texts))):
        data = c.encode()
        yield case("BufferUse.Read", [b"\xff" + data + b"\xff", 1], c)
        yield case("BufferUse.Read", [data, 0], c)
        for i in range(1, len(data)):
            yield case("BufferUse.Read", [data[:i], 0], failure="InvalidValue")
            yield case("BufferUse.Read", [data, i], failure="InvalidValue")
    for octet in range(128, 256):
        data = bytes([octet, 0x80, 0x80, 0x80])
        for width in (2, 3, 4):
            try:
                scalar = data[:width].decode()
            except UnicodeDecodeError:
                continue
            yield case("BufferUse.Read", [data, 0], scalar)
            break
        else:
            yield case("BufferUse.Read", [data, 0], failure="InvalidValue")
    for bad in (b"\xc0\xaf", b"\xc1\xbf", b"\xe0\x80\x80", b"\xed\xa0\x80", b"\xed\xbf\xbf",
                b"\xf0\x8f\xbf\xbf", b"\xf4\x90\x80\x80", b"\xf5\x80\x80\x80",
                b"\xc2a", b"\xe1\x80a", b"\xf0\x9fa\x80", b"\xff"):
        yield case("BufferUse.Read", [b"A" + bad, 1], failure="InvalidValue")
    for data, offset in [(b"", 0), (b"a", -1), (b"a", 1), (b"a", MAX), (b"x", MIN)]:
        yield case("BufferUse.Read", [data, offset], failure="Contract")


def buffers():
    rng = Random(17)
    for chunk, count in [(b"", 4), (b"\0!", 0), (b"ab", 1), (b"abc", 1024), (rng.randbytes(33), 35)]:
        size = len(chunk) * count
        yield case("BufferUse.Build", [chunk, count, size], chunk * count)
        yield case("BufferUse.Build", [chunk, count, size - 1], failure="Contract")
    yield case("BufferUse.Build", [b"abc", -1, 4], failure="Contract")
    yield case("BufferUse.Inner", [b"~abcd!", 1, 4, 1, 2], b"bc")
    yield case("BufferUse.Inner", [b"~abcd!", 1, 4, 4, 0], b"")
    for start, size, offset, count in [(1, 4, 3, 2), (1, 4, 5, 0), (1, 4, -1, 1), (2, 5, 0, 1), (0, 0, MAX, MAX)]:
        yield case("BufferUse.Inner", [b"~abcd!", start, size, offset, count], failure="Contract")
    for size in (0, 1, 2, 7, 8, 31, 32, 33, 65, 133):
        data = rng.randbytes(size)
        for offset in sorted({MIN, -1, 0, 1, size // 2, size - 1, size, size + 1, MAX}):
            for length in sorted({MIN, -1, 0, 1, 7, size, size - offset if 0 <= offset <= size else 0, MAX}):
                fits = 0 <= offset <= size and 0 <= length <= size - offset
                window = [data, offset, length]
                if fits:
                    yield case("BufferUse.Window", window, data[offset:offset + length])
                else:
                    yield case("BufferUse.Window", window, failure="Contract")
                if 0 <= length <= size + 1:
                    part = rng.randbytes(length)
                    patch = [data, offset, part]
                    if fits:
                        after = data[:offset] + part + data[offset + length:]
                        yield case("BufferUse.Change", patch, record("Patch", before=data, after=after))
                    else:
                        yield case("BufferUse.Change", patch, failure="Contract")
            for little, order in [(True, "little"), (False, "big")]:
                read = [data, offset, little]
                if 0 <= offset <= size - 8:
                    expected = int.from_bytes(data[offset:offset + 8], order, signed=True)
                    yield case("BufferUse.ReadWordAt", read, expected)
                    for n in (-(2**63), -1, 0, 2**63 - 1, rng.getrandbits(63)):
                        word = n.to_bytes(8, order, signed=True)
                        yield case("BufferUse.ReplaceWord", [data, offset, n, little],
                                   data[:offset] + word + data[offset + 8:])
                else:
                    yield case("BufferUse.ReadWordAt", read, failure="Contract")
                    yield case("BufferUse.ReplaceWord", [data, offset, -1, little], failure="Contract")
        for tail in (b"", b"\0", b"\xff" * 33):
            n = size + len(tail)
            for cap in (MIN, -1, n - 1, n, n + 1, MAX):
                if cap < n:
                    yield case("BufferUse.Grow", [data, tail, cap], failure="Contract")
                else:
                    yield case("BufferUse.Grow", [data, tail, cap], data + tail)


def joining():
    for separator in ("", "::", "\0", "🎸"):
        yield case("JoinUse.None", [separator], "")
        for parts in [("", "", ""), ("A", "", ""), ("", "e\u0301", "界"), ("🎸", "\r", "\n")]:
            yield case("JoinUse.Three", [*parts, separator], separator.join(parts))
        for n in (0, 1, 2, 17, 257):
            yield case("JoinUse.Markers", ["🍎", n, separator], separator.join(["🍎"] * n))
    half = "x" * (LIMIT // 2)
    yield case("JoinUse.Three", ["", "", "", half], half * 2)
    yield case("JoinUse.Three", ["a", "", "", half], failure="InvalidValue")


def diagnostics():
    for source in ("", "let x = 1;", "// 🎸\r\nlet x = \"🍎\";", "/* @ */", "x /* 🎸 */\t// @"):
        yield case("Highlight.FirstIssue", [source], "")
    for source, expected in [
        ("🎸", "MS1001 (1,1)\n🎸\n🎸"),
        ("//🎸\r\nlet x=🎸;", "MS1001 (2,7)\nlet x=🎸;\n🎸"),
        ('int main(){\r\n  let x = "🎸"; @\r}', 'MS1001 (2,17)\n  let x = "🎸"; @\n@'),
        ("a\rb\n\t@ 🎸", "MS1001 (3,2)\n\t@ 🎸\n@"),
        ("x /* note\nlater", "MS1002 (1,3)\nx /* note\n/*"),
        ("/*🎸*/ 🎸 /*", "MS1001 (1,8)\n/*🎸*/ 🎸 /*\n🎸"),
        ('x = "open', 'MS1003 (1,5)\nx = "open\n"'),
        ("'🎸x' @", "GV2070 (1,1)\n'🎸x' @\n'🎸x'"),
        ("$$ @", "GV2025 (1,1)\n$$ @\n$$"),
        ('$"🎸{x // tail', 'GV2026 (1,5)\n$"🎸{x // tail\n{'),
    ]:
        yield case("Highlight.FirstIssue", [source], expected)

    example = (ROOT / "examples/learn/Welcome.gv").read_text(encoding="utf-8").rstrip("\n")
    yield case("Highlight.FirstIssue", [example], "")
    line = example.count("\n") + 2
    yield case("Highlight.FirstIssue", [example + "\r\n @"], f"MS1001 ({line},2)\n @\n@")


def packets():
    def packet(number, payload):
        return number.to_bytes(4, "little") + len(payload).to_bytes(2, "big") + payload

    for seq in (0, 0x12345678, 2**32 - 1):
        for channel, raw, message in [
            ("access", " 🎸 ", "🎸"), ("x_12", "a::b", "a::b"), ("Z", "", ""),
            ("a", "\u2003A\r\nB\t", r"A\r\nB"), ("écho", "oops", None), ("", "x", None),
        ]:
            line = f" {channel} ::{raw}"
            data = packet(seq, line.encode())
            yield case("LogPacket.Encode", [seq, line, len(data)], data)
            yield case("LogPacket.Encode", [seq, line, len(data) - 1], failure="Contract")
            if message is None:
                yield case("LogPacket.Display", [data], failure="Contract")
            else:
                yield case("LogPacket.Display", [data], f"[{seq}] {channel}: {message}")
    full = packet(37, "io::🎸".encode())
    for i in range(len(full)):
        yield case("LogPacket.Display", [full[:i]], failure="Contract")
    yield case("LogPacket.Display", [full + b"X"], failure="Contract")
    yield case("LogPacket.Display", [packet(0, b"unsplit")], failure="Contract")
    yield case("LogPacket.Display", [packet(0, b"net::\xed\xa0\x80")], failure="InvalidValue")
    for seq in (-1, 2**32):
        yield case("LogPacket.Encode", [seq, "x::a", 128], failure="Contract")
    text = "a" * 65535
    yield case("LogPacket.Encode", [3, text, MAX], packet(3, text.encode()))
    yield case("LogPacket.Encode", [3, text + "b", MAX], failure="Contract")


def limits():
    yield case("TextUse.Repeat", ["x", LIMIT], "x" * LIMIT)
    yield case("TextUse.Repeat", ["x", LIMIT + 1], failure="InvalidValue")
    yield case("BufferUse.ToUnits", ["x" * (LIMIT // 2 + 1), True], failure="Contract")
    data = bytes(LIMIT - 1)
    yield case("BufferUse.Grow", [data, b"!", LIMIT], data + b"!")
    yield case("BufferUse.Grow", [data, b"!!", MAX], failure="Contract")


def requests_at_zero():
    yield case("TextUse.Locate", ["a" * 8192, 0], record("Point", scalar=0, line=0, column=0))
    yield case("TextUse.Repeat", ["😀", 0], "")
    yield case("TextUse.Repeat", ["x", 1], failure="IterationLimit")
    yield case("TextUse.Edit", ["abc", -1, 0, ""], failure="Contract")
    yield case("TextUse.Edit", ["abc", 0, 0, "X"], "Xabc")
    yield case("TextUse.Replace", ["x", "x", ""], failure="IterationLimit")
    yield case("BufferUse.Change", [b"abc", 2, b"xx"], failure="Contract")
    yield case("BufferUse.Change", [b"abc", 2, b"x"], failure="IterationLimit")
    yield case("BufferUse.Change", [b"abc", 0, b"abc"], record("Patch", before=b"abc", after=b"abc"))
    yield case("BufferUse.Change", [b"abcdef", 1, b"XYZ"], record("Patch", before=b"abcdef", after=b"aXYZef"))
    yield case("BufferUse.Build", [b"abc", 1, 3], failure="IterationLimit")
    yield case("BufferUse.FromUnits", [b"a", False], failure="Contract")
    yield case("BufferUse.FromUnits", [b"AB", False], failure="IterationLimit")


def refusals(folder, chars, binary):
    source = folder / "Invalid.gv"
    probes = [
        ("", "view main(bytes data) { return Slice(data, 0, 0); }", b"GV4002"),
        ("import Give.Binary;", "bytes main(bytes data) { return ByteSlice(Slice(data, 0, 0), 0, 0); }",
         b"expects bytes, got view"),
        ("", r"char main(int n) { return '\uD800'; }", b"GV2070"),
        ("import Give.Characters;", "bool main(int n) { return IsSupplementary(n); }", b"expects char, got int"),
    ]
    for imports, body, error in probes:
        source.write_text(f"namespace Probe; {imports} public {body}\n", encoding="utf-8")
        run(LIB, "package", "--entry", "Probe.main", *binary, *chars, source, rejected=error)
    print("PASS", len(probes), "rejected source programs", flush=True)


def pack_library(folder, name, sources, *dependencies):
    # Only pack needs a project for each source. Keep the temporary projects
    # beside copies of the library fragments, as in ScalarText/check.py.
    projects = []
    for source in sources:
        if not source.with_suffix(".gv.json").is_file():
            copy = folder / name / source.name
            copy.parent.mkdir(exist_ok=True)
            copy.write_bytes(source.read_bytes())
            project = dict(schema="give.project.v3", source=copy.name)
            copy.with_suffix(".gv.json").write_text(json.dumps(project), encoding="utf-8")
            source = copy
        projects.append(source)
    return pack(folder / (name + ".module"), *dependencies, name, *projects)


def package(folder, name, cases, clients, sources, modules):
    exports = sorted({row[0] for row in cases})
    records = {entry for entry, _, value, _ in cases if isinstance(value, dict)}
    options = [arg for entry in exports for arg in ("--record-entry" if entry in records else "--entry", entry)]
    direct = run(LIB, "package", *options, *sources, *clients)
    pinned = run(LIB, "package", *options, *modules, *clients)
    if direct != pinned:
        raise AssertionError(f"{name} changed between source and pinned libraries")
    path = folder / f"{name}.json"
    path.write_bytes(pinned)
    print("PASS", name, "source and pins match for", len(exports), "entries", flush=True)
    return path


def verify(plan, group, cases, *flags):
    failures = sum(failure is not None for _, _, _, failure in cases)
    total = 0
    for mode in (["--checked"], ["--workers", "2"]):
        total += serve(plan, cases, *mode, *flags)
        print("PASS", group, *mode, *flags, len(cases), "replies including", failures, "refusals", flush=True)
    return total


def check(folder):
    chars = [CHARS / f"{name}.gv" for name in ("Characters", "Scalars", "Search", "Categories", "ClassRanges")]
    text = [HERE / f"{name}.gv" for name in ("Assembly", "Cursor", "Delimiters", "Fields", "Lines",
                                            "Ordinal", "Positions", "Spans", "Substring", "Units")]
    binary = [BINARY / f"{name}.gv" for name in ("Buffer", "Endian", "Unicode")]
    char_pin = pack_library(folder, "Give.Characters", chars)
    byte_pin = pack_library(folder, "Give.Binary", binary, *char_pin)
    text_pin = pack_library(folder, "Give.Text", text, *char_pin)
    refusals(folder, char_pin, byte_pin)
    clients = [HERE / "checks/TextUse.gv", BINARY / "checks/BufferUse.gv"]
    groups = {group.__name__: list(group()) for group in (positions, spans, operations, scalars, codecs, buffers)}
    cases = [row for rows in groups.values() for row in rows]
    core = package(folder, "library", cases, clients, [*chars, *text, *binary], [*text_pin, *byte_pin, *char_pin])
    total = verify(core, "zero quota", list(requests_at_zero()), "--iteration-limit", "0")
    # Reaching the text limit from one character needs just 21 visits.
    total += verify(core, "limits", list(limits()), "--frame-bytes", str(4 * LIMIT), "--iteration-limit", "21")
    total += verify(core, "short quota", [
        case("TextUse.Repeat", ["x", LIMIT], failure="IterationLimit"),
        case("TextUse.Replace", ["a" * 20, "a", "xy"], "xy" * 20),
        case("TextUse.Replace", ["a" * 21, "a", "xy"], failure="IterationLimit"),
    ], "--iteration-limit", "20")
    for group, rows in groups.items():
        total += verify(core, group, rows)

    # Record arrays cross module boundaries on the scalar entry profile.
    stack = ROOT / "examples/collections/Stack.gv"
    lexer = ROOT / "Experiments/SelfHosting/Lexer.gv"
    stack_pin = pack(folder / "stack", "Give.Stacks", stack)
    text.append(HERE / "Joining.gv")
    full = folder / "full"
    full.mkdir()
    full_pin = pack_library(full, "Give.Text", text, *char_pin)
    lexer_pin = pack(folder / "lexer", *char_pin, *stack_pin, *full_pin, "Frontend.Lexer", lexer)
    clients = [HERE / "checks/JoinUse.gv", HERE / "checks/Highlight.gv", BINARY / "checks/LogPacket.gv"]
    uses = [*joining(), *diagnostics(), *packets()]
    apps = package(folder, "applications", uses, clients, [*chars, *text, *binary, stack, lexer],
                   [*lexer_pin, *full_pin, *stack_pin, *byte_pin, *char_pin])
    total += verify(apps, "applications", uses)
    run(LIB, "package", "--entry", "Highlight.FirstIssue", *lexer_pin, *text_pin, *stack_pin, *char_pin,
        clients[1], rejected=b"Stale pin for module 'Give.Text'")
    print("PASS stale text dependency refused")
    print("PASS", total, "text and binary replies")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give-text-") as tmp:
        check(Path(tmp))
