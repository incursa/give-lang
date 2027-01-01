# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the Console compiler with real checked runs and independent expectations."""
import json
import shutil
import subprocess

from console_checks import check_direct, require
from word_checks import check_words
from text_checks import check_text
from state_checks import check_states, check_dependent, check_input


def verify(call, kit, project, env, native):
    # No direct C command, automatic retry or substituting the checked player.
    bad = project / "Refused"
    for args in (("emit-c", "Hello.gv"), ("compile", "Hello.gv"), ("compile", "--target", "c", "Hello.gv"),
                 ("compile", "--target", "auto", "Price.gv"), ("compile", "--target", "msl", "Price.gv")):
        call(*args, bad, code=2, error="compile")
        require(not bad.exists(), args)
    (project / "Measure.gv").write_text('''namespace Measure;
import Give.Console;
public int main() {
    Console.WriteLine(Console.GraphemeCount("é"));
    return 0;
}
''')
    call("compile", "--target", "wasm", "Measure.gv", bad, code=1, error="GraphemeCount")
    require(not bad.exists(), "hosted Wasm requires a grapheme provider")
    call("compile", "--target", "cil", "Measure.gv", "Measure managed")
    require(call(project / "Measure managed/GiveConsole.dll", exe=shutil.which("dotnet") or "dotnet") == "1\n", "compiled grapheme")
    (project / "WideOutput.gv").write_text("""namespace WideOutput;
import Give.Console;
public int main() { Console.WriteLine((long)7); return 0; }
""")
    for target in ("cil", "wasm", "aot"):
        call("compile", "--target", target, "WideOutput.gv", bad, code=1, error="type 'long'")
        require(not bad.exists(), "unsupported program left a file")
    seats = project / "Seat example"
    shutil.copytree(kit / "Seats", seats)
    pair = ("--source", "BitOperations.gv", "Seats.gv")
    approved = json.loads((seats / "Seats.gv.tests.json").read_text())["cases"]
    require(len(approved) == 8 and "(8 cases)" in call("test", *pair, cwd=seats), "saved seat cases")
    window = project / "Label reader"
    shutil.copytree(kit / "Text", window)
    text_pair = ("--source", "Units.gv", "Window.gv")
    text_cases = json.loads((window / "Window.gv.tests.json").read_text())["cases"]
    require(len(text_cases) == 7 and "(7 cases)" in call("test", *text_pair, cwd=window), "Unicode labels")
    caret = ("--source", "Units.gv", "Caret.gv")
    offsets = json.loads((window / "Caret.gv.tests.json").read_text())["cases"]
    require(len(offsets) == 10 and "(10 cases)" in call("test", *caret, cwd=window), "editor offsets")
    till = kit / "Kiosk/Till.gv"
    prices = json.loads(till.with_suffix(".gv.tests.json").read_text())["cases"]
    require(len(prices) == 9 and "(9 cases)" in call("test", till), "running prices")
    if native:
        call("native", "WideOutput.gv", bad, code=1, error="type 'long'")
        require(not bad.exists(), "silent player fallback")
        call("compile", "--target", "aot", "Measure.gv", "Measure compiled")
        call("native", "Measure.gv", "Measure native")
        for image in (project / "Measure compiled/GiveApp", project / "Measure native"):
            check_direct(image)
            require(call(exe=image) == "1\n", "native grapheme")
        call("native", "--player", "Measure.gv", "Measure player")
        require(call(exe=project / "Measure player") == "1\n", "explicit player")
    count = compiled = 0
    programs = project / "Compared programs"
    programs.mkdir()

    def compare(name, source, cases, imports=(), *, masks=None):
        nonlocal count, compiled
        file = project / (name + ".gv")
        file.write_text(source, encoding="utf-8")
        if imports:
            file.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=file.name)))
        commands = [[kit / "give", "run", *imports, file]]
        if name in {"Compare", "Optional", "Independent", "Unicode", "Read", "Inline", "Earlier", "Ordinary",
                    "Scan", "Ranges", "WideRange", "BoundsOrder", "NestedBounds", "RecordChoice", "LoopCapture"}:
            compiled += 1
            for target, host, binary in (("cil", "dotnet", "GiveConsole.dll"), ("wasm", "node", "GiveConsole.mjs")):
                output = programs / (name + target)
                call("compile", "--target", target, *imports, file, output)
                commands.append([shutil.which(host) or host, output / binary])
                if name == "Compare" and target == "wasm":
                    link = programs / "folder alias"
                    link.symlink_to(output.name, target_is_directory=True)
                    commands.append([shutil.which(host) or host, link / binary])
        for args, data, status, out, err in cases:
            expected = (status, out.encode(), (err + "\n").encode() if err else b"")
            for command in commands:
                p = subprocess.run([*command, *args], cwd=project, env=env,
                                   input=data, capture_output=True, timeout=15)
                require((p.returncode, p.stdout, p.stderr) == expected,
                        (name, args, data[:50], command, p.returncode, p.stdout[:80], p.stderr[:200]))
            count += 1

    pair = '''namespace Lazy;
import Give.Console;
record Pair { int first; int second; }
private Pair Get(int n) { return Pair(42, 8 / n); }
public serial int main(int n) {
    Console.WriteLine("Before");
    Console.WriteLine("First " + Get(n).first);
    Console.WriteLine("After");
    return 0;
}
'''
    success = "Before\nFirst 42\nAfter\n"
    compare("Inline", pair, [
        (["1"], b"", 0, success, ""),
        (["0"], b"", 1, "Before\nFirst 42\n", "DivisionByZero")])
    compare("Earlier", pair.replace('Console.WriteLine("First " + Get(n).first);',
            'var first = Get(n).first;\n    Console.WriteLine("First " + first);'),
            [(["0"], b"", 1, "Before\n", "DivisionByZero")])
    compare("Ordinary", pair.replace("public serial", "public"),
            [(["0"], b"", 0, success, "")])
    compare("RecordChoice", '''namespace RecordChoice;
import Give.Console;
record Entry { int price; int tax; }
record Order { Entry item; int quantity; }
private Order Build(int n) {
    if (n > 0) { return Order(Entry(20, 9 / (n - 1)), n); }
    return Order(Entry(5, 1 / n), 2);
}
public int main(int n) {
    var row = Build(n);
    Console.WriteLine(row.item.price * row.quantity);
    Console.WriteLine(Recover(row.item.tax, -1));
    return 0;
}
''', [(["0"], b"", 0, "10\n-1\n", ""), (["1"], b"", 0, "20\n-1\n", ""),
      (["2"], b"", 0, "40\n9\n", ""), (["-1"], b"", 0, "10\n-1\n", "")])
    compare("LoopCapture", '''namespace Captured;
import Give.Console;
public int main(int n) {
    int rate = 12 / (n - 2);
    int total = 0;
    for (var i = 0; i < n; i++) {
        if (i < 2) { continue; }
        total += rate;
        if (total >= 10) { break; }
    }
    Console.WriteLine(total);
    return 0;
}
''', [([str(n)], b"", 0, f"{amount}\n", "")
      for n, amount in [(-1, 0), (2, 0), (3, 12), (4, 12), (10, 8), (15, 0)]])
    compare("Compare", '''namespace Check;
import Give.Console;
private int Order(int left, int right) {
    if (left < right || left > right || left != right) { return -1; }
    if (left <= right && left >= right && left == right) { return left; }
    return -2;
}
public int main(int n) {
    int x = 8 / n;
    if (n == n) { Console.WriteLine(Order(x, x)); }
    return 0;
}
''', [(["2"], b"", 0, "4\n", ""), (["0"], b"", 1, "", "DivisionByZero")])
    compare("Optional", '''namespace Samples;
import Give.Console;
private int Half(int value, int alternative) {
    if (value < 0) { return alternative; }
    return value / 2;
}
public int main() {
    int n = ParseInt(Console.ReadLine());
    var answer = Half(n, 1 / (n - n));
    Console.WriteLine("answer=" + Recover(answer, -20));
    return 7;
}
''', [([], b"10\r\n", 7, "answer=5\n", ""), ([], b"-1", 7, "answer=-20\n", ""),
      ([], b"01\n", 7, "answer=-20\n", ""), ([], b"", 1, "", "InvalidValue"),
      ([], b"\xed\xa0\x80", 1, "", "InvalidValue")])
    compare("Scan", '''namespace Times;
import Give.Console;
public serial int main() {
    for (var i = 0; i < 4; i++) {
        if (!Console.HasLine()) { break; }
        var line = Console.ReadLine();
        if (line == "") { continue; }
        Console.WriteLine(FormatInt(i) + "#" + line);
    }
    return 0;
}
''', [([], b"1\r\n\r3\n4\n5\n", 0, "0#1\n2#3\n3#4\n", ""),
      ([], "🚲\r\ncafé".encode(), 0, "0#🚲\n1#café\n", ""),
      ([], b"x\n\xff", 1, "0#x\n", "InvalidValue"), ([], b"", 0, "", "")])
    compare("Ranges", '''namespace Ranges;
import Give.Console;
public int main(int start) {
    var sum = 0;
    for (var i = start; i < 5; i++) {
        if (i == 0) { continue; }
        sum = sum + i;
    }
    Console.WriteLine(sum);
    var cursor = start;
    while (cursor < 8 && cursor != 3) { cursor += 2; }
    Console.WriteLine(cursor);
    return 0;
}
''', [([str(n)], b"", 0, f"{sum(range(n, 5))}\n{last}\n", "")
      for n, last in [(-2, 8), (2, 8), (3, 3), (5, 9), (11, 11)]])
    compare("WideRange", '''namespace WideRange;
import Give.Console;
public int main(int start) {
    var seen = 0;
    for (var i = start; i < 2147483647; i++) {
        seen = i;
        break;
    }
    Console.WriteLine(seen);
    return 0;
}
''', [([str(n)], b"", 0, f"{expected}\n", "")
      for n, expected in [(-2147483648, -2147483648), (2147483646, 2147483646), (2147483647, 0)]])
    compare("BoundsOrder", '''namespace BoundsOrder;
import Give.Console;
public int main(int n) {
    var sum = 2147483647 + n;
    for (var i = 2 / n; i < 4 / (n - 1); i++) { sum = sum - i; }
    Console.WriteLine(sum);
    return 0;
}
''', [(["0"], b"", 1, "", "DivisionByZero"), (["1"], b"", 1, "", "DivisionByZero"),
      (["2"], b"", 1, "", "Overflow"), (["-1"], b"", 0, "2147483646\n", "")])
    compare("NestedBounds", '''namespace NestedBounds;
import Give.Console;
public int main(int n) {
    var total = 0;
    for (var row = n; row < 5; row++) {
        var offset = 0;
        for (var col = row; col < 6; col++) {
            offset = offset + col;
        }
        total = total + offset;
    }
    Console.WriteLine(total);
    return 0;
}
''', [([str(n)], b"", 0, f"{sum(sum(range(row, 6)) for row in range(n, 5))}\n", "")
      for n in (-3, 0, 3, 7)])
    compare("Integer", '''namespace Limits;
import Give.Console;
public int main(int n) {
    Console.WriteLine("remainder=" + (n % -1));
    Console.WriteLine("recover=" + Recover(n / -1, 99));
    Console.WriteLine("absolute=" + Narrow(Widen(n) * Widen(-1)));
    return 0;
}
''', [(["-2147483648"], b"", 1, "remainder=0\nrecover=99\n", "Overflow"),
      (["-"], b" +0007\r\n", 0, "remainder=0\nrecover=-7\nabsolute=-7\n", ""),
      (["2147483648"], b"", 1, "", "Expected a decimal int in range."),
      (["-"], b"0" * 257, 1, "", "Expected at most 256 bytes of integer input.")])
    compare("Independent", '''namespace Two;
import Give.Console;
public int main(int n) {
    Console.WriteLine("ran");
    return 8 / n;
}
''', [(["0"], b"", 1, "ran\n", "DivisionByZero"),
      (["-1"], b"", 1, "ran\n", "Expected a Console exit status of 0 through 125.")])
    compare("Unicode", '''namespace Data;
import Give.Console;
public int main() {
    var line = Console.ReadLine();
    Console.WriteLine(Length(line));
    Console.WriteLine("☕ " + line + "!");
    return 0;
}
''', [([], "A\0🏪".encode(), 0, "4\n☕ A\0🏪!\n", ""),
      ([], b"\xf0\x9f", 1, "", "InvalidValue"), ([], b"\xc0\xaf", 1, "", "InvalidValue")])
    compare("Read", '''namespace Peek;
import Give.Console;
public int main() {
    if (Console.HasLine()) {
        Console.WriteLine(Console.Read());
        Console.WriteLine(Console.ReadLine());
        return 0;
    } else {
        Console.WriteLine("end");
        return 5;
    }
}
''', [([], "🚀🌍\r\n".encode(), 0, "128640\n🌍\n", ""),
      ([], b"", 5, "end\n", ""), ([], b"\rx", 0, "10\nx\n", "")])
    check_words(compare, seats / "Wrapping.gv")
    check_text(compare, window / "Units.gv")
    check_states(compare, window / "Units.gv", window / "Positions.gv")
    check_dependent(compare, window / "Cursor.gv")
    check_input(compare)
    require(not list(project.glob(".give-native.*")) and not list(project.glob(".give-source-*")),
            "staging leak")
    print(f"PASS {count} checked expectations, {compiled} compiled programs, unsupported targets and explicit player")
