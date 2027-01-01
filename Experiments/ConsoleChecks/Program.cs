// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Give.Compiler;
using Give.Computation;
using Give.MapExecution;
using Give.Runtime;

const string Header = "namespace Lesson; import Give.Console; ";
static GiveAnalysis Analyze(string source) =>
    DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Lesson.gv")));

static EntryPackage Compile(string source)
{
    var result = Analyze(source);
    if (result.Entries == null) throw new Exception(source + "\n" + string.Join(" ", result.Diagnostics));
    return EntryPackage.Read(result.Entries.Write());
}

static void Require(bool ok, string detail)
{
    if (!ok) throw new Exception(detail);
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Accepted incompatible host contract.");
}

int runs = 0;
void Check(EntryPackage package, byte[] bytes, string expected, int status = 0,
    ScalarFailure? failure = null, object[]? args = null, ConsoleCapabilities caps = default)
{
    var host = ConsoleHost.Link(package);
    foreach (bool guided in new[] { true, false })
    {
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        var runner = host.CreateRunner(host.ReadsInput ? input : null, output, caps);
        Require(input.Position == 0 && output.Length == 0, "Binding performed I/O");
        try
        {
            var actual = guided ? runner.Run(args ?? []) : runner.RunChecked(args ?? []);
            Require(failure == null && actual.Equals(status), $"Expected {failure} or status {status}, got {actual}");
        }
        catch (Exception error) when (failure != null && ScalarRunner.Classify(error) == failure) { }
        Require(input.CanRead && output.CanWrite, "Runner closed a borrowed stream");
        Require(output.ToArray().SequenceEqual(Encoding.UTF8.GetBytes(expected)),
            $"Expected {expected.Length} characters, got {output.Length} bytes, guided={guided}");
        runs++;
    }
}

static EntryPackage App(string body) => Compile(Header + "public int main(){" + body + "return 0;}");
var legacyBytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Legacy.json"));
var legacy = Compile("namespace Legacy; import Give.Console; public int main(text value){Console.WriteLine(value);return 3;}");
Require(legacy.Write().AsSpan().SequenceEqual(legacyBytes.AsSpan().TrimEnd((byte)'\n')), "Legacy model changed");
var foreignBody = Encoding.UTF8.GetString(legacyBytes).Replace("give.computation.v1", "other.computation.v1", StringComparison.Ordinal);
Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(foreignBody)));
Check(EntryPackage.Read(legacyBytes), [], "Zoë\r\n\n", 3, args: ["Zoë\r\n"]);
Check(App("""
    Console.Write("A");
    Console.WriteLine();
    Console.Write(true);
    Console.WriteLine(false);
    Console.WriteLine(-42);
    Console.Write((long)7);
    Console.WriteLine((byte)255);
    Console.Write((bit)1);
    Console.Write((char)128578);
    Console.Write("e\u0301");
    """), [], "A\ntruefalse\n-42\n7255\n1🙂e\u0301");
Check(Compile(Header + "public int main(ulong n){Console.Write(n);return 0;}"), [],
    "18446744073709551615", args: [ulong.MaxValue]);

