// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

internal sealed partial class Checks(Seed seed, string output, Seed? compiler)
{
    private sealed record Example(string Name, string Steps, string Expression, int X, int Y, int? Expected);
    private sealed record Change(int Offset, string Text);
    private sealed record Test(string Name, string Steps, Observation Preview, int Offset, int X, int Y, int? Expected,
        Change? Change = null, string ErrorSlot = "literal", string? Code = null, TextSpan? CheckoutSpan = null)
    {
        public int[] Lines { get; } = LineStarts(Preview.Text);
    }
    private readonly List<Test> cases = [];
    private int locations;
    private int refusals;

    private static string Document(string expression, string declarations = "") =>
        "namespace Sample;\r\n/* 🧮 */ public int main(int x, int y) {\n" +
        "    var data = Inputs(x, y);\n    return Compute(data);\n}\n\n" +
        "int Compute(Inputs p) {\n    return " + expression + ";\n}\n\n" +
        "record Inputs { int x; int y; }" + declarations + "\r\n";

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private static int Find(string text, string part)
    {
        var index = text.IndexOf(part, StringComparison.Ordinal);
        if (index < 0) throw new InvalidDataException($"Missing '{part}' in '{text}'.");
        return index;
    }

    // Measure the source independently, including separators, recovery and EOF.
    private static void CheckMap(Observation preview, string expected)
    {
        Require(preview.Text == expected, $"Unexpected program '{preview.Text}'.");
        var rows = preview.Events;
        Require(rows[0] is { Parent: -1, Kind: "Unit", FullStart: 0 } && rows[0].FullEnd == expected.Length, "Root range.");
        var ordinals = new int[rows.Length];
        int position = 0;
        for (int i = 1; i < rows.Length; i++)
        {
            var item = rows[i];
            Require(item.Parent >= 0 && item.Parent < i && item.Ordinal == ordinals[item.Parent]++, "Child order.");
            var parent = rows[item.Parent];
            Require(parent.Kind != "Token" && item.FullStart >= parent.FullStart && item.FullEnd <= parent.FullEnd &&
                item.Start >= parent.Start && item.End <= parent.End, $"Invalid parent span at {i}.");
            if (item.Kind != "Token") continue;
            var t = item.Token;
            string segment = t.Leading + t.Skipped + t.Text + t.Trailing;
            Require(item.FullStart == position && item.Start == position + t.Leading.Length + t.Skipped.Length &&
                item.End == item.Start + t.Text.Length && item.FullEnd == position + segment.Length &&
                expected[position..item.FullEnd] == segment, $"Invalid token at {i}.");
            position = item.FullEnd;
        }
        Require(position == expected.Length && rows[^1] is { Kind: "Token", Slot: "eof" } &&
            rows[^1].Start == position, "EOF range.");
        CheckExtents(rows);
        Parse(preview);
    }

    private Observation Preview(string steps, string expression, string declarations = "")
    {
        var preview = Observation.Read(seed.Compare("Pilot.BrowserPreview", steps));
        CheckMap(preview, Document(expression, declarations));
        return preview;
    }

    private void Locate(string steps, Observation preview, int offset, int expected, string history = "")
    {
        var runner = seed.Runner("Pilot.BrowserOccurrence");
        object[] input = [steps, history, preview.Text, offset];
        Require((int)runner.RunChecked(input) == expected && (int)runner.Run(input) == expected,
            $"Wrong occurrence at {offset} in '{steps}'.");
        locations++;
    }

    private void Reject(string name, params object[] args)
    {
        var runner = seed.Runner("Pilot." + name);
        foreach (var prepared in new[] { false, true })
        {
            try
            {
                if (prepared) runner.Run(args); else runner.RunChecked(args);
                throw new InvalidDataException($"Unexpected success for {name} with '{args[0]}'.");
            }
            catch (ContractException) { }
        }
        refusals++;
    }

