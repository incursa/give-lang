// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Exercise the same statements across the retained plan boundary. Partial
// evaluation of a value must never discard a serial completion edge.
internal static class CompletionPartitionChecks
{
    private static int checks;
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Completion partition: " + label);
        checks++;
    }

    private static object Observe(Func<object> run)
    {
        try { return run(); }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure) { return failure; }
    }

    private static void Compare(EntryPackage model, string name, params (int Input, object Expected)[] cases)
    {
        foreach (bool specialize in new[] { false, true })
        {
            var package = EntryPackage.Read((specialize ? GiveSpecialization.Apply(model) : model).Write());
            var route = package.Link([name], [])[name];
            var runner = new EntryRunner(route, (_, _) => throw new Exception("Unexpected host"));
            var other = new AsyncEntryRunner(route, (_, _, _) => throw new Exception("Unexpected async host"));
            foreach (var (input, expected) in cases)
            {
                var actual = new[] {
                    Observe(() => runner.RunChecked([input])),
                    Observe(() => runner.Run([input])),
                    Observe(() => other.RunCheckedAsync([input]).GetAwaiter().GetResult()),
                    Observe(() => other.RunAsync([input]).GetAwaiter().GetResult())
                };
                Check(actual.All(value => value.Equals(expected)),
                    $"{name}({input}), specialized={specialize}, expected {expected}, saw {string.Join(", ", actual)}");
            }
        }
    }

    private static string Repeat(int count) => string.Concat(Enumerable.Repeat("if (n > 0) { x = x + 1; }\n", count));

    internal static void Run()
    {
        foreach (int count in new[] { 42, 43, 101, 200, 600 })
        {
            var program = new SourceText("namespace Tally; public serial int main(int n) { var x=0;\n" +
                Repeat(count) + "return x; }", "Tally.gv");
            var model = new GivePackage([program]).Model;
            Check(model.Definitions.All(d => d.Plan.Steps.Length <= Plan.MaxActivities), "activity cap");
            Check((model.Definitions.Length == 1) == (count == 42), "first split");
            Compare(model, "Tally.main", (1, count), (0, 0), (-1, 0));
        }
        // Count only the active guards, with arbitrary producer and use
        // distances across multiple cuts. Check every original add span.
        var increments = string.Concat(Enumerable.Range(0, 200).Select(i =>
            $"if (n > {i}) {{ x = x + {i + 1}; }}\n"));
        var text = "serial int main(int n) { var x=0;\n" + increments + "return x; }";
        var tree = SyntaxTree.ParseGiveText(new(text, "Tally.gv"));
        var analysis = DataCompiler.ObserveApplication(tree, out var sites);
        var transform = analysis.Transform ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
        var expected = Enumerable.Range(1, 200).Select(i => "x + " + i).ToHashSet();
        int calls = 0;
        foreach (var def in transform.Package.Definitions)
        {
            var spans = sites.For(def.Plan);
            Check(spans.Count == def.Plan.Steps.Length, "slot count");
            foreach (var step in def.Plan.Steps)
            {
                var op = step.Activity;
                var span = spans[op.Id - 1];
                if (op.Name == "Add")
                    Check(expected.Remove(text.Substring(span.Start, span.Length)), "lost add position");
                if (op.Name.StartsWith("call.", StringComparison.Ordinal))
                {
                    calls++;
                    Check(span == default, "synthetic call has a span");
                }
            }
        }
        Check(expected.Count == 0 && calls > 1, "incomplete source coverage");
        var reopened = TransformPlan.Read(transform.Write());
        Compare(reopened.Package, reopened.Name, (0, 0), (1, 1), (12, 78), (200, 20100), (int.MaxValue, 20100));
        var route = reopened.Package.Link([reopened.Name], [])[reopened.Name];
        foreach (bool reference in new[] { true, false })
        {
            object Invoke(int limit)
            {
                var runner = new EntryRunner(route, (_, _) => throw new Exception(), null, 0, limit);
                return reference ? runner.RunChecked([12]) : runner.Run([12]);
            }
            Check(Invoke(calls).Equals(78), "exact dispatch limit");
            try { Invoke(calls - 1); throw new Exception("Missing dispatch refusal"); }
            catch (EntryCallLimitException) { checks++; }
        }

        // Force both whole and guarded work, including an unused value
        // and a caught failure. Reverse the possible faults in a new pin.
        const string div = "if (n == 0) { x = x + 7 / n; }";
        const string overflow = "if (n < 2) { x = x + 2147483647; }";
        foreach (bool reverse in new[] { false, true })
        {
            var library = new SourceText($$"""
                namespace Pricing;
                private int Safe(int n) { return Recover(8/n, 9); }
                public serial int Rate(int n) {
                    var x=1;
                    var saved=Safe(n);
                    {{Repeat(70)}}
                    {{(reverse ? overflow : div)}}
                    {{Repeat(70)}}
                    {{(reverse ? div : overflow)}}
                    {{Repeat(70)}}
                    return saved;
                }
                """, "Pricing.gv");
            var client = new SourceText("""
                namespace Shop;
                import Pricing;
                public int main(int n) { return Rate(n); }
                public int Backup(int n) { return if (n < 2) { 17 } else { Rate(n) }; }
                """, "Shop.gv");
            var bytes = GiveModule.Create("Pricing", [library]).Write();
            var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            string[] exports = ["Shop.main", "Shop.Backup"];
            var direct = new GivePackage([library, client], entries: [.. exports]).Model;
            var loaded = new GivePackage([client], modules: [pin], entries: [.. exports]).Model;
            Check(direct.Write().SequenceEqual(loaded.Write()), "pin drift");
            var invalid = new SourceText(client.Text.Replace("if (n < 2) { 17 } else { Rate(n) }",
                "Recover(Rate(n), 17)"), "Shop.gv");
            try { _ = new GivePackage([invalid], modules: [pin]).Model; throw new Exception("Caught required work"); }
            catch (InvalidDataException e) when (e.Message.Contains("GV4003")) { checks++; }
            // Loading a pin preserves the selected definitions and faults.
            foreach (var app in new[] { direct, loaded })
            {
                Compare(app, "Shop.main", (0, reverse ? ScalarFailure.Overflow : ScalarFailure.DivisionByZero),
                    (1, ScalarFailure.Overflow), (2, 4), (3, 2));
                Compare(app, "Shop.Backup", (0, 17), (1, 17), (2, 4));
            }
        }
        var recovery = new SourceText($$"""
            namespace Price;
            private int Safe(int n) { return Recover(8/n, 9); }
            public serial int main(int n) {
                var x = 0;
                {{Repeat(90)}}
                var saved = Safe(n);
                {{Repeat(110)}}
                return saved + x;
            }
            """);
        Compare(new GivePackage([recovery]).Model, "Price.main", (0, 9), (1, 208), (-1, -8));
        GuardedCalls();
        NestedReturns();
        Iteration();
        Console.WriteLine($"PASS {checks} serial completion checks");
    }

    private static void GuardedCalls()
    {
        const string fault = "13 / (n - 1)";
        var branch = $$"""
            serial int Rate(int n) {
                var x = 0;
                if (n < 0) { return -1; }
                {{Repeat(70)}}
                var required = {{fault}};
                {{Repeat(130)}}
                return x;
            }
            """;
        var source = new SourceText("namespace Cost; public " + branch);
        var package = new GivePackage([source]).Model;
        Compare(package, "Cost.Rate", (-1, -1), (0, 0), (1, ScalarFailure.DivisionByZero), (2, 200));
        var route = EntryPackage.Read(package.Write()).Link(["Cost.Rate"], [])["Cost.Rate"];
        var sync = new EntryRunner(route, (_, _) => throw new Exception(), null, 0, callLimit: 0);
        var other = new AsyncEntryRunner(route, (_, _, _) => throw new Exception(), callLimit: 0);
        foreach (Func<int, object> run in new Func<int, object>[] {
            n => sync.Run([n]), n => sync.RunChecked([n]),
            n => other.RunAsync([n]).GetAwaiter().GetResult(), n => other.RunCheckedAsync([n]).GetAwaiter().GetResult()
        })
        {
            Check(run(-1).Equals(-1), "skipped work charged a call");
            try { run(2); throw new Exception("Missing dispatch refusal"); }
            catch (EntryCallLimitException) { checks++; }
        }

        var init = branch + "\nconst int Seed = Rate(1);\nint main(){return Seed;}";
        var tree = SyntaxTree.ParseGiveText(new(init, "Seed.gv"));
        var trace = DataCompiler.TraceBuild(tree);
        var (line, column) = new SourceText(init).GetLinePosition(init.IndexOf(fault, StringComparison.Ordinal));
        Check(trace.Diagnostic?.Code == "GV2015" && trace.Events.Any(e => e.Operation == "Div" &&
            e.Phase == "fault" && e.Line == line + 1 && e.Column == column + 1),
            "lost constant fault at " + trace.Diagnostic);
        Check(DataCompiler.TraceBuild(tree, 1).Diagnostic == trace.Diagnostic, "short trace masked fault");
        foreach ((int input, string value) in new[] { (-1, "-1"), (2, "200") })
        {
            var text = init.Replace("Rate(1)", $"Rate({input})", StringComparison.Ordinal);
            var evaluation = DataCompiler.TraceBuild(SyntaxTree.ParseGiveText(new(text, "Seed.gv")));
            Check(evaluation.Success && evaluation.Events.Last().Operation == "Freeze" &&
                evaluation.Events.Last().Value == value, "wrong frozen result");
            Check(evaluation.Events.Count(e => e.Operation == "Add") == (input < 0 ? 0 : 200),
                "wrong addition demand");
        }
    }

    private static void NestedReturns()
    {
        string Source(int depth) => "namespace Price; public serial int main(int n) {var x = 0;\n" +
            string.Concat(Enumerable.Range(0, depth).Select(i =>
                $"if (n == {i}) {{ return x; }} x = x + 1;\n")) + "return x;}";
        var model = new GivePackage([new SourceText(Source(256), "Price.gv")]).Model;
        Compare(model, "Price.main", (-1, 256), (0, 0), (12, 12), (95, 95), (254, 254), (255, 255), (256, 256));
        var wide = new GivePackage([new SourceText(Source(257), "Price.gv")]).Model;
        Compare(wide, "Price.main", (-1, 257), (0, 0), (256, 256), (257, 257));

        // The first field alone could return successfully. An earlier
        // serial record must still finish, even on the early exit.
        var products = new SourceText($$"""
            namespace Shop;
            record Pair { int first; int second; }
            public serial int main(int n) {
                var x = 0;
                var y = 0;
                var pair = Pair(n, 12 / (n + 1));
                if (n < 0) { return -1; }
                {{string.Concat(Enumerable.Repeat("if (n > 0) { x=x+1; } else { y=y+3; }\n", 200))}}
                return x + y + pair.first;
            }
            """);
        Compare(new GivePackage([products]).Model, "Shop.main", (-2, -1), (-1, ScalarFailure.DivisionByZero),
            (0, 600), (1, 201), (2, 202), (int.MaxValue, ScalarFailure.Overflow));
    }

    private static void Iteration()
    {
        var client = new SourceText($$"""
            namespace Tally;
            public int main(int n) {
                var x = 0;
                for (var i = 0; i < 6; i++) {
                    if (i == 1) { continue; }
                    if (i == 3) { break; }
                    serial review {
                        {{Repeat(80)}}
                        var required = 12 / (n - i);
                        {{Repeat(120)}}
                    }
                }
                return x;
            }
            """);
        var package = new GivePackage([client]).Model;
        Compare(package, "Tally.main", (-1, 0), (0, ScalarFailure.DivisionByZero), (1, 400),
            (2, ScalarFailure.DivisionByZero), (3, 400), (5, 400));
        var entry = EntryPackage.Read(package.Write()).Link(["Tally.main"], [])["Tally.main"];
        var sync = new EntryRunner(entry, (_, _) => throw new Exception());
        foreach (bool reference in new[] { false, true })
        {
            object Run(IterationOptions options, CancellationToken token = default) =>
                reference ? sync.RunChecked([1], token, options) : sync.Run([1], token, options);
            Check(Run(new(4)).Equals(400), "visit budget");
            try { Run(new(3)); throw new Exception("Missing visit refusal"); }
            catch (IterationLimitException) { checks++; }
            using var stop = new CancellationTokenSource();
            try
            {
                Run(new(observe: e => { if (e.Phase == IterationPhase.Visit) stop.Cancel(); }), stop.Token);
                throw new Exception("Missing stop");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { checks++; }
        }
    }
}