// No host policy or markup parsing. The pure Give formatter decides exactly
// what to emit, including the ANSI foreground reset on explicit opt-in.
var style = Compile(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Style.gv")));
Check(style, [], "Ready\n", args: [false]);
Check(style, [], "\u001b[32mReady\u001b[39m\n", args: [true]);

var terminal = ConsoleCapabilities.Terminal(true, true, "xterm", null);
var noColor = ConsoleCapabilities.Terminal(true, false, "xterm", "1");
Require(!ConsoleCapabilities.Terminal(false, true, "xterm", null).Styled &&
    !ConsoleCapabilities.Terminal(true, true, "dumb", null).Styled, "Terminal capability detection");
var details = Compile(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Details.gv")));
Check(details, "🙂x\n"u8.ToArray(), "true\ntrue\ntrue\n\u001b[1;4;31;47m42\u001b[0m\n👩🏽‍💻\n128578\nx\n", caps: terminal);
Check(details, "🙂x\n"u8.ToArray(), "true\nfalse\nfalse\n\u001b[1;4m42\u001b[0m\n👩🏽‍💻\n128578\nx\n", caps: noColor);
Check(details, "🙂x\n"u8.ToArray(), "false\nfalse\nfalse\n42\n👩🏽‍💻\n128578\nx\n");
var welcome = Compile(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Welcome.gv")));
Check(welcome, "👩‍💻é\r\n"u8.ToArray(), "Name? 👩‍💻é\nCharacters: 2\nCells: 3\n");
Check(welcome, [], "Name? No input\n", 1);
Check(welcome, "\u001b[2J"u8.ToArray(), "Name? ", failure: ScalarFailure.InvalidValue);
foreach (string styleName in new[] { "red blue", "bold bold", "foreground", "on-bad", "bold  red", "", "red;2J" })
    Check(App($"Console.WriteStyled(\"safe\", \"{styleName}\");"), [], "", failure: ScalarFailure.InvalidValue);
Check(App("""Console.Write(Console.GraphemeAt("a", 1));"""), [], "", failure: ScalarFailure.Bounds);
Check(App("""Console.Write(Console.DisplayWidth("a\tb"));"""), [], "", failure: ScalarFailure.InvalidValue);
var pureHelper = Compile(Header + """
    public int main(text name) { Console.Write(Width(name)); return 0; }
    int Width(text value) { return Console.DisplayWidth(value); }
    """);
Check(pureHelper, [], "3", args: ["A界"]);
foreach (var row in JsonElement.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"vectors.json"))).EnumerateArray())
{
    var value = row[0].GetString()!;
    int count = ConsoleText.GraphemeCount(value);
    Require(count == row[1].GetArrayLength(), "Count " + value);
    for (int i = 0; i < count; i++)
        Require(ConsoleText.GraphemeAt(value, i) == row[1][i].GetString(), "Grapheme " + value);
    if (row[2].ValueKind == JsonValueKind.Null) Reject(() => ConsoleText.DisplayWidth(value));
    else Require(ConsoleText.DisplayWidth(value) == row[2].GetInt32(), "Width " + value);
}

var lines = App("""
    Console.Write("first>");
    Console.WriteLine(Console.HasLine());
    Console.WriteLine(Console.HasLine());
    Console.WriteLine(Console.ReadLine());
    Console.WriteLine(Console.ReadLine());
    Console.WriteLine(Console.ReadLine());
    Console.WriteLine(Console.ReadLine());
    Console.WriteLine(Console.HasLine());
    Console.Write(Console.Read());
    """);
Check(lines, "\r\nβ\r👋\nlast"u8.ToArray(), "first>true\ntrue\n\nβ\n👋\nlast\nfalse\n-1");
Check(App("""
    Console.Write(Console.HasLine());
    Console.WriteLine(Console.Read());
    Console.WriteLine(Console.ReadLine());
    Console.WriteLine(Console.Read());
    Console.WriteLine(Console.Read());
    Console.WriteLine(Console.Read());
    Console.Write(Console.HasLine());
    """), "🙂ok\r\n\rA\n"u8.ToArray(), "true128578\nok\n10\n65\n10\nfalse");
Check(App("var ignored = Console.ReadLine(); Console.Write(Console.ReadLine());"), "x\ny"u8.ToArray(), "y");
Check(App("Console.WriteLine(Console.Read()); Console.Write(Console.Read());"), [], "-1\n-1");
var one = App("""Console.Write(">"); Console.Write(Console.ReadLine()); Console.Write("!");""");
Check(one, "\n"u8.ToArray(), ">!");
Check(one, [0, 13, 255], ">\0!");
Check(one, [], ">", failure: ScalarFailure.InvalidValue);
foreach (byte[] invalid in new byte[][] { [0xff], [0xc0, 0x80], [0xed, 0xa0, 0x80], [0xf0, 0x9f, 0x99] })
    Check(one, invalid, ">", failure: ScalarFailure.InvalidValue);