    private void Reference(Test test)
    {
        var source = new SourceText(test.Preview.Text, test.Name + ".gv");
        var model = new GivePackage([source], entries: ["Sample.main"]).Model;
        var runner = new EntryRunner(model.Link(["Sample.main"], [])["Sample.main"],
            (_, _) => throw new InvalidOperationException("Unexpected host call."));
        object[] values = [test.X, test.Y];
        foreach (var prepared in new[] { false, true })
        {
            try
            {
                var actual = (int)(prepared ? runner.Run(values) : runner.RunChecked(values));
                Require(actual == test.Expected, $"{test.Name} returned {actual}, expected {test.Expected}.");
            }
            catch (OverflowException) when (test.Expected is null) { }
        }
    }

    private static void ReferenceFailure(Test test)
    {
        var source = new SourceText(test.Preview.Text, test.Name + ".gv");
        var compilation = new GiveCompilation([SyntaxTree.ParseGiveText(source)], entries: ["Sample.main"]);
        Require(compilation.Model == null && !compilation.Diagnostics.IsEmpty, $"{test.Name} unexpectedly compiled.");
        var first = compilation.Diagnostics[0];
        var issue = first.Diagnostic;
        bool matches = test.CheckoutSpan is { } span ? issue.Span == span : issue.Span.Start == test.Offset;
        Require(first.Document == source && matches && (test.Code == null || issue.Code == test.Code),
            $"{test.Name} expected a refusal at {test.CheckoutSpan?.Start ?? test.Offset}, got {issue}.");
    }

    private void Compile(Test test)
    {
        if (compiler == null) return;
        CheckFrontend(compiler, test);
        object[] args = [test.Preview.Text];
        var compile = compiler.Runner("Browser.main");
        var error = compiler.Runner("Playground.ErrorOffset");
        var bytes = (byte[])compile.Run(args);
        Require(bytes.SequenceEqual((byte[])compile.RunChecked(args)), $"{test.Name} module mismatch.");
        int offset = (int)error.Run(args);
        Require(offset == test.Offset && (int)error.RunChecked(args) == test.Offset,
            $"{test.Name} expected error offset {test.Offset}, got {offset}.");
        Require((bytes.Length == 0) == (offset >= 0), $"{test.Name} partial or missing module.");
        if (bytes.Length > 0) Program.Save(Path.Combine(output, test.Name + ".wasm"), bytes);
        else
        {
            var diagnostic = compiler.Runner("Playground.DiagnosticBytes");
            var detail = (byte[])diagnostic.Run(args);
            Require(detail.Length > 0 && detail.SequenceEqual((byte[])diagnostic.RunChecked(args)),
                $"{test.Name} diagnostic mismatch.");
            Program.Save(Path.Combine(output, test.Name + ".diagnostic"), detail);
        }
    }

    private void Programs()
    {
        Example[] examples = [
            new("input", "x", "p.x", int.MinValue, 1, int.MinValue),
            new("constant", "42", "42", 1, 2, 42),
            new("precedence", "x 3 + y *", "(p.x + 3) * p.y", 4, 5, 35),
            new("associate", "x 4 3 - -", "p.x - (4 - 3)", 7, 0, 6),
            new("authored", "x group group", "((p.x))", -8, 0, -8),
            new("spaces", " \tx\r\n y  + 10 *\t", "(p.x + p.y) * 10", -2, 8, 60),
            new("shared", "x x -", "p.x - p.x", 99, 8, 0),
            new("squares", "x x * y y * +", "p.x * p.x + p.y * p.y", 3, 4, 25),
            new("limit", "2147483647", "2147483647", 0, 0, int.MaxValue),
            new("overflow", "x 1 + 1 -", "p.x + 1 - 1", int.MaxValue, 0, null)
        ];
        foreach (var example in examples)
        {
            var preview = Preview(example.Steps, example.Expression);
            Require(seed.Compare("Pilot.BrowserSource", example.Steps) == preview.Text, "Preview differs from final source.");
            cases.Add(new(example.Name, example.Steps, preview, -1, example.X, example.Y, example.Expected));
        }
    }

