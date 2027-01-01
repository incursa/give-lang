# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source fixtures and direct Python expectations. No emitted plan is used here."""

import base64
from dataclasses import dataclass
from pathlib import Path
import random
import re

SEED = 20261212
LIMIT = 1 << 20
MIN, MAX = -(1 << 31), (1 << 31) - 1
# Python's default strip drops U+0085 and misses U+FEFF.
SPACE = ("\t\n\v\f\r \u00a0\u1680" + "".join(map(chr, range(0x2000, 0x200b)))
         + "\u2028\u2029\u202f\u205f\u3000\ufeff")
SAMPLES = ["", "\r\n", "\ufeff é \r\ne\u0301\n é\r\n\t\r", "😀\n\ue000\r😀\n\u0085\u2028",
           "A\0x\rB\nA\0x\n", "  one  \n two\r\nthree\rfour\n five"]


@dataclass(frozen=True)
class Case:
    text: str
    result: str | None
    failure: str | None = None   # operation that must fail
    read: str | None = None      # expected supplier terminal state
    rate: str = "13"
    fail: bool = False
    delay: int = 10


@dataclass(frozen=True)
class Program:
    name: str
    source: str
    cases: list[Case]
    legacy: bool = False


def units(s):
    return len(s.encode("utf-16-be")) // 2


def lines(s):
    return re.split(r"\r\n|[\r\n]", s)


def clean(s):
    return [line for item in lines(s) if (line := item.strip(SPACE))]


def distinct(items):
    return list(dict.fromkeys(items))


def ordered(items):
    return sorted(items, key=lambda item: item.encode("utf-16-be"))


def i32(n):
    return (n - MIN) % (1 << 32) + MIN


def arithmetic(a, op, b):
    if op == "+":
        return i32(a + b)
    if op == "-":
        return i32(a - b)
    if op == "*":
        return i32(a * b)
    # Avoid Python floor division on negative operands. Remainder uses the
    # mathematical quotient, even when MIN / -1 overflows the signed result.
    q = abs(a) // abs(b)
    if (a < 0) != (b < 0):
        q = -q
    if op == "/":
        return i32(q)
    if op == "%":
        return a - q * b
    raise ValueError(op)


def legacy_examples():
    def enc(s):
        return base64.b64encode(s.encode()).decode("ascii")

    def hexed(s):
        return s.encode().hex()
    rules = {
        "hex": (str, hexed),
        "unhex": (hexed, str),
        "base64": (str, enc),
        "unbase64": (enc, str),
        "base64-to-hex": (enc, hexed),
        "hex-to-base64": (hexed, enc),
        "reverse": (str, lambda s: "\n".join(reversed(lines(s)))),
        "clean": (str, lambda s: "\n".join(clean(s))),
        "unique": (str, lambda s: "\n".join(distinct(clean(s)))),
        "sort-all": (str, lambda s: "\n".join(ordered(clean(s)))),
        "sort": (str, lambda s: "\n".join(ordered(distinct(clean(s))))),
    }
    folder = Path(__file__).resolve().parents[1] / "Text" / "examples"
    for name, (input_of, output_of) in rules.items():
        cases = [Case(input_of(s), output_of(s)) for s in SAMPLES[:4]]
        yield Program("legacy-" + name, (folder / (name + ".msf")).read_text(encoding="utf8"), cases, True)


def data_examples():
    folder = Path(__file__).resolve().parents[1] / "Data" / "examples"

    def example(name, cases):
        return Program(name, (folder / (name + ".msf")).read_text(encoding="utf8"), cases)

    yield example("inventory", [Case(s, str(len(distinct(clean(s))))) for s in SAMPLES])
    yield example("hex", [Case(s, str(len(s.encode())) + "\n" + s.encode().hex()) for s in SAMPLES])
    for serial in (False, True):
        cases = []
        for n, rate in [(4, "13"), (9, "unused"), (10, "13"), (11, "-7"), (MIN, "0"), (MAX, str(MAX))]:
            retail = n < 10
            amount = n * (12 if retail else int(rate) + 1)
            cancel = retail and not serial
            cases.append(Case(str(n), str(i32(amount)), read="canceled" if cancel else "ok",
                              rate=rate, delay=900 if cancel else 10))
        cases.append(Case("10", None, "ParseInt", "ok", "01"))
        cases.append(Case("10", None, "ReadText", "failed", fail=True))
        if serial:
            cases.append(Case("4", None, "ReadText", "failed", fail=True))
        else:
            # A zero-delay failure is already settled when demand disappears.
            # Publication survives, but the enclosing run still fails at drain.
            cases.append(Case("4", "48", "ReadText", "failed", fail=True, delay=0))
        yield example("serial" if serial else "quote", cases)


