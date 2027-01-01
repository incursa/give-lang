// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class ContinuationChecks
{
    private const string QuotePort = "record.Quote.price.(Price.amount.int.tax.int).fee.int@unit.Rates";

    private static SourceText GuardedQuotes(int count)
    {
        string updates = string.Concat(Enumerable.Range(0, count).Select(i => $$"""
            if (n > {{i}}) {
                quote = Quote(Price(quote.price.amount + 1, 120 / (n - 2)), quote.fee);
            }

            """));
        return new($$"""
            namespace Rates;
            public record Price { int amount; int tax; }
            public record Quote { Price price; int fee; }

            public Quote Pick(int n) {
                var quote = Quote(Price(0, 120 / n), 7);
                if (n >= 0) {
                    {{updates}}
                }
                return quote;
            }
            """, "Rates.gv");
    }

    private static EntryPackage QuotePackage(int count)
    {
        var library = GuardedQuotes(count);
        var caller = new SourceText("""
            namespace Desk;
            import Rates;
            public int Total(int n) { var q = Pick(n); return q.price.amount + q.fee; }
            public int Tax(int n) { return Pick(n).price.tax; }
            """, "Desk.gv");
        string[] roots = ["Desk.Total", "Desk.Tax"];
        var source = new GivePackage([caller, library], entries: [.. roots]).Model;
        var bytes = GiveModule.Create("Rates", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var pinned = new GivePackage([caller], modules: [pin], entries: [.. roots]).Model;
        Require(source.Write().SequenceEqual(pinned.Write()), "Pin changed the guarded record.");
        Require(source.Definitions.All(d => d.Plan.Steps.Length <= Plan.MaxActivities), "Oversized plan.");
        return source;
    }

    private static void CheckQuotes(int count)
    {
        var source = QuotePackage(count);
        Require(source.Definitions.Any(QuoteRegion), "Lost the nested result or its unit.");
        foreach (var package in new[] { source, GiveSpecialization.Apply(source) })
        {
            var total = Reopen(package, "Desk.Total");
            var tax = Reopen(package, "Desk.Tax");
            foreach (bool check in new[] { true, false })
            foreach (int n in new[] { -1, 0, 1, 2, 3, count, count + 1 })
            {
                object Run(EntryRunner runner) => check ? runner.RunChecked([n]) : runner.Run([n]);
                Require(Run(total).Equals(Math.Clamp(n, 0, count) + 7), $"Wrong total at {n}.");
                if (n is 0 or 2) Reject<DivideByZeroException>(() => Run(tax));
                else Require(Run(tax).Equals(120 / (n > 0 ? n - 2 : n)), $"Wrong tax at {n}.");
            }
        }
    }

    private static bool QuoteRegion(NamedPlan definition) =>
        definition.Name.StartsWith("Rates.Pick.Region.", StringComparison.Ordinal) &&
        definition.Plan.Steps[definition.Plan.Result - 1].Activity.Type == QuotePort;

    private static void RejectForeignProjection()
    {
        var package = QuotePackage(32);
        var region = package.Definitions.First(QuoteRegion);
        var inputs = region.Plan.Steps.Select(s => s.Activity).TakeWhile(a => a.Form == Form.Argument).ToArray();
        int call = inputs.Length + 1;
        var bad = Plan.Create([
            .. inputs,
            Apply(call, "call." + region.Name, QuotePort, [.. inputs.Select(a => a.Id)]),
            Apply(call + 1, "Field.0", "record.Price.amount.int.tax.int@unit.Desk", call)
        ], call + 1);
        var definitions = package.Definitions.Add(new("Desk.Forged", bad));
        var failure = Reject<InvalidDataException>(() => new EntryRegistry(definitions));
        Require(failure.Message.Contains("'Field.0' at Desk.Forged", StringComparison.Ordinal), failure.Message);
    }

    // Only the selected arm may read a row. Even the length-only caller
    // needs that read's bounds check, without demanding the tax field.
    private static SourceText Dispatch(int count)
    {
        var tags = Enumerable.Range(0, count);
        string cases = string.Join(" ", tags.Select(i => $"V{i}();"));
        string arms = string.Join(",\n", tags.Select(i => $"V{i}() => rows[n - {i}]"));
        string choose = string.Concat(tags.Skip(1).Select(i => $"if (n < {i}) {{ return Choice.V{i - 1}(); }}\n"));
        return new($$"""
            namespace Rates;
            record Price { int amount; int tax; }
            record Quote { Price a; Price b; Price c; Price d; Price e; Price f; Price g; Price h; int fee; }
            private union Choice { {{cases}} }

            private Choice Choose(int n) {
                {{choose}}
                return Choice.V{{count - 1}}();
            }
            private Quote Pick(Choice choice, Quote[] rows, int n) {
                return choice switch {
                    {{arms}}
                };
            }
            private Quote Read(int n) {
                var p = Append(Price[](), Price(30 + n, 120 / n))[0];
                var rows = Append(Quote[](), Quote(p, p, p, p, p, p, p, p, 7));
                return Pick(Choose(n), rows, n);
            }
            public int Total(int n) { var q = Read(n); return q.h.amount + q.fee; }
            public int LengthOnly(int n) { return Count(Append(Quote[](), Read(n))); }
            """, "Rates.gv");
    }

    private static void CheckDispatch(int count)
    {
        var model = new GivePackage([Dispatch(count)], entries: ["Rates.Total", "Rates.LengthOnly"]).Model;
        Require(model.Definitions.All(d => d.Plan.Steps.Length <= Plan.MaxActivities), "Oversized switch plan.");
        foreach (var package in new[] { model, GiveSpecialization.Apply(model) })
        {
            var total = Reopen(package, "Rates.Total");
            var length = Reopen(package, "Rates.LengthOnly");
            foreach (bool check in new[] { true, false })
            {
                object Run(EntryRunner runner, int n) => check ? runner.RunChecked([n]) : runner.Run([n]);
                foreach (var runner in new[] { total, length })
                {
                    Reject<ArgumentOutOfRangeException>(() => Run(runner, -1));
                    Reject<ArgumentOutOfRangeException>(() => Run(runner, count));
                }
                for (int n = 0; n < count; n++)
                {
                    Require(Run(total, n).Equals(n + 37), $"Wrong switch arm at {n}.");
                    Require(Run(length, n).Equals(1), $"Wrong array length at {n}.");
                }
            }
        }
    }

    private static void Regions(Action<string, Action> test)
    {
        foreach (int count in new[] { 32, 65 })
            test($"nested record with {count} guarded updates", () => CheckQuotes(count));
        test("refuse the caller's matching layout for a foreign child field", RejectForeignProjection);
        foreach (int count in new[] { 8, 12 })
            test($"bounds and nested constructors in {count} switch arms", () => CheckDispatch(count));
    }
}
