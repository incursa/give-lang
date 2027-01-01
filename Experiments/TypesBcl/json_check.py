# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the Give hex and JSON string libraries over ordinary module boundaries."""
from hashlib import sha256
import json
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from Binary.check import LIB, run, serve

ROOT = Path(__file__).resolve().parent
RADIX = ROOT / "Radix" / "Radix.gv"
HEX = ROOT / "Radix" / "Hex.gv"
JSON = ROOT / "Json" / "JsonStrings.gv"
CALLER = ROOT / "Json" / "LabelLine.gv"


def escaped(text):
    return json.dumps(text, ensure_ascii=False)


def hex_cases():
    rng = Random(130735)
    for code in [*range(128), 0x2600, 0x10437, 0xff41, 0x10ffff]:
        c = chr(code)
        expected = int(c, 16) if c in "0123456789abcdefABCDEF" else -1
        yield "Give.Radix.HexValue", [c], expected

    def read(text, offset, width, value):
        answer = None if width not in range(1, 17) else dict(
            type="ParsedHexWord", fields=dict(ok=value is not None, value=str(value or 0)))
        return "Give.Radix.ReadHexWord", [text, offset, width], answer

    for width in (-2147483648, -1, 0, *range(1, 17), 17, 2147483647):
        for n in [0, 1, 15, 16, 255, 256, 2**53 + 1, 2**63, 2**64 - 1, rng.getrandbits(64)]:
            expected = format(n, "x").zfill(width) if 0 <= width <= 16 else None
            yield "Give.Radix.FormatHexUInt64", [n, width], expected
        if width not in range(1, 17):
            yield read("1" * 16, 0, width, None)
            continue
        for n in [0, 16**width - 1, rng.randrange(16**width)]:
            word = format(n, "x").zfill(width)
            for spelling in (word, word.upper()):
                yield read("🚲|" + spelling + "?", 2, width, n)
                yield read("0" + spelling, 1, width, n)
                yield read(spelling[:-1], 0, width, None)
        for i in range(width):
            for invalid in "x+_ \0Ｆé":
                yield read("0" * i + invalid + "4" * (width - i - 1), 0, width, None)
    for start in (-2147483648, -1, 1, 4, 2147483647):
        yield read("0000", start, 4, None)


def escape_cases():
    def read(text, offset=0, point=None, width=0):
        item = dict(type="EscapeRead",
                    fields=dict(ok=point is not None, symbol=point if point is not None else "\0", width=str(width)))
        return "Give.Json.ReadEscape", [text, offset], item

    for simple in '"\\/bfnrt':
        literal = "\\" + simple
        yield read("🚲" + literal + "more", 1, json.loads('"' + literal + '"'), 2)
    for point in [0, 1, 31, 32, 92, 0x7ff, 0x800, 0xd7ff, 0xe000, 0xffff, 0x10000, 0x10437,
                  0x1f6b2, 0x10ffff, *range(0, 0x110000, 991)]:
        if 0xd800 <= point <= 0xdfff:
            continue
        symbol = chr(point)
        units = symbol.encode("utf-16-be").hex()
        spelling = "".join("\\u" + units[i:i+4].upper() for i in range(0, len(units), 4))
        yield read(spelling + "!", 0, symbol, len(spelling))
        yield read("x\0" + spelling.lower(), 2, symbol, len(spelling))
    for chunk in (r"\ud800\udc00", r"\udBfF\udFff"):
        for end in range(len(chunk)):
            yield read(chunk[:end])
        for i in range(len(chunk)):
            yield read(chunk[:i] + "#" + chunk[i+1:])
    for start in (-2147483648, -1, 1, 2, 2147483647):
        yield read(r"\n", start)
    for bad in ("a", "/", r"\0", r"\a", r"\v", r"\x20", r"\U00000000", r"\u{20}",
                r"\ud800\udbff", r"\udc00\ud800", r"\udfff", r"\udbff\ue000", r"\ud800\ud7ff"):
        yield read(bad)


