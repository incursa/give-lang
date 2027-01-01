# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Native Console text tests use independent scalar, UTF-16 and UTF-8 coordinates."""


def units(s):
    return len(s.encode('utf-16-le')) // 2


def check_text(compare, units_file):
    def line(value):
        return (value + "\n").encode()

    def sample(s):
        text = s[1:-1]
        even = text[::2]
        output = f"{units(text)} {len(text)} {len(text.encode())}\n{text}\n{even}\n"
        return ([], line(s), 0, output, "")

    compare("Coordinates", '''namespace Coordinates;
import Give.Console;
import Give.Text;
public int main() {
    var source = Console.ReadLine();
    var text = source[1..^1];
    Console.WriteLine($"{Length(text)} {CodePointCount(text)} {Utf8ByteCount(text)}");
    Console.WriteLine(text);
    var even = "";
    for (var i = 0; i < CodePointCount(text); i++) {
        if (i % 2 == 0) { even = even + $"{text[i]}"; }
    }
    Console.WriteLine(even);
    return 0;
}
''', [sample(s) for s in ("<>", "🚀🎫💡⏱☕", "<A\u0301𐐷न中🚲\0>",
                           "«" + "é" * 63 + "🐝" * 2 + "»", "a" * 132,
                           "«" + "é~中🐝" * 512 + "»")] +
          [([], b"", 1, "", "InvalidValue"), ([], b"\n", 1, "", "Bounds"),
           ([], line("🚀"), 1, "", "Bounds"), ([], b"<\xed\xa0\x80>\n", 1, "", "InvalidValue")],
          ("--source", units_file))
    compare("Branching", '''namespace Branching;
import Give.Console;
public int main() {
    var text = Console.ReadLine();
    var count = CodePointCount(text);
    var old = text[1..] + "🚀";
    var take = old[..^1];
    var a = old + "1";
    var b = old + "2";
    Console.WriteLine($"{count} {CodePointCount(old)} {old[0]} {take} {a} {b}");
    Console.WriteLine($"{old} {old[^1]} {old[..]} {old[^0..^0]}");
    return 0;
}
''', [([], line(s), 0, f"{len(s)} {len(s)} {s[1]} {s[1:]} {s[1:]}🚀1 {s[1:]}🚀2\n"
           f"{s[1:]}🚀 🚀 {s[1:]}🚀 \n", "") for s in ("!ok", "a💡e\u0301𐐷", "🚀A\0🐝", "𐐷" * 129)])
    compare("Visits", '''namespace Visits;
import Give.Console;
public int main() {
    var answer = "";
    for (var i = 1; i < 4; i++) {
        var row = Console.ReadLine();
        var part = "";
        foreach (var symbol in row) {
            if (symbol == ';') { break; }
            if (symbol == '#') { continue; }
            part = part + $"{symbol}";
        }
        answer = answer + part + $"{i}";
    }
    Console.WriteLine(answer);
    return 0;
}
''', [([], "ab#cd;é\n\n🚀🚀\n".encode(), 0, "abcd12🚀🚀3\n", ""),
      ([], b"\n\n\n", 0, "123\n", ""), ([], b"partial\n", 1, "", "InvalidValue")])
