# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""A multi-variable loop can demand a different prefix of each column."""


def check_states(compare, units, positions):
    def result(n, output, err=""):
        return ([str(n)], b"", int(bool(err)), output, err)

    compare("Totals", '''namespace Totals;
import Give.Console;
public int main(int start) {
    var total = 5;
    var count = 0;
    for (var i = start; i < 6; i++) {
        total += i;
        count += 1;
    }
    Console.WriteLine($"{total} {count}");
    return 0;
}
''', [result(n, f"{5 + sum(range(n, 6))} {max(0, 6 - n)}\n") for n in (-20, -1, 0, 4, 6, 10)])

    # An unused or overwritten value must not make its seed observable.
    compare("Dormant", '''namespace Dormant;
import Give.Console;
public int main(int n) {
    int count = 0;
    int value = 4 / n;
    for (var i = 0; i < 5; i++) {
        count += 1;
        value = value + i;
    }
    Console.WriteLine(count);
    if (n > 1) { Console.WriteLine(value); }
    return 0;
}
''', [result(0,"5\n"), result(1,"5\n"), result(2,"5\n12\n")])
    compare("Replace", '''namespace Replace;
import Give.Console;
public int main(int n) {
    int value = 1 / n;
    var count = 1;
    for (var i = 0; i < 3; i++) {
        if (i == 1) { value = 5; }
        count += 2;
    }
    Console.WriteLine($"{value} {count}");
    return 0;
}
''', [result(0,"5 7\n"), result(1,"5 7\n")])
    compare("Hold", '''namespace Hold;
import Give.Console;
public int main(int n) {
    int value = 20 / n;
    int visits = 0;
    for (var i = 0; i < 8; i++) {
        visits += 1;
        value = Recover(value, 15) + 1;
        if (visits >= 5 || value > 24) { break; }
    }
    Console.WriteLine($"{visits} {value}");
    return 0;
}
''', [result(0,"5 20\n"), result(1,"5 25\n"), result(2,"5 15\n"), result(-1,"5 -15\n")])
    compare("Frozen", '''namespace Frozen;
import Give.Console;
public int main(int n) {
    var first = 2147483647;
    var second = 10;
    for (var i = 0; i < 4; i++) {
        first += 1;
        second = second / (i - 2);
    }
    if (n == 0) { Console.WriteLine(second + first); }
    else { Console.WriteLine(first + second); }
    return 0;
}
''', [result(0,"","DivisionByZero"), result(1,"","Overflow")])

    def line(s, output):
        return ([], (s + "\n").encode(), 0, output, "")
    compare("BothWays", '''namespace BothWays;
import Give.Console;
import Give.Text;
public int main() {
    var s = Console.ReadLine();
    int n = CodePointCount(s);
    int units = ScalarToUtf16Offset(s, n);
    int bytesCount = ScalarToUtf8Offset(s, n);
    Console.WriteLine($"{units} {bytesCount} {Utf16ToScalarOffset(s, units)} {Utf8ToScalarOffset(s, bytesCount)}");
    return 0;
}
''', [line(s, f"{len(s.encode('utf-16-le')) // 2} {len(s.encode())} {len(s)} {len(s)}\n")
       for s in ("", "a", "𐐀", "e\u0301", "𝄞abā☕", "eé😀圖"*315)], ("--source", units))
    compare("Parts", '''namespace Parts;
import Give.Console;
import Give.Text;
public int main() {
    var line = Console.ReadLine();
    int index = IndexOfCharFrom(line, ':', 0);
    if (index >= 0) {
        Console.WriteLine(line[..index]);
        Console.WriteLine(line[(index + 1)..]);
    }
    return 0;
}
''', [line(s, "\n".join(s.split(":",1)) + "\n" if ":" in s else "")
      for s in ("", "🚲:", ":", "a🛝:ok", "x"*4000 + ":😇", "ab:cd:ef", "🚲🚲")],
      ("--source", positions))


