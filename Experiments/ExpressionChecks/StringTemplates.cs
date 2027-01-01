// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class StringTemplates
{
    private static SyntaxTree Read(string source) =>
        SyntaxTree.ParseGiveText(new SourceText(source, "Label.gv"));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("String expression: " + message);
    }

    private static void Invalid(Action action, string scenario)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + scenario);
    }

    private static (ScalarPlan Plan, EntryPackage Entries) Compile(string expr,
        string input = "int", string extra = "", string locals = "")
    {
        var tree = Read("namespace Test; public string main(" + input + " n) { " + locals +
            " return " + expr + "; } " + extra);
        Check(tree.ToFullString() == tree.SourceText.Text, "lost spelling");
        var result = DataCompiler.AnalyzeGive(tree);
        if (result.Scalar == null)
            throw new Exception(tree.SourceText.Text + "\n" + string.Join("\n", result.Diagnostics.Select(tree.SourceText.Format)));
        string bytes = result.Scalar.Write();
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(bytes));
        byte[] package = new GivePackage([tree.SourceText]).Model.Write();
        var saved = EntryPackage.Read(package);
        Check(plan.Write() == bytes && saved.Write().SequenceEqual(package), "unstable wire bytes");
        return (plan, saved);
    }

    private static void Expect((ScalarPlan Plan, EntryPackage Entries) program, object input, object expected)
    {
        var (plan, entries) = program;
        var runner = new EntryRunner(entries.Link(["Test.main"], [])["Test.main"], (_, _) => throw new Exception());
        foreach (var run in new Func<object>[] {
            () => ScalarRunner.RunChecked(plan, input), () => ScalarRunner.Run(plan, input),
            () => runner.RunChecked([input]), () => runner.Run([input]) })
        {
            object actual;
            try { actual = run(); }
            catch (Exception e) when (expected.Equals(e.GetType())) { continue; }
            Check(actual.Equals(expected), $"got {actual}, expected {expected} at {input}");
        }
    }

    private static void Reject(string expression, string code, GiveTextMode mode = GiveTextMode.Inline)
    {
        var tree = Read("namespace Test; public string main(int n) { return " + expression + "; }");
        var binding = DataCompiler.BindGive(tree, mode);
        Check(binding.Diagnostics.Any(d => d.Code == code),
            $"expected {code} in {expression[..Math.Min(expression.Length, 100)]}\n{string.Join("\n", binding.Diagnostics)}");
        Invalid(() => _ = new GivePackage(mode, [tree.SourceText]).Model, "invalid expression in a package");
    }

    public static void Run()
    {
        // Raw and escaped spellings describe the same literal. Compare complete
        // documents on both routes, including an empty and a zero-byte value.
        int pairs = 0;
        foreach (var eol in new[] { "\n", "\r\n", "\r" })
        foreach (var margin in new[] { "", "\t ", "    " })
        foreach (int width in new[] { 3, 4, 7 })
        foreach (string text in new[] { "", "💡\0e\u0301", "path\\n\\u0041", "inner \"\" quote",
            "A" + eol + eol + "  B" + eol + "💡" + eol })
        {
            string fence = new('"', width);
            string raw = fence + eol + margin + text.Replace(eol, eol + margin) + eol + margin + fence;
            var actual = Compile(raw);
            var baseline = Compile(JsonSerializer.Serialize(text));
            Check(actual.Plan.Write() == baseline.Plan.Write() &&
                actual.Entries.Write().SequenceEqual(baseline.Entries.Write()), "changed raw bytes");
            Expect(actual, 3, text);
            pairs++;
        }
        Expect(Compile("\"\"\"\"She typed \"\"\"x\"\"\".\"\"\"\""), 2, "She typed \"\"\"x\"\"\".");
        Expect(Compile("$\"{{{n}}}\\t\\n{n < 0} {n+1}\""), -4, "{-4}\t\ntrue -3");
        Expect(Compile("$\"{$\"nested {n} and {\"x\"}\"}\""), 3, "nested 3 and x");
        Expect(Compile("$$$\"\"\"a {x} {{y}} {{{n}}} z\"\"\""), 2, "a {x} {{y}} 2 z");
        Expect(Compile("$$\"\"\"{{{n}}}\"\"\""), 2, "{2}");
        Expect(Compile("$\"{if (true) { \"ok\" } else { $\"{1/0}\" }}\""), 0, "ok");
        Expect(Compile("$\"{n /* } */ + 1}\""), 1, "2");
        Expect(Compile("Label", extra: "const string Label = $\"{-9223372036854775808} {false}\";"),
            7, "-9223372036854775808 false");
        Expect(Compile("$\"{n / 0} {n + 1}\""), int.MaxValue, typeof(DivideByZeroException));
        Expect(Compile("$\"{n + 1} {n / 0}\""), int.MaxValue, typeof(OverflowException));
        Expect(Compile("if (n < 0) { \"free\" } else { $\"{1 / n}\" }"), -1, "free");
        Expect(Compile("if (n < 0) { \"free\" } else { $\"{1 / n}\" }"), 0, typeof(DivideByZeroException));
        Expect(Compile("$\"{n}\"", "string"), "💡", "💡");

        int substitutions = 0;
        const string helpers = "int Echo(int x){return x;} string Pass(string x){return x;} " +
            "record Item { int number; operation int Get(){return self.number;} }";
        foreach (var term in new[] { "n", "saved", "(n)", "Echo(n)", "Item(n).number", "Item(n).Get()",
            "if (true) { n } else { 1 / 0 }", "n + 0" })
        foreach (var body in new[] { "@", "Pass(@)", "if (true) { @ } else { \"\" }", "( @ ) + \"\"",
            """Pass(@ + $"{""}")""" })
        {
            Expect(Compile(body.Replace("@", "$\"x={" + term + "}\""), extra: helpers, locals: "var saved = n;"),
                int.MinValue, "x=-2147483648");
            substitutions++;
        }
        foreach (var (bad, code) in new[] {
            ("\"\"\"short\"\"", "GV2025"), ("\"\"\"long\"\"\"\"", "GV2025"),
            ("\"\"\"\n one\n  \"\"\"", "GV2027"), ("\"\"\"\n one\"\"\"", "GV2025"),
            ("$\"\"\"\n{n}\n  \"\"\"", "GV2027"), ("$\"{n:000}\"", "GV2026"),
            ("$\"{n,2}\"", "GV2026"), ("$\"{}\"", "GV2026"), ("$\"}\"", "GV2026"),
            ("$\"{n", "GV2026"), ("$$\"\"\"{{n}\"\"\"", "GV2026"), ("$\"{n + }\"", "MS2004"),
            ("$\"{Byte(1)}\"", "GV2029"), ("$\"{SplitLines(\"a\")}\"", "GV2029"),
            ("$\"bad\\q\"", "GV2020"), ("$\"\\uDEAD\"", "GV2020"),
            ("if (true) { \"yes\" } else { $\"{Byte(n)}\" }", "GV2029"),
            ("\"\"\"a\ud800b\"\"\"", "MS5114")
        }) Reject(bad, code);
        Reject("\"\"\"x\"\"\"", "GV2028", GiveTextMode.LegacyExpansion);
        Reject("$\"{n}\"", "GV2028", GiveTextMode.LegacyExpansion);
        string Nest(int n) => Enumerable.Range(0, n).Aggregate("\"x\"", (value, _) => "$\"{" + value + "}\"");
        Expect(Compile(Nest(16)), 4, "x");
        Expect(Compile(Nest(17)), 4, "x");
        string Holes(int n) => "$\"" + string.Concat(Enumerable.Repeat("{n}", n)) + "\"";
        Expect(Compile(Holes(64)), 1, new string('1', 64));
        Expect(Compile(Holes(65)), 1, new string('1', 65));
        Check(!SyntaxTree.ParseText("string main(){return $\"{2}\";}").Diagnostics.IsEmpty,
            "Give syntax leaked into prior profiles");
        Console.WriteLine($"PASS {pairs} raw/escaped pairs with identical plans and packages, {substitutions} substitutions, four paths and bad edits");
        Numbers();
        Effects();
        Modules();
        Locations();
    }

    private static void Numbers()
    {
        var repeated = Compile("$\"{n}, {n}, {n}, {n}\"", "long");
        var separate = Compile("$\"{n} {n/2} {n%10} {n+0}\"", "long");
        var plain = Compile("$\"{n}\"", "long");
        var guarded = Compile("if (n < 0) { $\"{n}\" } else { $\"{1 / n}\" }", "long");
        var narrow = Compile("$\"n={n}\"");
        var control = Compile("\"n=\" + FormatInt(n)");
        Check(narrow.Plan.Write() == control.Plan.Write() &&
            narrow.Entries.Write().SequenceEqual(control.Entries.Write()), "changed explicit int formatting");
        Check(plain.Plan.Version == ScalarPlan.FormatSchema && !plain.Plan.HasTextConstants &&
            repeated.Plan.HasTextConstants && repeated.Plan.Body.Steps.Length == 14 &&
            repeated.Plan.Body.Steps.Count(step => step.Activity.Name == "FormatLong") == 4,
            "long formatting expanded or chose the wrong version");
        Check(Compile("Label", extra: "const string Label = $\"{9223372036854775807}\";").Plan.Version ==
            ScalarPlan.TextSchema, "folded literal should need only text");
        var original = CultureInfo.CurrentCulture;
        var local = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        local.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = local;
            foreach (long n in new[] { long.MinValue, long.MinValue + 1, -1_000_000_000, -4, 0, 1, 9,
                1_000_000_001, 9_007_199_254_740_993, long.MaxValue })
            {
                string s = n.ToString(CultureInfo.InvariantCulture);
                Expect(plain, n, s);
                Expect(repeated, n, string.Join(", ", Enumerable.Repeat(s, 4)));
                Expect(separate, n, FormattableString.Invariant($"{n} {n/2} {n%10} {n}"));
            }
            Expect(guarded, long.MinValue, "-9223372036854775808");
            Expect(guarded, 0L, typeof(DivideByZeroException));
        }
        finally { CultureInfo.CurrentCulture = original; }

        foreach (var sample in new[] { plain, repeated, guarded })
        {
            Check(sample.Entries.Version == EntryPackage.FormatSchema, "retained format schema");
            var composition = ScalarComposition.Create([new("Wide", sample.Plan)], [new("Test.Show", ["Wide"])]);
            Check(ScalarComposition.Read(Encoding.UTF8.GetBytes(composition.Write())).Version == ScalarComposition.FormatSchema,
                "composition format schema");
            var combined = new EntryPackage(narrow.Entries.Definitions, narrow.Entries.Exports, library: composition);
            Check(EntryPackage.Read(combined.Write()).Version == EntryPackage.FormatSchema, "linked format schema");
            static byte[] Wrong(byte[] bytes, string current, string old) =>
                Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(current, old));
            Invalid(() => ScalarPlan.Read(Wrong(Encoding.UTF8.GetBytes(sample.Plan.Write()), ScalarPlan.FormatSchema,
                ScalarPlan.TextSchema)), "new op in old scalar");
            Invalid(() => ScalarComposition.Read(Wrong(Encoding.UTF8.GetBytes(composition.Write()), ScalarComposition.FormatSchema,
                ScalarComposition.TextSchema)), "new op in old composition");
            foreach (var package in new[] { sample.Entries, combined })
                Invalid(() => EntryPackage.Read(Wrong(package.Write(), EntryPackage.FormatSchema,
                    EntryPackage.TextSchema)), "new op in old package");
        }
        Invalid(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(repeated.Plan.Write().Replace("FormatLong", "FormatInt")
            .Replace(ScalarPlan.FormatSchema, ScalarPlan.TextSchema))), "32-bit formatter on a long");
        Console.WriteLine("PASS invariant signed 64-bit decimal, independent and repeated holes, old schema rejections");
    }

    private static void Effects()
    {
        const string source = """
            namespace Test;
            read long Read(int id);
            ordered log int Mark(int id);
            public string main(int n) {
                var first = Mark(1);
                var unused = $"hidden {Read(99)}";
                var shared = Read(10);
                var last = Mark(2);
                if (n == 0) { return "none"; }
                else if (n == 1) { return $"{shared}/{shared}"; }
                else { return $"{Read(20)}+{Read(20)}"; }
            }
            """;
        var entries = EntryPackage.Read(new GivePackage([new(source, "Reads.gv")]).Model.Write());
        var route = entries.Link(["Test.main"], [
            new HostBinding(new("host.Test.Read", ["int"], "long", Effect.Read)),
            new HostBinding(new("host.Test.Mark", ["int"], "int", Effect.Ordered, "log"), "log")
        ])["Test.main"];
        foreach (bool guided in new[] { false, true })
        foreach (var (n, expected, demanded) in new (int, object, int[])[] {
            (0, "none", []), (1, "1/1", [10]), (2, "1+2", [20,20]), (3, "failure 1", [20,20])
        })
        {
            List<int> reads = [], marks = [];
            var runner = new EntryRunner(route, (binding, args) => {
                int id = (int)args[0];
                if (binding.Contract.Effect == Effect.Ordered) { marks.Add(id); return id; }
                reads.Add(id);
                if (n == 3 || id == 99) throw new IOException($"failure {reads.Count}");
                return (long)reads.Count;
            });
            object result;
            try { result = guided ? runner.Run([n]) : runner.RunChecked([n]); }
            // Distinct inputs settle independently even after the first fault.
            // Concat preserves the left failure and all ordered roots drain.
            catch (IOException error) { result = error.Message; }
            Check(result.Equals(expected) && reads.SequenceEqual(demanded) && marks.SequenceEqual([1, 2]),
                $"reads or completion changed at {n}: {result}, {string.Join(',', reads)}, {string.Join(',', marks)}");
        }
        Console.WriteLine("PASS dormant, shared and distinct interpolation reads, failure order and ordered drain");
    }

    private static void Modules()
    {
        foreach (bool scoped in new[] { false, true })
        {
            var source = (scoped ? "namespace Labels; public " : "") +
                "string Show(long n) { return $$\"\"\"value={{Twice(n)}}\"\"\"; } long Twice(long n){return n+n;}";
            var bytes = GiveModule.Create("Labels", Read(source)).Write();
            var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Check(bytes.SequenceEqual(module.Write()), "changed module pin");
            var input = Read((scoped ? "namespace Test; import Labels; public " : "") +
                "string main(long n){return Show(n);}" + (scoped ? "long Twice(long n){return 0;}" : ""));
            var result = module.Link(input).Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.Run(plan, -6L).Equals("value=-12"), "module shifted expression");
            if (scoped)
            {
                var package = new GivePackage([input.SourceText], modules: [module]);
                Expect((plan, EntryPackage.Read(package.Model.Write())), 7L, "value=14");
            }
        }
        Console.WriteLine("PASS raw holes in flat and scoped pinned libraries with private helper shadowing");
    }

    private static void Locations()
    {
        int count = 0;
        foreach (string eol in new[] { "\r", "\n", "\r\n" })
        foreach (string margin in new[] { "", " ", "\t ", " \t" })
        foreach (string label in new[] { "💡", "e\u0301", "𐐀💡🎸" })
        foreach (int quotes in new[] { 3, 4, 7 })
        {
            string fence = new('"', quotes);
            string content = "{" + eol + eol + "  \"" + label + "\": {{n}}," + eol + "\"v\":?" + eol + "}";
            string raw = "$$" + fence + eol + margin + content.Replace(eol, eol + margin) + eol + margin + fence;
            void Location(string expression, string spelling)
            {
                string source = "namespace Test; public string main(int n){return " + expression + ";}";
                var tree = Read(source);
                Check(tree.Diagnostics.IsEmpty, "invalid location fixture " + source);
                var token = tree.Tokens.Single(t => DataCompiler.DecodeTextLiteral(t)?.Contains('?') == true);
                int mark = DataCompiler.DecodeTextLiteral(token)!.IndexOf('?');
                Check(DataCompiler.TextSourceSpan(token, new(mark, 1)) ==
                    new TextSpan(source.IndexOf(spelling, StringComparison.Ordinal), spelling.Length), "wrong mapping " + source);
                Check(DataCompiler.TextSourceSpan(token, new(mark, 0))?.Start == source.IndexOf(spelling, StringComparison.Ordinal),
                    "wrong insertion " + source);
                count++;
            }
            Location(raw, "?");
            Location(JsonSerializer.Serialize(content).Replace("?", "\\u003F"), "\\u003F");
            Location("$\"{{" + label + "}}\\n\\u003f\"", "\\u003f");
        }
        const string seed = "namespace Test; public string main(int n){ return $$\"\"\"\n  💡 {{if(n>0){ $\"{n}\" }else{ \"?\" }}} \n  \"\"\"; }";
        int edits = 0;
        var original = Read(seed);
        foreach (var insert in new[] { "", "\"", "}", "{", "\n", "$", "/*", "$\"{\"", "\r\n", "\ud800" })
        for (int i = 0; i < seed.Length; i++)
        {
            var changed = seed[..i] + insert + seed[(i + 1)..];
            var tree = original.WithChanges([new(new(i, 1), insert)]);
            Check(tree.ToFullString() == changed && tree.Root.DescendantNodes().All(node => node.Span.End <= changed.Length)
                && tree.Diagnostics.All(d => d.Span.End <= changed.Length), "lost malformed source or invalid range");
            _ = EditorModel.Create(tree).GetVisibleSymbols(i);
            edits++;
        }
        Console.WriteLine($"PASS {count} decoded source positions and {edits} incomplete edits");
    }
}
