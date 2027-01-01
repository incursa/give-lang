// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// The first failed field ends a private whole-record observation. A later
// pure field must not open a cursor, even if the caller observes only a tag.
internal static class RecordDemandChecks
{
    private const string Root = "Client.main";
    private const string Other = "Client.Other";

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Record demand failed for " + detail);
    }

    internal static void Run()
    {
        Compare("return Attempt(Pair(1/0, Walk(n))).error;", 2, false);
        Compare("return Recover(Pair(1/0, Walk(n)), Pair(9, 0)).x;", 9, false);
        Compare("return Recover(Pair(1/0, 1), Pair(1/0, Walk(n))).x;", typeof(DivideByZeroException), false);
        Compare("return Recover(Pair(7, 2), Pair(8, Walk(n))).x;", 7, false);
        Compare("return Attempt(Pair(Walk(n), 1/0)).error;", 2, true);
        Compare("return Recover(Pair(7, 1/0), Pair(8, Walk(n))).x;", 8, true);
        Compare("return Attempt(Box(1/0, Pair(Walk(n), 2), 3)).error;", 2, false);
        Compare("return Attempt(Box(1, Pair(2, 1/0), Walk(n))).error;", 2, false);
        Compare("return Recover(Box(1, Pair(2, 1/0), 3), Box(4, Pair(1/0, Walk(n)), 5)).tag;",
            typeof(DivideByZeroException), false);
        Compare("var k=Walk(n); return Attempt(Pair(k,k)).value.x;", 3, true);
        Wide(128);
        Wide(240);
        SerialProjections();
        Console.WriteLine("PASS record recovery demand, exact visits, limits and observers");
    }

    // A serial caller waits for the result of the call it actually made.
    // Moving a projection behind an ordinary helper can change that result
    // from an entire Estimate to a single int. Specialization must preserve it.
    private static void SerialProjections()
    {
        var client = new SourceText("""
            namespace Ticket;
            import Studio.Sheets;
            private int CountFor(int n) { return Quote(n).sheets; }
            private int CountOf(Estimate job) { return job.sheets; }
            public int DemandCount(int n) { return Quote(n).sheets; }
            public serial int DemandQuote(int n) { return Quote(n).sheets; }
            public serial int LabelArgument(int n) { return CountFor(n); }
            public serial int RecordArgument(int n) { return CountOf(Quote(n)); }
            public serial int RecoverCount(int n) { return Recover(Quote(n).sheets, -7); }
            public serial int RecoverQuote(int n) { return Recover(Quote(n), Estimate(-8, -8)).sheets; }
            public serial int RecoverAfter(int n) { var job = Quote(n); return Recover(job.sheets, -9); }
            public serial int Guarded(int n) { if (n > 322122540) { return -10; } return Quote(n).sheets; }
            """, "Ticket.gv");
        var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LabelStudio", "Sheets.gv"));
        // Moving the precondition onto the count expression makes the
        // count-only export eligible for field pruning.
        var guarded = original.Replace(" requires (labels >= 0)", "")
            .Replace("int sheets = SheetsFor(labels);", "int sheets = Require(labels >= 0, SheetsFor(labels));");
        Check(guarded.Contains("Require(labels >= 0,"), "missing field-level check");
        ImmutableArray<string> all = ["Ticket.DemandCount", "Ticket.DemandQuote", "Ticket.LabelArgument", "Ticket.RecordArgument",
            "Ticket.RecoverCount", "Ticket.RecoverQuote", "Ticket.RecoverAfter", "Ticket.Guarded"];
        // A single serial export can force the optimizer to keep a field
        // that every ordinary projection could otherwise discard. Test each
        // entry alone as well as callers sharing the same producer.
        ImmutableArray<string>[] selections =
        [
            .. all.Select(name => ImmutableArray.Create(name)),
            ["Ticket.DemandCount", "Ticket.DemandQuote"],
            ["Ticket.RecordArgument", "Ticket.LabelArgument"],
            all
        ];
        foreach (var text in new[] { original, guarded })
        {
            var library = new SourceText(text, "Sheets.gv");
            var bytes = GiveModule.Create("Studio.Sheets", [library]).Write();
            var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            foreach (var roots in selections)
            {
                var source = new GivePackage([client, library], entries: roots).Model.Write();
                var pinned = new GivePackage([client], modules: [module], entries: roots).Model.Write();
                Check(source.SequenceEqual(pinned), "label source and pin disagree");
                var optimized = GiveSpecialization.Apply(EntryPackage.Read(pinned)).Write();
                if (text == guarded && roots is ["Ticket.DemandCount"])
                {
                    CheckPrice(source, needed: true);
                    CheckPrice(optimized, needed: false);
                }
                if (text == guarded && roots.Contains("Ticket.DemandQuote"))
                    CheckPrice(optimized, needed: true);
                Verify(source, roots, "original");
                Verify(optimized, roots, "specialized");
            }
        }

        static void CheckPrice(byte[] wire, bool needed)
        {
            var package = EntryPackage.Read(wire);
            var quote = package.Definitions.Single(d => d.Name == "Studio.Sheets.Quote").Plan;
            var ops = quote.Steps.Select(s => s.Activity).ToArray();
            string type = needed ? "record.Estimate.sheets.int.cents.int@unit.Studio.Sheets"
                                 : "record.Estimate.sheets.int@unit.Studio.Sheets";
            Check(ops.Any(a => a.Name == "Require"), "dropped the nonnegative count check");
            Check(ops.Any(a => a.Name == "Mul") == needed, "price multiplication demand");
            Check(package.Definitions.Any(d => d.Name == "Studio.Sheets.SheetCents") == needed,
                "price constant demand");
            Check(ops.Single(a => a.Name == "Record").Type == type, "producer record layout");
            var calls = package.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity)
                .Where(a => a.Name == "call.Studio.Sheets.Quote").ToArray();
            Check(calls.Length > 0 && calls.All(a => a.Type == type), "caller record layout");
        }

        static void Verify(byte[] wire, ImmutableArray<string> roots, string version)
        {
            var linked = EntryPackage.Read(wire).Link(roots, []);
            foreach (string root in roots)
            {
                var runner = new EntryRunner(linked[root], (_, _) => throw new Exception("Unexpected host"));
                foreach (int n in new[] { int.MinValue, -1, 0, 1, 11, 12, 13, 322122528, 322122539,
                             322122540, 322122541, 322122552, int.MaxValue, 13 })
                {
                    object expected = Expected(root, n);
                    foreach (bool full in new[] { true, false })
                    {
                        object actual;
                        try { actual = full ? runner.RunChecked([n]) : runner.Run([n]); }
                        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                        Check(actual.Equals(expected),
                            $"{version} {root}({n}) checked={full} expected {expected}, got {actual}");
                    }
                }
            }
        }

        static object Expected(string name, int n)
        {
            int sheets = (int)(((long)n + 11) / 12);
            bool overflow = 80L * sheets > int.MaxValue;
            object count = n < 0 ? ScalarFailure.Contract : sheets;
            return name switch
            {
                "Ticket.DemandCount" or "Ticket.LabelArgument" => count,
                "Ticket.DemandQuote" or "Ticket.RecordArgument" or "Ticket.RecoverAfter" =>
                    overflow ? ScalarFailure.Overflow : count,
                "Ticket.RecoverCount" => n < 0 ? -7 : sheets,
                "Ticket.RecoverQuote" => n < 0 || overflow ? -8 : sheets,
                "Ticket.Guarded" => overflow ? -10 : count,
                _ => throw new ArgumentException(name)
            };
        }
    }

    // The direct result needs one ordered walk of the row, even when the
    // first field is all the caller projects. Its last field may still fail.
    private static void Wide(int width)
    {
        var fields = string.Concat(Enumerable.Range(0, width).Select(i => $"int f{i};"));
        var values = string.Join(",", Enumerable.Repeat("n", width - 1).Append("8/n"));
        var file = new SourceText($$"""
            namespace Client;
            private record Row { {{fields}} }
            public int main(int n) {
                var r = Attempt(Row({{values}}));
                var p = Attempt(r.value.f0);
                return r.error * 100 + r.ok * 10 + p.error + p.value;
            }
            """, "Client.gv");
        var source = new GivePackage([file], entries: [Root]).Model;
        foreach (var app in new[] { source, GiveSpecialization.Apply(source) })
        {
            var restored = EntryPackage.Read(app.Write());
            var ops = restored.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity).ToArray();
            Check(ops.Any(a => a.Name == "Field." + (width - 1)) && !ops.Any(a => a.Name == "OptionalValue"),
                $"unexpected direct capture layout at width {width}");
            var runner = new EntryRunner(restored.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"));
            // Failure code 2 for the row, contract code 4 for its opaque payload.
            Check(runner.RunChecked([0]).Equals(204) && runner.Run([0]).Equals(204), "escaped prefix " + width);
            Check(runner.RunChecked([2]).Equals(12) && runner.Run([2]).Equals(12), "lost payload " + width);
        }
    }

    private static void Compare(string body, object answer, bool visits)
    {
        const string definitions = """
            private record Pair { int x; int y; }
            private record Box { int tag; Pair child; int last; }
            private int Walk(int n) {
                var t=0;
                for (var i=0; i<n; i++) { t=t+1; }
                return t;
            }
            """;
        SourceText Source(string ns, string name) =>
            new($"namespace {ns}; {definitions} public int {name}(int n){{{body}}}", ns + ".gv");
        var local = Source("Client", "main");
        var plan = DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)).Plan().Scalar
            ?? throw new Exception("Missing scalar control for " + body);
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        Verify((token, options) => ScalarRunner.RunChecked(scalar, 3, token, options), "scalar checked");
        Verify((token, options) => ScalarRunner.Run(scalar, 3, token, options), "scalar guided");

        // An independent root gives the optimizer work outside the protected
        // recovery code. Replay reloaded packages before and after specialization.
        var client = new SourceText("""
            namespace Client;
            import Lib;
            private record OtherRow { int n; int spare; }
            public int main(int n) { return Inspect(n); }
            public int Other(int n) { return OtherRow(n,1/0).n; }
            """, "Client.gv");
        var lib = Source("Lib", "Inspect");
        var bytes = GiveModule.Create("Lib", [lib]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var source = new GivePackage([client, lib], entries: [Root, Other]).Model.Write();
        var pinned = new GivePackage([client], modules: [pin], entries: [Root, Other]).Model.Write();
        Check(source.SequenceEqual(pinned), "pinned package differs for " + body);
        var optimized = GiveSpecialization.Apply(EntryPackage.Read(pinned)).Write();
        Check(!source.SequenceEqual(optimized), "unexercised specialization for " + body);
        RunPackage(source, "source");
        RunPackage(optimized, "specialized pin");

        void RunPackage(byte[] wire, string label)
        {
            var package = EntryPackage.Read(wire);
            var links = package.Link([Root, Other], []);
            EntryRunner Runner(string name) => new(links[name], (_, _) => throw new Exception("Unexpected host"));
            var other = Runner(Other);
            Check(other.RunChecked([3]).Equals(3) && other.Run([3]).Equals(3), "unrelated root");
            var runner = Runner(Root);
            Verify((token, options) => runner.RunChecked([3], token, options), label + " checked");
            Verify((token, options) => runner.Run([3], token, options), label + " prepared");

            // One call admits the dispatch into Lib. Walk needs a second.
            // Test iteration work independently of slot and data costs.
            var capped = new EntryRunner(links[Root], (_, _) => throw new Exception("Unexpected host"), null, 65536, 1);
            Limit(() => capped.RunChecked([3]), typeof(EntryCallLimitException));
            Limit(() => capped.Run([3]), typeof(EntryCallLimitException));
            var meter = new CheckedWorkMeter(new(10000, 0, 10000));
            Limit(() => runner.RunChecked([3], default, null, meter), typeof(CheckedWorkLimitException));

            void Limit(Func<object> run, Type limit)
            {
                object actual;
                try { actual = run(); }
                catch (Exception e) { actual = e; }
                object expected = visits ? limit : answer;
                Check(expected is Type failure ? actual.GetType() == failure : actual.Equals(expected),
                    $"{body} {label} {limit.Name} got {actual}");
            }
        }

        void Verify(Func<CancellationToken, IterationOptions, object> run, string label)
        {
            foreach (var (limit, mode) in new[] {
                (3, "normal"), (0, "empty"), (2, "short"), (3, "observer"), (3, "cancel") })
            {
                using var stop = new CancellationTokenSource();
                var refusal = new OverflowException("observer");
                var events = new List<IterationEvent>();
                var options = new IterationOptions(limit, e =>
                {
                    events.Add(e);
                    if (e.Phase != IterationPhase.Visit) return;
                    if (mode == "observer") throw refusal;
                    if (mode == "cancel") stop.Cancel();
                });
                string context = $"{body} {label} {mode}";
                object actual;
                try { actual = run(stop.Token, options); }
                catch (Exception e) { actual = e; }
                bool correct = (visits, mode) switch
                {
                    (true, "observer") => ReferenceEquals(actual, refusal),
                    (true, "cancel") => stop.IsCancellationRequested && actual is OperationCanceledException canceled &&
                        canceled.CancellationToken == stop.Token,
                    (true, "empty" or "short") => actual is IterationLimitException exhausted && exhausted.Limit == limit,
                    _ => answer is Type failure ? actual.GetType() == failure : actual.Equals(answer)
                };
                Check(correct, $"{context} got {actual.GetType().Name} after {events.Count} events");
                if (!visits)
                {
                    Check(events.Count == 0, "dormant cursor " + context);
                    continue;
                }
                int count = mode is "observer" or "cancel" ? 1 : limit;
                Check(events.Count == count + 2 && events[0] is { Phase: IterationPhase.Open, Visits: 0 } &&
                    events[^1].Phase == IterationPhase.Close && events[^1].Visits == count &&
                    events.All(e => e.Count == 3 && e.Step == events[0].Step), "cursor lifetime " + context);
                for (int i = 1; i <= count; i++)
                    Check(events[i].Phase == IterationPhase.Visit && events[i].Visits == i, "visit " + context);
            }
        }
    }
}