def generated_lines(rng):
    # Two arms deliberately share input. Only the selected representation is needed.
    transforms = {
        "TrimLines": lambda xs: [x.strip(SPACE) for x in xs],
        "NonEmpty": lambda xs: [x for x in xs if x],
        "Distinct": distinct,
        "Reverse": lambda xs: xs[::-1],
        "Sort": ordered,
    }
    for i, threshold in enumerate([1, 2, 3, 4, 5, 6]):
        ops = rng.sample(list(transforms), 4)
        factor = (-17, 5, 1234567890)[i % 3]
        body = "\n".join(f"    var row{k+1} = {op}(row{k});" for k, op in enumerate(ops))
        source = f"""text main(text source) {{
    var row0 = SplitLines(source);
{body}
    var count = Count(row4);
    var combined = JoinLines(row4);
    var report = Measure(count, combined);
    return report;
}}
text Measure(int n, text value) {{
    if (n < {threshold}) {{
        var width = Length(value);
        var shortScore = width + n * {factor};
        var shortText = FormatInt(shortScore);
        return shortText;
    }} else {{
        var buffer = Utf8(value);
        var size = ByteCount(buffer);
        var longScore = (size - n) * {factor};
        var longText = FormatInt(longScore);
        return longText;
    }}
}}
"""
        rows = [rng.choice(["🍎", " z ", "a", "\ue000", "é", "e\u0301", ""]) for _ in range(12)]
        cases = []
        for s in [*SAMPLES, "\r\n".join(rows), "\n".join(map(str, range(8)))]:
            items = lines(s)
            for op in ops:
                items = transforms[op](items)
            n = len(items)
            value = "\n".join(items)
            score = units(value) + n * factor if n < threshold else (len(value.encode()) - n) * factor
            cases.append(Case(s, str(i32(score))))
        yield Program(f"measure-{i}", source, cases)


def numbers(rng):
    for i, (op, operand) in enumerate([("+", 1), ("-", 1), ("*", -7), ("/", -1), ("%", -1),
                                       ("/", 3), ("%", -3), ("/", 0), ("%", 0)]):
        source = f"""text main(text source) {{
    var n = ParseInt(source);
    var x = Calc(n);
    var result = FormatInt(x);
    return result;
}}
int Calc(int a) {{ var b = {operand}; var value = a {op} b; return value; }}
"""
        cases = []
        for x in [MIN, -7, 0, 7, MAX, rng.randint(MIN, MAX)]:
            if operand == 0:
                cases.append(Case(str(x), None, "Div" if op == "/" else "Mod"))
            else:
                cases.append(Case(str(x), str(arithmetic(x, op, operand))))
        yield Program(f"arithmetic-{i}", source, cases)

    source = "text main(text source){var n=ParseInt(source);var x=FormatInt(n);return x;}"
    invalid = ["", "00", "01", "-0", "+1", " 1", "1\n", "١", "１", "1\0", "2147483648", "-2147483649"]
    yield Program("decimal", source, [Case(s, None, "ParseInt") for s in invalid])


