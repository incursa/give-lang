# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check fixed-width Give operations against integers and bit strings in Python."""


def check_words(compare, wrapping):
    types = (("sbyte", "byte"), ("short", "ushort"), ("int", "uint"), ("long", "ulong"))
    for width, pair in zip((8, 16, 32, 64), types):
        for signed, kind in zip((True, False), pair):
            modulus = 1 << width
            sign = modulus >> 1
            raw = sign | 37
            word = raw - modulus if signed else raw
            # The literal always has its top bit set. The cursor moves through
            # every bit and the inverse index addresses the same position.
            source = '''namespace Words;
import Give.Console;
public int main(int start) {
    var x = (WORD)PATTERN;
    for (var p = start; p < WIDTH; p++) {
        var a = x << p;
        var b = x >> p;
        var c = x >>> p;
        var d = RotateLeft(x, p);
        var e = RotateRight(x, p);
        var flipped = x.WithBit(^(WIDTH - p), ~x[p]);
        Console.WriteLine($"{a} {b} {c} {d} {e} {x[^(WIDTH - p)]} {flipped}");
    }
    Console.WriteLine($"End {x.WithBit(start, 0)}");
    return 0;
}
'''.replace("WORD", kind).replace("WIDTH", str(width)).replace("PATTERN", str(word) + ("UL" if word > 2**63 - 1 else ""))

            def value(bits):
                n = int(bits, 2)
                return n - modulus if signed and n >= sign else n

            bits = format(raw, f"0{width}b")
            out = ""
            for p in range(width):
                left = bits[p:] + "0" * p
                right = (bits[0] if signed else "0") * p + bits[:width - p]
                logical = "0" * p + bits[:width - p]
                rol = bits[p:] + bits[:p]
                ror = bits[width - p:] + bits[:width - p]
                bit = int(bits[-p - 1])
                toggled = bits[:width - 1 - p] + str(1 - bit) + bits[width - p:]
                out += " ".join(map(str, (value(left), value(right), value(logical),
                                          value(rol), value(ror), bit, value(toggled)))) + "\n"
            out += f"End {word - 1}\n"
            compare("Word" + kind, source, [(["0"], b"", 0, out, ""),
                                            (["-1"], b"", 1, "", "Bounds"),
                                            ([str(width)], b"", 1, "", "Bounds")])

    compare("Casts", '''namespace Casts;
import Give.Console;
public int main(int n) {
    Console.WriteLine($"Byte {Recover((byte)n, (byte)0)}");
    Console.WriteLine($"Bit {Recover((bit)n, (bit)0)}");
    Console.WriteLine($"Long {Recover((ulong)n, 42UL)}");
    Console.WriteLine($"Letter {(char)n}");
    return 0;
}
''', [([str(n)], b"", int(bad), f"Byte {n if 0 <= n < 256 else 0}\n"
         f"Bit {n if n in (0, 1) else 0}\nLong {42 if n < 0 else n}\n" +
         ("" if bad else f"Letter {chr(n)}\n"), "InvalidValue" if bad else "")
      for n, bad in [(-1, True), (0, False), (1, False), (255, False), (256, False),
                     (0xd800, True), (0x1f680, False), (0x10ffff, False), (0x110000, True)]])
    compare("Divisions", '''namespace Divisions;
import Give.Console;
public int main(int n) {
    var x = (sbyte)-128;
    var y = (sbyte)n;
    var big = 18446744073709551615UL;
    var denominator = if (n == -1) { big } else { (ulong)n };
    Console.WriteLine($"Wide {big / denominator} {big % denominator}");
    Console.WriteLine($"Remainder {x % y}");
    Console.WriteLine($"Quotient {x / y}");
    return 0;
}
''', [(["-1"], b"", 1, "Wide 1 0\nRemainder 0\n", "Overflow"),
      (["0"], b"", 1, "", "DivisionByZero"), (["-2"], b"", 1, "", "Overflow"),
      (["3"], b"", 0, "Wide 6148914691236517205 0\nRemainder -2\nQuotient -42\n", "")])
    compare("Population", '''namespace Population;
import Give.Console;
private int Sparse(int seed, ulong x) {
    var n = seed;
    for (var p = 0; p < 8; p++) { n = n + (int)x[p * 8]; }
    return n;
}
private int Duplicate(ulong x) {
    var n = 0;
    for (var p = 0; p < 8; p++) { n = n + (int)x[p & 3]; }
    return n;
}
public int main(int n) {
    var word = 72340172838076673UL;
    Console.WriteLine(Duplicate(word));
    Console.WriteLine(Sparse(n, word));
    return 0;
}
''', [(["0"], b"", 0, "2\n8\n", ""),
      (["2147483639"], b"", 0, "2\n2147483647\n", ""),
      (["2147483640"], b"", 1, "2\n", "Overflow")], masks=1)

    # A fixed-width running display rolls over. The normal addition below
    # must still report overflow on exactly the first wrap.
    modulus = 1 << 64
    initial = modulus - 3
    rolling = '''namespace Display;
import Give.Console;
import Give.Binary;
public int main(int n) {
    var first = 18446744073709551613UL;
    var current = first;
    for (var i = 0; i < n; i++) {
        current = WrappingAdd64(current, 1UL);
    }
    var elapsed = WrappingSubtract64(current, first);
    var scaled = WrappingMultiply64(current, 3UL);
    Console.WriteLine($"{current} {elapsed} {scaled}");
    Console.WriteLine($"Checked {first + (ulong)n}");
    return 0;
}
'''
    cases = []
    for n in (0, 2, 3, 4, 35):
        current = (initial + n) % modulus
        line = f"{current} {n} {current * 3 % modulus}\n"
        wrap = initial + n >= modulus
        cases.append(([str(n)], b"", int(wrap), line if wrap else line + f"Checked {current}\n",
                      "Overflow" if wrap else ""))
    compare("Rolling", rolling, cases, ("--source", wrapping))
