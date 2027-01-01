// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FunctionPartitionChecks
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Function partition: " + detail);
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text + "\n", count));

    private static SyntaxTree Parse(string text) => SyntaxTree.ParseGiveText(new SourceText(text, "Rates.gv"));

    private static TransformPlan Build(string text, out ApplicationSites origins)
    {
        var tree = Parse(text);
        var result = DataCompiler.ObserveApplication(tree, out origins);
        if (result.Transform is not { } plan || !result.Diagnostics.IsEmpty)
            throw new Exception(string.Join("\n", result.Diagnostics));
        Check(DataCompiler.AnalyzeGive(tree).Transform!.Write().SequenceEqual(plan.Write()), "unstable plan");
        Check(plan.Package.Definitions.All(d => d.Plan.Steps.Length <= Plan.MaxActivities), "slot cap");
        return plan;
    }

    private static EntryRunner Runner(TransformPlan plan, int? calls = null)
    {
        var restored = TransformPlan.Read(plan.Write());
        return new(restored.Package.Link([restored.Name], [])[restored.Name],
            (_, _) => throw new Exception("Unexpected host"), null, 0, calls);
    }

    private static void Expect(object expected, Func<object> run)
    {
        object actual;
        try { actual = run(); }
        catch (Exception error) when (expected.Equals(error.GetType())) { return; }
        Check(actual.Equals(expected), $"expected {expected}, saw {actual}");
    }

    internal static void Run()
    {
        Threshold();
        EarlyReturns();
        Siblings();
        LoopState();
        ConstantAndSerial();
        IndivisibleBodies();
        Console.WriteLine("PASS bounded function splitting, retained calls, guarded results, demand, limits and spans");
    }

    private static void Threshold()
    {
        // One argument, a test, 125 increments, the merge and a final add.
        // One more increment without the final add needs exactly 257 slots.
        string Source(int count, string result) => $$"""
            int main(int n) {
                var x = n;
                if (n > 0) {
                    {{Repeat("x = x + 1;", count)}}
                }
                return {{result}};
            }
            """;
        var atLimit = DataCompiler.AnalyzeGive(Parse(Source(125, "x + n")));
        Check(atLimit.Scalar is { } scalar && scalar.Body.Steps.Length == Plan.MaxActivities, "256 must still fit");
        var text = Source(126, "x");
        var plan = Build(text, out var sites);
        Check(plan.Package.Definitions.Length == 2, "first split");
        var sourceAdds = new HashSet<TextSpan>();
        foreach (var def in plan.Package.Definitions)
        {
            var spans = sites.For(def.Plan);
            Check(spans.Count == def.Plan.Steps.Length, "wrong map length");
            foreach (var step in def.Plan.Steps)
            {
                var op = step.Activity;
                var span = spans[op.Id - 1];
                if (op.Name == "Add")
                    Check(sourceAdds.Add(span) && text.Substring(span.Start, span.Length).Contains('+'), "lost add");
                else if (op.Form == Form.Argument || op.Name.StartsWith("call.", StringComparison.Ordinal))
                    Check(span == default, "invented source stop");
            }
        }
        Check(sourceAdds.Count == 126, "missing source operation");
        var runner = Runner(plan);
        foreach (bool check in new[] { false, true })
        {
            object Run(int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
            Expect(-1, () => Run(-1));
            Expect(132, () => Run(6));
            Expect(typeof(OverflowException), () => Run(int.MaxValue));
        }
        // At 257 the existing suffix split fits exactly and carries the
        // branch test into its continuation. One more add spans every cut.
        Check(plan.Package.Definitions.Any(d => d.Name.Contains(".Continuation.", StringComparison.Ordinal)
            && d.Plan.Steps.Length == Plan.MaxActivities), "existing continuation changed");
        var guarded = Build(Source(126, "x + n"), out _);
        var limited = Runner(guarded, 0);
        Expect(0, () => limited.Run([0]));
        Expect(typeof(EntryCallLimitException), () => limited.Run([1]));
        Expect(0, () => limited.RunChecked([0]));
        Expect(typeof(EntryCallLimitException), () => limited.RunChecked([1]));
        Expect(128, () => Runner(guarded, 1).Run([1]));
        Expect(typeof(OperationCanceledException), () => runner.RunChecked([1], new CancellationToken(true)));
        Expect(127, () => runner.RunChecked([1]));

        var shared = Build($$"""
            int Rate(int n) { var x = n; if (n > 0) { {{Repeat("x = x + 1;", 70)}} } return x; }
            int main(int n) { return Rate(Rate(n)); }
            """, out _);
        var definitions = shared.Package.Definitions;
        Check(definitions.Length == 2 &&
            definitions.Single(d => d.Name == shared.Name).Plan.Steps.Count(s => s.Activity.Name == "call.Program.Rate") == 2,
            "one retained definition and two invocations");
        Expect(141, () => Runner(shared).Run([1]));
    }

    private static void EarlyReturns()
    {
        string arms = string.Concat(Enumerable.Range(0, 80).Select(i => $"if (n == {i}) {{ return {2 * i}; }}\n"));
        string text = $$"""
            int Price(int n) {
                {{arms}}
                return 17 / (n - 80);
            }
            int main(int n) { return Price(n); }
            """;
        var plan = Build(text, out var sites);
        Check(plan.Package.Definitions.Length is > 2 and < 10, "unnecessary per-case calls");
        var fault = plan.Package.Definitions.SelectMany(d => d.Plan.Steps.Where(s => s.Activity.Name == "Div")
            .Select(s => sites.For(d.Plan)[s.Activity.Id - 1])).Single();
        Check(text.Substring(fault.Start, fault.Length) == "17 / (n - 80)", "fault location");
        var runner = Runner(plan);
        for (int n = -1; n <= 81; n++)
        {
            object expected = n == 80 ? typeof(DivideByZeroException) : n is >= 0 and < 80 ? 2 * n : 17 / (n - 80);
            Expect(expected, () => runner.RunChecked([n]));
            Expect(expected, () => runner.Run([n]));
        }
        var typo = text.Replace("n == 79", "unknown == 79", StringComparison.Ordinal);
        var issue = DataCompiler.AnalyzeGive(Parse(typo)).Diagnostics.First();
        Check(issue.Code == "MS5105" && issue.Span.Start == typo.IndexOf("unknown", StringComparison.Ordinal),
            "binding error hidden by plan size");

        // An activity count and a guard depth are different limits.
        string Chain(int count) => "int main(int n) {" +
            string.Concat(Enumerable.Range(0, count).Select(i => $"if (n == {i}) {{ return {i}; }}\n")) +
            "return -1;}";
        var deepest = Runner(Build(Chain(256), out _));
        Expect(255, () => deepest.Run([255]));
        Expect(-1, () => deepest.RunChecked([256]));
        var wider = Runner(Build(Chain(257), out _));
        Expect(256, () => wider.Run([256]));
        Expect(-1, () => wider.RunChecked([257]));
    }

    // Each branch changes two independent prices. Only the chosen price
    // may fail, even if both producers are returned by one private helper.
    private static void Siblings()
    {
        var lib = new SourceText($$"""
            namespace Rates;
            public int Quote(int n) {
                var x = 120 / n;
                var y = 2147483647 + n;
                if (n >= 0) {
                    {{Repeat("if (n < 100) { x = x + 1; y = y - 1; }", 68)}}
                }
                return if (n == 0 || n == 2) { y } else { x };
            }
            """, "Rates.gv");
        var app = new SourceText("""
            namespace Desk;
            import Rates;
            public int main(int n) { return Quote(n); }
            public int Safe(int n) { return Recover(Quote(n), -7); }
            """, "Desk.gv");
        var bytes = GiveModule.Create("Rates", [lib]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var source = new GivePackage([app, lib], entries: ["Desk.main", "Desk.Safe"]).Model;
        var pinned = new GivePackage([app], modules: [pin], entries: ["Desk.main", "Desk.Safe"]).Model;
        Check(source.Write().SequenceEqual(pinned.Write()), "source vs pin");
        Check(source.Definitions.Any(d => d.Plan.Steps.Any(s => s.Activity.Name == "Record")), "missing joint result");
        foreach (var model in new[] { source, GiveSpecialization.Apply(pinned) })
        foreach (string name in new[] { "Desk.main", "Desk.Safe" })
        {
            var route = EntryPackage.Read(model.Write()).Link([name], [])[name];
            var sync = new EntryRunner(route, (_, _) => throw new Exception());
            var asyncRunner = new AsyncEntryRunner(route, (_, _, _) => throw new Exception());
            foreach (int n in new[] { -1, 0, 1, 2, 99, 100, int.MaxValue, 0 })
            {
                object expected = n switch
                {
                    0 => int.MaxValue - 68,
                    2 when name == "Desk.Safe" => -7,
                    2 => typeof(OverflowException),
                    _ => 120 / n + (n is > 0 and < 100 ? 68 : 0)
                };
                Expect(expected, () => sync.Run([n]));
                Expect(expected, () => sync.RunChecked([n]));
                Expect(expected, () => asyncRunner.RunAsync([n]).GetAwaiter().GetResult());
                Expect(expected, () => asyncRunner.RunCheckedAsync([n]).GetAwaiter().GetResult());
            }
        }
    }

    private static void LoopState()
    {
        var plan = Build($$"""
            int main(int n) {
                var a = 0;
                var b = 0;
                for (var i = 0; i < 4; i++) {
                    {{Repeat("if (i < n) { a = a + 1; b = b + 2; }", 100)}}
                }
                return a + b;
            }
            """, out var sites);
        int adds = 0;
        foreach (var def in plan.Package.Definitions)
        {
            var map = sites.For(def.Plan);
            foreach (var step in def.Plan.Steps)
            {
                var op = step.Activity;
                if (op.Name == "Add" && map[op.Id - 1].Length > 0) adds++;
                if (op.Name is "Record" || op.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                    op.Name.StartsWith("call.", StringComparison.Ordinal))
                    Check(map[op.Id - 1] == default, "synthetic loop expression has a source location");
            }
        }
        Check(adds == 201, "lost loop arithmetic");
        var runner = Runner(plan);
        foreach (bool check in new[] { true, false })
        {
            int visits = 0;
            object Run(int n, int limit)
            {
                var iterations = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                return check ? runner.RunChecked([n], default, iterations) : runner.Run([n], default, iterations);
            }
            Expect(900, () => Run(3, 4));
            Check(visits == 4, "a split introduced an iteration");
            Expect(typeof(IterationLimitException), () => Run(3, 3));
            Expect(0, () => Run(0, 4));
        }
    }

    private static void ConstantAndSerial()
    {
        const string fault = "13 / (n - 2)";
        string helper = $$"""
            int Rate(int n) {
                var x = n;
                if (n > 0) {
                    {{Repeat("x = x + 1;", 80)}}
                    x = x + {{fault}};
                    {{Repeat("x = x + 1;", 80)}}
                }
                return x;
            }
            """;
        string init = helper + "\nconst int Base = Rate(2);\nint main(){return Base;}";
        var trace = DataCompiler.TraceBuild(Parse(init));
        var div = trace.Events.Single(e => e.Operation == "Div");
        var (line, column) = new SourceText(init).GetLinePosition(init.IndexOf(fault, StringComparison.Ordinal));
        Check(trace.Diagnostic?.Code == "GV2015" && div.Function == "Rate" && div.Phase == "fault" &&
            div.Line == line + 1 && div.Column == column + 1, "constant operation lost its span");
        Check(trace.Events.All(e => e.Operation != "Freeze") &&
            DataCompiler.TraceBuild(Parse(init), 1).Diagnostic == trace.Diagnostic, "trace cap masked a build failure");
        var good = Parse(init.Replace("Rate(2)", "Rate(3)", StringComparison.Ordinal));
        Check(DataCompiler.TraceBuild(good).Events.Last() is { Operation: "Freeze", Value: "176" },
            "constant failed to freeze");
        Expect(176, () => ScalarRunner.RunChecked(DataCompiler.AnalyzeGive(good).Scalar!));

        var serial = Build(helper + """
            serial int main(int n) {
                var before = Rate(n);
                var also = 2147483647 + n;
                return 5;
            }
            """, out _);
        var runner = Runner(serial);
        foreach (bool check in new[] { false, true })
        {
            object Run(int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
            Expect(typeof(DivideByZeroException), () => Run(2));
            Expect(typeof(OverflowException), () => Run(3));
            Expect(5, () => Run(0));
        }
    }

    private static void IndivisibleBodies()
    {
        string adds = Repeat("x = x + 1;", 150);
        void Intact(string text, string operation)
        {
            var model = new GivePackage([new SourceText(text, "Desk.gv")]).Model;
            var body = EntryPackage.Read(model.Write()).Definitions.Single().Plan;
            Check(body.Steps.Length > Plan.MaxActivities &&
                body.Steps.Any(s => s.Activity.Name.Contains(operation, StringComparison.Ordinal)),
                "Moved a host operation or borrowed view");
        }
        Intact($$"""
            namespace Desk;
            read int Lookup(int n);
            public int main(int n) { var x = Lookup(n); {{adds}} return x; }
            """, "Lookup");
        Intact($$"""
            namespace Desk;
            public int main(bytes b) { var x = ByteAt(Slice(b, 0, 1), 0); {{adds}} return x; }
            """, "ByteAt");
    }
}