    private Observation Edit(string steps, Observation preview, int offset, string text, string expected, bool complete = true,
        string history = "", string declarations = "")
    {
        var edited = Observation.Read(seed.Compare("Pilot.BrowserEdit", steps, history, preview.Text, offset, text, complete));
        CheckMap(edited, Document(expected, declarations));
        return edited;
    }

    private void Recovery()
    {
        var hole = Preview("x ? +", "p.x + /* value */");
        int missing = Find(hole.Text, "*/;") + 2;
        int literal = Array.FindIndex(hole.Events, e => e.Token.Missing);
        Require(literal >= 0 && hole.Events[literal].Token == new Lexeme("", "/* value */",
            Missing: true, Diagnostic: "missing operand"), "Missing operand changed.");
        Locate("x ? +", hole, missing, literal);
        Locate("x ? +", hole, missing - 1, literal);
        Locate("x ? +", hole, missing + 1, literal + 2);
        cases.Add(new("missing", "x ? +", hole, missing, 0, 0, null));
        var fixedHole = Edit("x ? +", hole, missing, "12", "p.x + /* value */12");
        Require(fixedHole.Events[literal].Token == new Lexeme("12", "/* value */"), "Recovery diagnostic survived.");
        cases.Add(new("filled", "", fixedHole, -1, 5, 0, 17));
        Reject("BrowserEdit", "x ? +", "", hole.Text, missing - 1, "12", true);

        var skip = Preview("x @ +", "p.x + @0");
        int at = Find(skip.Text, "@0");
        int damaged = Array.FindIndex(skip.Events, e => e.Token.Skipped == "@");
        Require(damaged >= 0 && skip.Events[damaged].Token == new Lexeme("0", Skipped: "@",
            Diagnostic: "skipped character"), "Skipped text changed.");
        Locate("x @ +", skip, at, damaged);
        Locate("x @ +", skip, at + 1, damaged);
        cases.Add(new("skipped", "x @ +", skip, at, 0, 0, null));
        var repaired = Edit("x @ +", skip, at, "19", "p.x + 19");
        cases.Add(new("repaired", "", repaired, -1, 2, 0, 21));

        var both = Preview("? @ +", "/* value */ + @0");
        var partial = Edit("? @ +", both, Find(both.Text, "@0"), "5", "/* value */ + 5", false);
        Require(partial.Events.Count(e => e.Token.Missing) == 1, "Unrelated hole changed.");
        Reject("BrowserEdit", "? @ +", "", both.Text, Find(both.Text, "@0"), "5", true);

        var large = Preview("2147483648", "2147483648");
        int digit = Find(large.Text, "2147483648");
        Locate("2147483648", large, digit, Array.FindIndex(large.Events, e => e.Token.Text == "2147483648"));
        cases.Add(new("range", "2147483648", large, digit, 0, 0, null));
        var smaller = Edit("2147483648", large, digit + 9, "7", "7");
        cases.Add(new("smaller", "", smaller, -1, 0, 0, 7));
    }

    private void SequentialEdits()
    {
        const string steps = "? group ? group +";
        var original = Preview(steps, "(/* value */) + (/* value */)");
        int first = Find(original.Text, "*/)") + 2;
        int second = original.Text.LastIndexOf("*/)", StringComparison.Ordinal) + 2;
        var one = Edit(steps, original, first, "12", "(/* value */12) + (/* value */)", false);
        var history = $"{first}:12\n";
        int row = Array.FindIndex(one.Events, e => e.Token.Missing);
        Locate(steps, one, second + 2, row, history);
        var both = Edit(steps, one, second + 2, "30", "(/* value */12) + (/* value */30)", true, history);
        Require(both.Events.All(e => !e.Token.Missing), "Second missing operand survived.");
        cases.Add(new("sequential", "", both, -1, 0, 0, 42));
        Reject("BrowserEdit", steps, history, original.Text, second, "30", true);
        Reject("BrowserEdit", steps, history, one.Text, second, "30", true);
        foreach (string invalid in new[] { $"{first}:12", $"{first}:\n", $"{first}:1:2\n", "0:3\n" })
            Reject("BrowserOccurrence", steps, invalid, one.Text, second + 2);
        Preview(steps, "(/* value */) + (/* value */)").Check(original, "Earlier missing operands");
    }