def controls():
    yield Program("identity", "text main(text source){return source;}",
                  [Case(s, s) for s in [*SAMPLES, "x" * 98 + "😀abc", "x" * 99 + "😀"]])
    for serial in (False, True):
        # An unconditional serial helper owes completion even if its output is unused.
        keyword = "serial " if serial else ""
        source = f"""text main(text source) {{
    var ignored = Validate(source);
    var answer = Trim(source);
    return answer;
}}
{keyword}text Validate(text data) {{
    var n = ParseInt(data);
    return data;
}}
"""
        yield Program("unused-serial" if serial else "unused-parallel", source, [
            Case("7", "7"), Case("bad", None, "ParseInt") if serial else Case("bad", "bad")])

    yield Program("guarded", """text main(text source) {
    var n = Length(source);
    if (n) { var value = ParseInt(source); var result = FormatInt(value); return result; }
    else { return source; }
}""", [Case("", ""), Case("8", "8"), Case("x", None, "ParseInt")])
    yield Program("text-limit", """text main(text source) {
    var both=Concat(source, source); var n=Length(both); var out=FormatInt(n); return out;
}""", [Case("😀" * (LIMIT // 4), str(LIMIT)), Case("😀" * (LIMIT // 4) + "x", None, "Concat")])
    yield Program("lines-limit", """text main(text source) {
    var xs=SplitLines(source); var n=Count(xs); var out=FormatInt(n); return out;
}""", [Case("\n" * 65535, "65536"), Case("\n" * 65536, None, "SplitLines")])
    yield Program("bad-bytes", """text main(text source) {
    var buf=Unhex(source); var str=DecodeUtf8(buf); var n=Length(str); var out=FormatInt(n); return out;
}""", [Case("eda080", None, "DecodeUtf8"), Case("zz", None, "Unhex"), Case("f09f9880", "2")])


def branching():
    # The same predicate controls three different Select result types.
    source = """text main(text source) {
    var items = SplitLines(source);
    var n = Count(items);
    var rows = Order(n, items);
    var joined = JoinLines(rows);
    var buf = Utf8(joined);
    var bytes = Pack(n, buf);
    var total = ByteCount(bytes);
    var answer = Price(n, total);
    var formatted = FormatInt(answer);
    return formatted;
}
lines Order(int n, lines xs) {
    if (n < 3) { var rev = Reverse(xs); return rev; }
    else { var distinct = Distinct(xs); return distinct; }
}
bytes Pack(int n, bytes data) {
    if (n < 3) { var doubled = ConcatBytes(data, data); return doubled; }
    else { return data; }
}
int Price(int n, int size) {
    if (n < 3) { var bit = size + n; return bit; }
    else { var sum = size * n; return sum; }
}
"""
    cases = []
    for text in [*SAMPLES, "🍎\rB", "A\rA\rA"]:
        rows = lines(text)
        n = len(rows)
        content = "\n".join(reversed(rows) if n < 3 else distinct(rows))
        size = len(content.encode())
        cases.append(Case(text, str(2 * size + n if n < 3 else size * n)))
    yield Program("select-kinds", source, cases)

    yield Program("guarded-read", """text main(text source) {
    var n = Length(source);
    if (n) { var rate = ReadText(input.rate); return rate; }
    else { return source; }
}""", [Case("", "", read="skipped", fail=True), Case("x", "13", read="ok"),
       Case("x", None, "ReadText", "failed", fail=True)])

    # Choosing the local path drops only one of two consumers of the read.
    yield Program("shared-read", """text main(text source) {
    var rate = ReadText(input.rate);
    var n = Length(source);
    var chosen = Pick(n, rate, source);
    var both = Concat(chosen, rate);
    return both;
}
text Pick(int n, text rate, text local) {
    if (n) { return local; } else { return rate; }
}""", [Case("x", "x13", read="ok"), Case("", "1313", read="ok"),
       Case("x", None, "ReadText", "failed", fail=True)])

    # A failed validation hidden inside a serial helper must reach its caller.
    yield Program("serial-guard", """text main(text source) {
    var n = Length(source);
    if (n) { var value = Validate(source); return value; }
    else { return source; }
}
serial text Validate(text data) {var num=ParseInt(data);return data;}
""", [Case("", ""), Case("23", "23"), Case("-0", None, "ParseInt")])


def programs():
    rng = random.Random(SEED)
    yield from generated_lines(rng)
    yield from numbers(rng)
    yield from controls()
    yield from branching()
    yield from data_examples()
    yield from legacy_examples()