def json_cases():
    def parse(token, value=None, error=-1):
        return ("Give.Json.TryParseString", [token],
                dict(type="ParsedString", fields=dict(ok=error < 0, value=value or "", error=str(error))))

    rng = Random(2290)
    alphabet = [chr(n) for n in range(128)] + list("𐐷𝄞🚲Ω🇧🇷𐀀\uffff\U0010ffff\u0301\u2028\u2029\\\"\n")
    texts = ["", "".join(alphabet), " a/b\t", "\0", "a" * 2048 + "😀", "🛬a\r\nZ",
             "ab\n\\\t" * 129, "🚲" * 500] + [
                 "".join(rng.choices(alphabet, k=rng.randrange(90))) for _ in range(128)]
    for text in texts:
        quoted = escaped(text)
        yield "Give.Json.Quote", [text], quoted
        yield "Give.Json.Escape", [text], quoted[1:-1]
        yield parse(quoted, text)
        yield parse(json.dumps(text, ensure_ascii=True), text)
        yield "LabelLine.main", [quoted], '{"id":"000000000000002a","label":' + quoted + "}"
    yield parse(r'"\/"', "/")
    for char in map(chr, range(32)):
        yield parse('"🚲' + char + '"', error=2)
    for token, error in [("", 0), ("null", 0), ("  \"abc\"", 0), ('"', 1), ('"open', 5),
                         ('"hello" ', 7), ('"x""y"', 3), ('"🚲"x', 3), ('"x\\', 2),
                         ('"a\\"', 4), (r'"\u0000', 7)]:
        yield parse(token, error=error)
        yield "LabelLine.main", [token], None
    for invalid in [r"\x20", r"\v", r"\u12a", r"\udead", r"\udbff", r"\udabc\uabcd", r"\uDE𐐷f",
                    r"\ud800\ud80", r"\u+123", r"\ud800\ud800𐐷", r"\q", r"\u12A０"]:
        token = '"𝄞\\n!' + invalid + '"'
        yield parse(token, error=5)
        yield "LabelLine.main", [token], None
    for n in [0, 1, 0x2a, 2**53 + 1, 2**64 - 1]:
        yield "LabelLine.Label", [n, "\0" + chr(0x10000)], json.dumps(
            dict(id=format(n, "016x"), label="\0" + chr(0x10000)), ensure_ascii=False, separators=(",", ":"))


def limits(first):
    # The last scalar is a supplementary character. A token needs one more
    # visit for its closing quote. A surrogate pair needs two four-digit scans.
    long_text = "a" * 65536 + "𐐷"
    token = escaped(long_text)
    for name, text, visits, want in [
        ("Quote", long_text, 65537, token),
        ("TryParseString", token, 65538, long_text),
        ("TryParseString", r'"\uD800\uDC00"', 10, chr(65536)),
    ]:
        command = ["dotnet", LIB, "component", "run", "Give.Json." + name, *first, "--iteration-limit"]
        data = escaped(text).encode()
        result = json.loads(run(*command, str(visits), JSON, "-", data=data))
        if name == "TryParseString":
            result = result["fields"]["value"]
        if result != want:
            raise AssertionError((name, visits, "partial result"))
        run(*command, str(visits - 1), JSON, "-", data=data, reject=b"iteration quota")
    print("PASS exact visit limits, supplementary scalar and surrogate pair")


def run_cases(folder):
    rows = [*hex_cases(), *escape_cases(), *json_cases()]
    products = ("ReadHexWord", "ReadEscape", "TryParseString")
    entries = [arg for fn in sorted({name for name, _, _ in rows})
               for arg in ("--record-entry" if fn.endswith(products) else "--entry", fn)]
    plan = folder / "checked.json"
    plan.write_bytes(run("dotnet", LIB, "package", *entries, RADIX, HEX, JSON, CALLER))
    serve(plan, rows)
    module = folder / "radix.json"
    module.write_bytes(run("dotnet", LIB, "pack", "Give.Radix", HEX, RADIX))
    first = ["--module", module, sha256(module.read_bytes()).hexdigest()]
    limits(first)
    strings = folder / "strings.json"
    strings.write_bytes(run("dotnet", LIB, "pack", *first, "Give.Json", JSON))
    second = ["--module", strings, sha256(strings.read_bytes()).hexdigest()]
    clients = ["--entry", "LabelLine.main", "--entry", "LabelLine.Label"]
    linked = run("dotnet", LIB, "package", *clients, *second, *first, CALLER)
    source = run("dotnet", LIB, "package", *clients, CALLER, RADIX, HEX, JSON)
    if linked != source:
        raise AssertionError("Pinned JSON changed the caller")
    for i in range(2):
        options = first + second
        options[i * 3 + 2] = "0" * 64
        run("dotnet", LIB, "package", *clients, *options, CALLER, reject=b"pin")
    output = folder / "labels.json"
    output.write_bytes(linked)
    serve(output, [row for row in rows if row[0].startswith("LabelLine.")])
    for imports in (first + second, ["--source", JSON, "--source", HEX, "--source", RADIX]):
        run("dotnet", LIB, "component", "test", "LabelLine.main", *imports, CALLER)


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        run_cases(Path(work))