    private void Locations()
    {
        const string steps = "x x -";
        var shared = cases.Single(c => c.Steps == steps).Preview;
        string text = shared.Text;
        int first = Find(text, "p.x") + 2;
        int last = text.LastIndexOf("p.x", StringComparison.Ordinal) + 2;
        int row = Array.FindIndex(shared.Events, e => e.Start == first && e.Kind == "Token");
        int other = Array.FindIndex(shared.Events, e => e.Start == last && e.Kind == "Token");
        Require(row != other && shared.Events[row].Parent != shared.Events[other].Parent, "Merged occurrences.");
        Locate(steps, shared, first, row);
        Locate(steps, shared, last, other);
        Locate(steps, shared, -1, -1);
        Locate(steps, shared, text.Length, shared.Events.Length - 1);
        Locate(steps, shared, text.Length - 1, shared.Events.Length - 1);
        int emoji = Find(text, "🧮");
        int access = Array.FindIndex(shared.Events, e => e.Token.Text == "public");
        Locate(steps, shared, emoji, access);
        Locate(steps, shared, emoji + 1, access);
        var minus = Array.FindIndex(shared.Events, e => e.Token.Text == "-");
        foreach (int i in new[] { first + 1, first + 2, first + 3 }) Locate(steps, shared, i, minus);
        var edited = Edit(steps, shared, last, "y", "p.x - p.y");
        cases.Add(new("edited", "", edited, -1, 11, 7, 4));
        Preview(steps, "p.x - p.x").Check(shared, "Original snapshot");
        Reject("BrowserOccurrence", steps, "", edited.Text, first);
        Reject("BrowserOccurrence", steps, "", text, -2);
        Reject("BrowserOccurrence", steps, "", text, text.Length + 1);
        Reject("BrowserEdit", steps, "", edited.Text, last, "y", true);
        foreach (int offset in new[] { -1, 0, emoji, first - 2, first - 1, first + 1, first + 2, text.Length })
            Reject("BrowserEdit", steps, "", text, offset, "y", true);
        foreach (string replacement in new[] { "", "5", "x + y", "return", "x/* */" })
            Reject("BrowserEdit", steps, "", text, last, replacement, true);
    }

    private void BaseChecks()
    {
        Programs();
        Locations();
        Recovery();
        SequentialEdits();
        foreach (var steps in new[] { "", " \t", "+", "x *", "group", "x y", "x 2 + 3", "x/y",
            "1;return", "/* comment */", "123a", "-1", "x 🧮 +", "x ? +", "x @ +" })
            Reject("BrowserSource", steps);
    }

    public void Run(string? filter)
    {
        if (filter is null or "applications") ApplicationChecks();
        if (filter is null or "records") ConstructChecks();
        if (filter is null or "base") BaseChecks();
        Console.WriteLine($"PASS {locations} lookups and {refusals} refused constructions or edits, checked and prepared.");
        foreach (var test in cases)
        {
            if (test.Offset == -1) Reference(test); else ReferenceFailure(test);
        }
        Console.WriteLine($"PASS {cases.Count} source maps, {cases.Count(c => c.Offset < 0)} reference programs.");
        foreach (var test in cases)
        {
            try { Compile(test); }
            catch (Exception error) { throw new InvalidDataException($"{test.Name}: {error.Message}", error); }
        }
        var file = filter == null ? "cases.json" : $"cases.{filter}.json";
        Program.SaveJson(Path.Combine(output, file), cases);
        if (compiler != null) Console.WriteLine($"PASS {cases.Count} browser compiler module and diagnostic comparisons.");
    }
}
