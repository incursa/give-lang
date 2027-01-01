// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;

internal static partial class ContinuationChecks
{
    private static int Total(int n, int additions) => checked(n + 1 + n * (n - 1) / 2 + additions);

    private static string Increments(int count) => string.Concat(Enumerable.Repeat("value = value + 1;\n", count));

    private static SourceText Readings(int additions, string result = "value") => new($$"""
        namespace Readings;
        public int Total(int n) {
            var value = 0;
            var count = 1;
            for (var i = 0; i < n; i++) {
                value = value + 1;
                count = count + i;
            }
            value = value + count;
            {{Increments(additions)}}
            return {{result}};
        }
        """, "Readings.gv");

    private static void CheckSource(int additions, bool addInput = false)
    {
        var file = Readings(additions, addInput ? "value + n" : "value");
        var tree = SyntaxTree.ParseGiveText(file);
        Require(tree.Diagnostics.IsEmpty && tree.ToFullString() == file.Text, "Invalid test source.");
        var model = new GivePackage([file], entries: [Root]).Model;
        var compilation = new GiveCompilation([tree], entries: [Root]);
        Require(compilation.Diagnostics.IsEmpty && compilation.Model != null &&
            compilation.Model.Write().SequenceEqual(model.Write()), "Parsed document and source package disagree.");
        foreach (var definition in model.Definitions)
        {
            var plan = definition.Plan;
            Require(plan.Steps.Length <= Plan.MaxActivities, $"Oversized body {definition.Name}.");
            if (plan.Steps[plan.Result - 1].Activity.Name == "BlockResult") continue;
            foreach (var step in plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument))
                Require(!step.Activity.Type.StartsWith("locals.", StringComparison.Ordinal),
                    $"Private state escaped through {definition.Name} argument {step.Activity.Id}.");
        }
        Execute(Reopen(model, Root), n => Total(n, additions) + (addInput ? n : 0));
    }

    private static void CheckRecord(int additions)
    {
        var library = new SourceText($$"""
            namespace Readings;
            record Sums { int amount; int count; }
            public int Total(int n) {
                var state = Sums(0, 1);
                for (var i = 0; i < n; i++) {
                    state = Sums(state.amount + 1, state.count + i);
                }
                var value = state.amount + state.count;
                {{Increments(additions)}}
                return value;
            }
            """, "Readings.gv");
        var caller = new SourceText("namespace Desk; import Readings; public int Read(int n) { return Total(n); }", "Desk.gv");
        const string entry = "Desk.Read";
        var source = new GivePackage([caller, library], entries: [entry]).Model;
        var bytes = GiveModule.Create("Readings", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var pinned = new GivePackage([caller], modules: [pin], entries: [entry]).Model;
        Require(source.Write().SequenceEqual(pinned.Write()), "Pin changed the retained definitions.");
        Execute(Reopen(pinned, entry), n => Total(n, additions));
    }

    // A captured record introduces projections between the seed and the range.
    // The prefix forces another cut when the loop won't fit in the last suffix.
    private static void CheckRange(int additions, bool splitAfter)
    {
        const int prefix = 140;
        var file = new SourceText($$"""
            namespace Readings;
            record Rates { int delta; int other; }
            public int Total(int n) {
                var rates = Rates(2, 12 / ((n - 2) * (n - 3)));
                var value = 0;
                {{Increments(prefix)}}
                var count = 1;
                for (var i = 1; i < n + 1; i++) {
                    value = value + rates.delta;
                    count = count + rates.other;
                }
                {{Increments(additions)}}
                return if (n == 2) { value } else { value + count };
            }
            """, "Readings.gv");
        var model = new GivePackage([file], entries: [Root]).Model;
        var loop = model.Definitions.Single(d => d.Plan.Steps.Any(s => Iteration.IsRange(s.Activity.Name)));
        const string continuation = Root + ".Continuation.";
        Require(loop.Name.StartsWith(continuation, StringComparison.Ordinal), "Expected a cut before the range.");
        bool callsSuffix = loop.Plan.Steps.Any(s =>
            s.Activity.Name.StartsWith("call." + continuation, StringComparison.Ordinal));
        Require(callsSuffix == splitAfter, "Unexpected cut after the range.");

        // Both inputs make the divisor zero. Only 3 demands the second field.
        var runner = Reopen(model, Root);
        Reject<DivideByZeroException>(() => runner.RunChecked([3]));
        Reject<DivideByZeroException>(() => runner.Run([3]));
        Execute(runner, n =>
        {
            int value = prefix + additions + 2 * n;
            return n == 2 ? value : value + 1 + n * (12 / ((n - 2) * (n - 3)));
        });
    }

    private static void Controls(Action<string, Action> test)
    {
        foreach (int count in new[] { 0, 123, 124, 127, 250, 253, 384 })
            test($"loop followed by {count} additions", () => CheckSource(count));
        test("255 activities before splitting", () => CheckSource(123, addInput: true));
        test("range fits in the last continuation", () => CheckRange(15, splitAfter: false));
        foreach (int count in new[] { 122, 125 })
            test($"record with {count} additions and a library caller", () => CheckRecord(count));

        test("invalid return retains its source span", () =>
        {
            var file = Readings(125, "unknown");
            var tree = SyntaxTree.ParseGiveText(file);
            Require(tree.Diagnostics.IsEmpty, "The error must come from binding.");
            var result = new GiveCompilation([tree], entries: [Root]);
            var issue = result.Diagnostics.Single();
            Require(result.Model == null && ReferenceEquals(issue.Document, file) && issue.Diagnostic.Code == "MS5105" &&
                issue.Diagnostic.Span == new TextSpan(file.Text.IndexOf("unknown", StringComparison.Ordinal), 7),
                "Partitioning hid the source error.");
        });
    }

    private static void Regressions(Action<string, Action> test)
    {
        test("257 activities before splitting", () => CheckSource(124, addInput: true));
        foreach (int count in new[] { 120, 122 })
            test($"range between continuations with {count} trailing additions", () => CheckRange(count, splitAfter: true));
        foreach (int count in new[] { 125, 126, 251, 252 })
            test($"package with {count} additions", () => CheckSource(count));
        foreach (int count in new[] { 123, 124 })
            test($"record with {count} additions and a library caller", () => CheckRecord(count));
        foreach (int count in new[] { 125, 126 })
            test($"typed component with {count} additions", () =>
            {
                var component = GivePackage.BindComponent<int, int>(Root, [Readings(count)]);
                foreach (int n in new[] { 0, 1, 4 })
                    Require(component.RunChecked(n) == Total(n, count) && component.RunPrepared(n) == Total(n, count),
                        $"Wrong typed result at {n}.");
            });
    }
}