def check_dependent(compare, cursor):
    def result(n, output, err=""):
        return ([str(n)], b"", int(bool(err)), output, err)
    def answer(n):
        p = amount = 0
        while p < n and amount < 12:
            amount += p
            p += 2
        return result(n, f"{p} {amount}\n")
    compare("Steps", '''namespace Steps;
import Give.Console;
public int main(int n) {
    int cursor = 0;
    int total = 0;
    while (cursor < n && total < 12) {
        total = total + cursor;
        cursor += 2;
    }
    Console.WriteLine($"{cursor} {total}");
    return 0;
}
''', [answer(n) for n in (-3,0,1,4,6,7,17,2147483647)])
    def rotate(n):
        a, b = n, 4
        for i in range(8):
            a, b = b, a + b
        return result(n, f"{a} {b}\n")
    compare("Rotate", '''namespace Rotate;
import Give.Console;
public int main(int n) {
    int a = n;
    int b = 4;
    for (var i = 0; i < 8; i++) {
        var old = b;
        b = a + b;
        a = old;
    }
    Console.WriteLine($"{a} {b}");
    return 0;
}
''', [rotate(n) for n in (-3,0,1,50)] + [result(2147483647, "", "Overflow")])
    # Value three is deliberately never inspected. The first two depend
    # on each other. Their update can bypass all previous values at i == 3.
    def swap(n):
        a, b = 0, 2
        for i in range(n):
            a, b = (7 if i == 3 else b), a+1
        if n in (1, 3):
            return result(n, f"{a}\n", "DivisionByZero")
        if n <= 2:
            return result(n, "", "DivisionByZero")
        return result(n, f"{a}\n{b}\n")
    compare("Swap", '''namespace Swap;
import Give.Console;
public int main(int n) {
    int a = 1 / (n - n);
    int b = 2;
    int bad = 0;
    for (var i = 0; i < n; i++) {
        var old = b;
        b = a + 1;
        a = if (i == 3) { 7 } else { old };
        bad = bad + 1 / (i - i);
    }
    Console.WriteLine(a);
    Console.WriteLine(b);
    if (n < 0) { Console.WriteLine(bad); }
    return 0;
}
''', [swap(n) for n in (0,1,2,3,4,5,20,257)])
    compare("Walk", '''namespace Walk;
import Give.Console;
import Give.Text;
public int main() {
    var line = Console.ReadLine();
    var cursor = StartCursor(line);
    var n = CodePointCount(line);
    for (var i = 0; i < n; i++) {
        var c = ReadChar(cursor);
        if (c.symbol == ':') { break; }
        cursor = c.next;
    }
    Console.WriteLine(Utf16Position(cursor));
    return 0;
}
''', [([], (s + "\n").encode(), 0, str(len(s.partition(':')[0].encode('utf-16-le'))//2) + "\n", "")
       for s in ("", "𐐀中", "a𐐀é:β", ":", "abc:xyz", "𐐀𐐀" * 34 + ":")], ("--source", cursor))
    compare("Choice", '''namespace Choice;
import Give.Console;
record Entry { int id; string details; }
record Receipt { Entry entry; int total; }
public int main(int n) {
    var receipt = if (n > 0) {
        Receipt(Entry(8, "active"), 44 / (n-1))
    } else {
        Receipt(Entry(17, "old"), 44 / n)
    };
    Console.WriteLine($"{receipt.entry.id} {receipt.entry.details}");
    if (n != 0) { Console.WriteLine(receipt.total); }
    return 0;
}
''', [result(0,"17 old\n"), result(1,"8 active\n","DivisionByZero"),
      result(-2,"17 old\n-22\n"), result(3,"8 active\n22\n")])

    def lengths(n):
        a, b = 1, 2
        for i in range(n):
            a, b = b, (a + b) % 103
        return result(n, f"{a} {b}\n")
    compare("Lengths", '''namespace Lengths;
import Give.Console;
public int main(int n) {
    int a = 1;
    int b = 2;
    for (var i = 0; i < n; i++) {
        var last = b;
        b = (a + b) % 103;
        a = last;
    }
    Console.WriteLine($"{a} {b}");
    return 0;
}
''', [lengths(n) for n in (0,1,2,3,19,1111,32768)])
    compare("FirstOnly", '''namespace FirstOnly;
import Give.Console;
public int main(int n) {
    int a = 112;
    int b = 2;
    for (var i = 0; i < n; i++) {
        var last = b;
        b = (a + b) / (i - 4);
        a = last;
    }
    Console.WriteLine(a);
    return 0;
}
''', [result(0,"112\n"), result(1,"2\n"), result(5,"-18\n"),
      result(6,"","DivisionByZero"), result(4096,"","DivisionByZero")])
    compare("Spans", '''namespace Spans;
import Give.Console;
public int main() {
    var prefix = Console.ReadLine();
    var count = 0;
    var text = "";
    foreach (var c in prefix) {
        if (c == ':') { break; }
        if (c == '#') { continue; }
        text = text + $"{c}";
        count += 1;
    }
    Console.WriteLine($"{count} {text}");
    Console.WriteLine(prefix);
    return 0;
}
''', [([], (s+'\n').encode(), 0,
        f"{len(t)} {t}\n{s}\n", "") for s in ('',':', 'a#bc:d', 'a𝄞#你:tail', '#'*300 + 'ab', '🌒ê中'*80)
       for t in (s.partition(':')[0].replace('#',''),)])

    # Reading a former string remains valid even after the update releases it.
    compare("History", '''namespace History;
import Give.Console;
public int main() {
    var text = Console.ReadLine();
    var older = "";
    var current = "";
    foreach (var c in text) {
        older = current;
        current = current + $"{c}";
    }
    Console.WriteLine(older);
    Console.WriteLine(current);
    return 0;
}
''', [([], (s+'\n').encode(), 0, f"{s[:-1]}\n{s}\n", "")
      for s in ('', 'a','b🌒','éx🥂☕', 'M第'*64)])


def check_input(compare):
    def case(data, output, err=""):
        return ([], data.encode(), int(bool(err)), output, err)
    compare("Tickets", '''namespace Tickets;
import Give.Console;
public int main() {
    var count = 0;
    var total = 0;
    for (var i = 0; i < 50; i++) {
        Console.Write(">");
        var line = Console.ReadLine();
        if (line == "stop") { break; }
        var price = Recover(ParseInt(line), 3);
        count += 1;
        total += price;
    }
    Console.WriteLine($"{count} {total}");
    Console.WriteLine(Console.ReadLine());
    return 0;
}
''', [case("stop\nend\n", ">0 0\nend\n"), case("é\n99\nstop\nnext\n", ">>>2 102\nnext\n"),
       case("42\n" * 50 + "end\n", ">"*50 + "50 2100\nend\n"),
       case("2147483647\n1\nstop\nend\n", ">>>", "Overflow"),
       case("1\n", ">>", "InvalidValue")])
    compare("Labels", '''namespace Labels;
import Give.Console;
public int main() {
    var merged = "";
    int total = 0;
    for (var i = 0; i < 3; i++) {
        var label = Console.ReadLine();
        var qty = ParseInt(Console.ReadLine());
        if (qty < 0) { break; }
        merged = merged + label;
        total = total + qty;
    }
    Console.WriteLine($"{merged} {total}");
    Console.WriteLine(Console.ReadLine());
    return 0;
}
''', [case("A\n13\n☕\n2\nignored\n-1\ntail\n", "A☕ 15\ntail\n"),
       case("字\n1\n" * 3 + "last\n", "字字字 3\nlast\n"),case("A\n", "", "InvalidValue")])
    compare("Meter", '''namespace Meter;
import Give.Console;
public int main() {
    int subtotal = 0;
    int charged = 0;
    for (var i = 0; i < 80; i++) {
        var line = Console.ReadLine();
        int v = ParseInt(line);
        if (v < 0) { break; }
        subtotal += v;
        charged += subtotal;
    }
    Console.WriteLine($"{subtotal} {charged}");
    Console.WriteLine(Console.ReadLine());
    return 0;
}
''', [case("10\n20\n-1\npreserve\n", "30 40\npreserve\n"),
       case("1\n"*80+"ok\n","80 3240\nok\n"),
       case("2147483647\n0\n-1\ntail\n", "", "Overflow"),
       case("invalid\n-1\n", "", "InvalidValue")])
