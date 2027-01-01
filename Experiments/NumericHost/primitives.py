# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-check checked scalar values and both generated images against Python integers."""

from hashlib import sha256
import json
import random
import shutil


# Keep one kernel per declared width. Combine dormant branches with failing
# alternatives so that a lowered switch cannot evaluate both sides eagerly.
OPERATIONS = (
    "a+b", "a-b", "a*b", "a/b", "a%b", "a<<i", "a>>i", "a>>>i",
    "RotateLeft(a,i)", "RotateRight(a,i)", "a.WithBit(i,p.set)", "a.WithBit(^i,p.set)",
    "(T)a[i]", "(T)a[^i]", "if(a<b){(T)1}else{(T)0}", "if(a>=b){(T)1}else{(T)0}",
    "if(a>b){(T)1}else{(T)0}", "if(a<=b){(T)1}else{(T)0}", "~a ^ b", "a & b", "a | b"
)


def word_source(name):
    choices = "\n".join(f"    if (p.op == {op}) {{ return {expr}; }}" for op, expr in enumerate(OPERATIONS))
    return """record Pair { T a; T b; int index; int op; bit set; }
public T main(Pair p) {
    var a = p.a;
    var b = p.b;
    var i = p.index;
""".replace("T", name) + choices.replace("(T)", f"({name})") + """
    return a;
}
"""