var max = new string('é', Library.MaxUnits / 2);
Check(one, Encoding.UTF8.GetBytes(max + "\r"), ">" + max + "!");
Check(one, Encoding.UTF8.GetBytes(max + "x"), ">", failure: ScalarFailure.InvalidValue);
// Failed host writes are infrastructure errors. A failed prompt must
// prevent the next read even when the input value would be discarded.
foreach (bool guided in new[] { true, false })
{
    using var input = new MemoryStream("unused"u8.ToArray());
    using var output = new BrokenOutput();
    var runner = ConsoleHost.Link(one).CreateRunner(input, output);
    try
    {
        _ = guided ? runner.Run([]) : runner.RunChecked([]);
        throw new Exception("Lost output failure.");
    }
    catch (IOException) { Require(input.Position == 0, "Read past failed prompt"); }
}
var guard = Compile(Header + """
    public int main() {
        if (Console.HasLine()) { Console.Write(Console.ReadLine()); return 0; }
        else { Console.Write("empty"); return 7; }
    }
    """);
Check(guard, [], "empty", 7);
Check(guard, [10], "");
var number = Compile(Header + """
    public serial int main() {
        Console.Write("n? ");
        var n = ParseInt(Console.ReadLine());
        Console.Write("got ");
        Console.WriteLine(n);
        return 0;
    }
    """);
Check(number, "-2147483648\r\n"u8.ToArray(), "n? got -2147483648\n");
foreach (string bad in new[] { "", "\n", "01", "-0", " 5", "1\0", "+1", "2147483648", "-2147483649" })
    Check(number, Encoding.UTF8.GetBytes(bad), "n? ", failure: ScalarFailure.InvalidValue);
Check(App("Console.Write((byte)ParseInt(Console.ReadLine()));"), "256"u8.ToArray(), "", failure: ScalarFailure.Overflow);

foreach (string invalid in new[]
{
    "public int main(){Console.Write();return 0;}",
    "public int main(){Console.ReadLine();return 0;}",
    "public int main(){return Console.Write(1);}",
    "public int main(){Console.Write(Utf8(\"x\"));return 0;}",
    "public int main(){Console.Write(Console.ReadLine(1));return 0;}",
    "public int main(text x){Console.Write(Console.HasLine());return 0;}",
    "public int main(int x){return Console.Read();}",
    "public int main(){return 0;} text Hidden(){return Console.ReadLine();}"
})
    Require(!Analyze(Header + invalid).Diagnostics.IsEmpty, invalid);

// Forge well-formed plans so rejection is tested at the host boundary.
var write = new Activity(2, Form.Apply, "host.Lesson.Console.Write", "int", [1], [], [], Effect.Ordered, "stdout");
static EntryPackage Forged(Activity call, string parameter = "text") => new(
    [new("Lesson.main", Plan.Create([
        new(1, Form.Argument, "Parameter", parameter, [], [], [], Literal: 0), call,
        new(3, Form.Constant, "Const", "int", [], [], [], Literal: 0)], 3))], ["Lesson.main"]);
foreach (var contract in new[] {
    write with { Name = "host.Other.Console.Write" }, write with { Resource = "stderr" },
    write with { Groups = ["tty"] }, write with { Type = "bool" },
    write with { Name = "host.Lesson.Console.Read", Inputs = [] },
    write with { Name = "host.Lesson.Console.Fake" },
    write with { Effect = Effect.Pure, Resource = null }
})
{
    var forged = Forged(contract);
    Reject(() => ConsoleHost.Link(forged));
}
var wrongInput = Forged(write, "int");
Reject(() => ConsoleHost.Link(wrongInput));
Reject(() => lines.Link(["Lesson.main"], [new(new("host.Lesson.Console.WriteLine", ["text"], "int",
    Effect.Ordered, "stdout"), "stdout")]));
Console.WriteLine($"PASS {runs} console runs, legacy artifact, invalid syntax and forged host contracts.");


sealed class BrokenOutput : MemoryStream
{
    public override void Flush() => throw new IOException("Test flush failure.");
}