def word_rows(width, signed):
    mask = (1 << width) - 1
    lo, hi = (-(1 << (width - 1)), mask >> 1) if signed else (0, mask)

    def bits(v):
        raw = v & mask
        return raw - (1 << width) if raw > hi else raw

    def expected(a, b, i, op, value):
        if op in (3, 4) and b == 0:
            return "2,0"
        if 5 <= op <= 13 and not 0 <= (width - i if op in (11, 13) else i) < width:
            return "3,0"
        # Give truncates integer division toward zero. Avoid floating point.
        q = 0 if not b else abs(a) // abs(b) * (-1 if (a < 0) != (b < 0) else 1)
        raw = a & mask
        j = width - i if op in (11, 13) else i
        v = (lambda: a + b, lambda: a - b, lambda: a * b,
             lambda: q, lambda: a - q * b, lambda: bits(a << i), lambda: a >> i,
             lambda: bits(raw >> i), lambda: bits(raw << i | raw >> (width - i)),
             lambda: bits(raw >> i | raw << (width - i)),
             lambda: bits(raw & ~(1 << j) | value << j), lambda: bits(raw & ~(1 << j) | value << j),
             lambda: raw >> j & 1, lambda: raw >> j & 1, lambda: int(a < b), lambda: int(a >= b),
             lambda: int(a > b), lambda: int(a <= b), lambda: bits(~a ^ b), lambda: a & b, lambda: a | b)[op]()
        return f"0,{v}" if lo <= v <= hi else "1,0"

    rng = random.Random(width + signed)
    limits = sorted({lo, hi, lo+1, hi-1, max(lo, -1), 0, 1, 2, hi // 2, 1 << (width - 2)})
    for op in range(len(OPERATIONS)):
        if 5 <= op <= 13:
            samples = [(a, hi, i, v) for a in (lo, hi, 0, 1)
                       for i in [-(2**31), -1, *range(width+2), 2**31-1] for v in (0, 1)]
        else:
            samples = [(a, b, -1, 0) for a in limits for b in limits]
        samples += [(rng.randint(lo, hi), rng.randint(lo, hi), rng.randrange(width), rng.getrandbits(1))
                    for _ in range(64)]
        if width == 64 and op == 2:
            # A wrapped product can look like a valid zero. Follow overflow
            # with a real zero and exercise either operand as the multiplier.
            half = 1 << 32
            if signed:
                pairs = [(3_037_000_499, 3_037_000_499), (3_037_000_500, 3_037_000_500),
                         (0, half), (-(1 << 31), half), (-(1 << 31), half + 1),
                         (1 << 31, half), (7, hi // 7)]
            else:
                pairs = [(half - 1, half + 1), (half, half), (0, half),
                         (half + 1, half), (half - 1, half)]
            for a, b in pairs:
                samples.append((a, b, -1, 0))
                if a != b:
                    samples.append((b, a, -1, 0))
        for a, b, i, v in samples:
            yield f"{a},{b},{i},{op},{v}", expected(a, b, i, op, v)
    # Arity and declared leaf checks apply even to ignored inputs.
    for bad in (hi+1, lo-1):
        yield f"1,{bad},0,99,1", "5,0"
    yield "1,0,-1,99,2", "5,0"
    yield f"+{hi},0,-1,99,1", f"0,{hi}"
    yield f"0,{hi},0,2,0", "0,0"


def words(compile_source):
    for name, width in (("sbyte", 8), ("byte", 8), ("short", 16), ("ushort", 16),
                        ("int", 32), ("uint", 32), ("long", 64), ("ulong", 64)):
        signed = name in ("sbyte", "short", "int", "long")
        compile_source(name, word_source(name), list(word_rows(width, signed)),
                       [name, name, "int", "int", "bit"], name)


def conversions(compile_source):
    maximum = (1 << 64) - 1
    numbers = [0, 1, 2, 127, 128, 255, 256, 32767, 32768, 65535, 65536,
               (1 << 31) - 1, 1 << 31, (1 << 32) - 1, 1 << 32, (1 << 63) - 1, 1 << 63, maximum]
    # A raw ulong with bit 63 set is never a negative signed operand.
    casts = ("bit", "sbyte", "byte", "short", "ushort", "int", "uint", "long")
    limits = (1, 127, 255, 32767, 65535, (1 << 31) - 1, (1 << 32) - 1, (1 << 63) - 1)
    body = ["record Cast { ulong n; int which; long m; }", "public ulong main(Cast p) {"]
    rows = []
    for op, (name, limit) in enumerate(zip(casts, limits)):
        body.append(f"    if(p.which=={op}) {{return (ulong)({name})p.n;}}")
        for n in numbers:
            rows.append((f"{n},{op},-1", f"0,{n}" if n <= limit else "1,0"))
    body.extend(["    if(p.which==8) { return (ulong)p.m; }",
                 "    if(p.which==9) { return 0xFFFF_FFFF_FFFF_FFFFUL; }",
                 "    return (ulong)(char)p.n;", "}"])
    for m in (-(1 << 63), -1, 0, 1, (1 << 63) - 1):
        rows.append((f"{maximum},8,{m}", "1,0" if m < 0 else f"0,{m}"))
    rows += [("0,9,0", f"0,{maximum}"), ("0,10,0", "0,0"), (f"{maximum},10,0", "5,0"),
             ("18446744073709551616,9,0", "5,0"), ("-1,9,0", "5,0"), ("+0,9,-0", f"0,{maximum}"),
             ("0,9,9223372036854775808", "5,0"), ("0,9,-9223372036854775809", "5,0")]
    compile_source("Conversions", "\n".join(body), rows, ["ulong", "int", "long"], "ulong")

    scalars = [-1, 0, 1, 0xd7ff, 0xd800, 0xdfff, 0xe000, 0x1f3b8, 0x10ffff, 0x110000, (1 << 63) - 1]
    def scalar(n):
        return 0 <= n <= 0x10ffff and not 0xd800 <= n <= 0xdfff
    # A malformed host cell is always invalid. A cast on the unselected
    # branch never runs. The numeric transport uses scalar code points.
    rows = []
    for c in scalars:
        for n in scalars:
            for take in (0, 1):
                answer = n if take else c
                rows.append((f"{c},{n},{take}", f"0,{answer}" if scalar(c) and scalar(answer) else "5,0"))
    compile_source("Characters", """record Choice { char c; long n; bool take; }
public char main(Choice p) { return if (p.take) { (char)p.n } else { p.c }; }
""", rows, ["char", "long", "bool"], "char")

    rows = []
    for n in numbers:
        for index in numbers + [63, 64, 65]:
            for from_end in (0, 1):
                k = 64 - index if from_end else index
                rows.append((f"{n},{index},{from_end}", f"0,{(n >> k) & 1}" if 0 <= k < 64 else "3,0"))
    compile_source("Positions", """record Read { ulong value; ulong index; bool last; }
public bit main(Read p) { return if(p.last) {p.value[^p.index]} else {p.value[p.index]}; }
""", rows, ["ulong", "ulong", "bool"], "bit")

    # A wide index must not wrap to ^1. A demanded replacement still runs
    # before the position check, even when the index cannot select a bit.
    compile_source("EndOrder", """record Write { ulong index; int divisor; bool change; }
public byte main(Write p) {
    var value = (byte)128;
    if (p.change) { value[^p.index] = (bit)(2 / p.divisor); }
    return value;
}
""", [
        ("1,3,1", "0,0"),
        ("0,2,1", "3,0"),
        ("9,2,1", "3,0"),
        ("4294967297,0,0", "0,128"),
        ("4294967297,0,1", "2,0"),
        ("4294967297,1,1", "1,0"),
        ("4294967297,2,1", "3,0"),
        ("9223372036854775809,2,1", "3,0"),
        ("18446744073709551615,2,1", "3,0"),
        ("8,2,1", "0,129"),
    ], ["ulong", "int", "bool"], "byte")

    # A failed replacement is observed before WithBit checks an otherwise
    # invalid position. The choice keeps this entire data dependency dormant.
    rows = []
    for index in (-(1 << 31), -1, 0, 7, 8, (1 << 31) - 1):
        for divisor in (0, 1, 2, 3):
            for change in (0, 1):
                if not change:
                    expected = "0,128"
                elif divisor == 0:
                    expected = "2,0"
                elif divisor == 1:
                    expected = "1,0"
                elif not 0 <= index < 8:
                    expected = "3,0"
                else:
                    expected = f"0,{128 & ~(1 << index) | (2 // divisor << index)}"
                rows.append((f"{index},{divisor},{change}", expected))
    compile_source("Order", """record Write { int index; int divisor; bool change; }
public byte main(Write p) {
    var value = (byte)128;
    if (p.change) { value[p.index] = (bit)(2 / p.divisor); }
    return value;
}
""", rows, ["int", "int", "bool"], "byte")

    # The minimum divided by -1 overflows at short width, but its remainder
    # is zero. Neither operation is needed until both guards have succeeded.
    compile_source("GuardedDivision", """record Request {
    bool enabled; byte mask; int index; bool remainder; short value; short divisor;
}
public long main(Request p) {
    var result = if (p.remainder) { p.value % p.divisor } else { p.value / p.divisor };
    return if (p.enabled) {
        Require(p.mask[p.index] == 1, (long)result)
    } else {
        (long)p.value
    };
}
""", [
        ("0,128,8,0,-32768,0", "0,-32768"),     # Skip both the index and divisor.
        ("1,128,8,0,-32768,0", "3,0"),          # Fault in the predicate.
        ("1,128,0,0,-32768,0", "4,0"),          # False predicate.
        ("1,128,7,0,-32768,0", "2,0"),
        ("1,128,7,1,-32768,0", "2,0"),
        ("1,128,7,0,-32768,-1", "1,0"),         # Widening the result is too late.
        ("1,128,7,1,-32768,-1", "0,0"),
        ("1,128,7,0,-32767,-1", "0,32767"),
        ("1,128,7,0,-32768,3", "0,-10922"),
        ("1,128,7,1,-32768,3", "0,-2"),
        ("0,128,8,0,-32768,32768", "5,0"),      # Even a skipped cell must fit.
        ("1,1,0,0,-32768,1", "0,-32768"),
    ], ["bool", "byte", "int", "bool", "short", "short"], "long")


def nested(compile_source):
    rows = []
    for value in (0, 1, 43, 128, 255):
        for count in (-1, 0, 1, 2, 7, 8, 9, 200):
            # Rebuild a growing low prefix one bit at a time, in a
            # fresh inner loop. The ninth visit demands a bad position.
            outcome = f"0,{value & ((1 << max(0,count)) - 1)}" if count <= 8 else "3,0"
            rows.append((f"{value},{count}", outcome))
    compile_source("Nested", """record Request { byte word; int count; }
public byte main(Request p) {
    var result = (byte)0;
    for (var i=0; i<p.count; i++) {
        var prefix = (byte)0;
        for (var j=0; j<i+1; j++) { prefix[j] = p.word[j]; }
        result = prefix;
    }
    return result;
}
""", rows, ["byte", "int"], "byte")


def shuffles(folder, source, library, run, deploy, require, native):
    """Keep the signed ID as a bit pattern. No sibling checkout is needed."""
    def signed(n):
        return (n + (1 << 63)) % (1 << 64) - (1 << 63)

    def transpose(n):
        # Column-major walk over an 8 by 8 matrix of bits, starting at the LSB.
        columns = [f"{n & ((1 << 64) - 1):064b}"[::-1][i::8] for i in range(8)]
        return signed(int("".join(columns)[::-1], 2))

    rng = random.Random(707)
    values = [0, -1, -(1 << 63), (1 << 63) - 1]
    values += [signed(1 << i) for i in range(64)] + [signed(~(1 << i)) for i in range(64)]
    values += [signed(rng.getrandbits(64)) for _ in range(4096)]
    require(all(transpose(transpose(n)) == n for n in values), "Reference transpose")
    rows = [(str(n), f"0,{transpose(n)}") for n in values]
    for name, codec, schema in [("Original", source, "give.numeric.v1"),
                                ("Indexed", source / "primitives", "give.numeric.v2")]:
        work = folder / name
        work.mkdir()
        for path in (codec / "Codec.gv", source / "Bits.gv"):
            shutil.copyfile(path, work / path.name)
            (work / (path.name + ".json")).write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
        module = work / "ids.json"
        module.write_bytes(run("dotnet", library, "pack", "Incursa.Ids", work / "Codec.gv"))
        pin = sha256(module.read_bytes()).hexdigest()
        plan = work / (name + ".json")
        plan.write_bytes(run("dotnet", library, "link", module, pin, work / "Bits.gv"))
        report = json.loads(run("dotnet", library, "explain-plan", plan))
        if name == "Indexed":
            dynamic = {c["operation"] for c in report["numeric"]["checks"] if not c["proven"]}
            require({"BitAt", "WithBit"} <= dynamic, "Missing typed bounds in the loop")
        deploy(work, plan, rows, ["long"], native, schema)
        if name == "Original":
            # Pin the Give plan and keep the original v1 CIL and Wasm digests.
            manifest = json.loads((work / "jit" / "api.json").read_bytes())
            require(manifest["planSha256"] == "e29a47c4092266a662dc19d217af9b6fe830be7a2c27e71cae54386192b9bdce"
                    and manifest["assemblySha256"] == "17f61f511ddea77e7b689cd85218a9dc5f01ef794a7f889df2472d13405a3da6"
                    and manifest["wasmSha256"] == "ecd854460dfcc5ed4f7917d9626237bdaa97823b4195659663ebd5c13b265dba",
                    "Changed original FastId artifacts")
