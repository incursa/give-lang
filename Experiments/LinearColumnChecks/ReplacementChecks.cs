// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ReplacementChecks
{
    private const string Source = """
        namespace Prices;

        private const int[] Saved = Append(Append(Append(int[](), 7), 8), 9);
        private int[] Fill(int n) {
            var xs = Saved;
            for (var i = 0; i < n; i++) { xs = ReplaceAt(xs, i, Saved[i] + 10); }
            return xs;
        }
        private const int[] Revised = Fill(3);
        public int Previous(int i) { return Saved[i]; }
        public int Built(int i) { return Revised[i]; }
        public int Now(int n) {
            var xs = Fill(n);
            return xs[2] - Saved[2];
        }
        public int Closed() { return Now(3); }
        public int Nested(int n) {
            var xs = Saved;
            for (var i = 0; i < n; i++) {
                for (var j = 0; j < 3; j++) { xs = ReplaceAt(xs, j, i + j); }
            }
            return xs[2] - Saved[2];
        }
        public int Shared(int n) {
            var xs = Saved;
            for (var i = 0; i < n; i++) { xs = ReplaceAt(xs, 0, xs[0] + 1); }
            return xs[0] - Saved[0];
        }
        private record Rate { int cents; int code; }
        public int Rows(int n) {
            var rows = Rate[]();
            for (var i = 0; i < n; i++) { rows = Append(rows, Rate(1 / i, i)); }
            var revised = ReplaceAt(rows, 0, Rate(1 / (n - 5), 7));
            return Count(revised);
        }
        """;
    private static int checks;
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
        checks++;
    }

    private static IDictionary? Matches(EntryRunner runner) =>
        (IDictionary?)typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner);

    private static EntryRunner Runner(EntryPackage model, string name) =>
        new(model.Link([name], [])[name], (_, _) => throw new Exception("No host expected"));

    private static CheckedWorkMeter Budget() => new(new(100000, 4096, 1 << 20));

    public static int Run()
    {
        SourceText input = new(Source, "Prices.gv");
        var build = new GivePackage([input]);
        var model = EntryPackage.Read(build.Model.Write());
        var now = Runner(model, "Prices.Now");
        var previous = Runner(model, "Prices.Previous");
        var built = Runner(model, "Prices.Built");
        var nested = Runner(model, "Prices.Nested");
        var shared = Runner(model, "Prices.Shared");
        Check(Matches(now)?.Count == 1 && Matches(nested)?.Count == 1 && Matches(shared) == null, "State transfer");
        for (int i = 0; i < 3; i++)
        {
            Check((int)now.Run([3]) == 10 && (int)now.RunChecked([i]) == 0, "Seed reuse");
            Check((int)previous.Run([i]) == 7 + i && (int)built.RunChecked([i], default, new(0)) == 17 + i,
                "Old or new constant changed");
        }
        Check((int)nested.RunChecked([5]) == -3 && (int)nested.Run([5]) == -3 &&
            (int)shared.RunChecked([9]) == 9 && (int)shared.Run([9]) == 9, "Nested capture or shared read");

        var closed = Runner(model, "Prices.Closed");
        var recorded = Budget();
        var direct = Budget();
        var trace = new CheckedEntryTrace(512);
        Check((int)closed.RunRecorded(default, recorded, trace) == 10 &&
            (int)closed.RunChecked([], default, null, direct) == 10 && recorded.Used == direct.Used &&
            trace.Events.Count(e => e.Operation == "ColumnSet.int" && e.Value == "56 bytes") == 3,
            "Trace or cost changed");
        var rows = Runner(model, "Prices.Rows");
        var log = new ApplicationLog();
        var length = Budget();
        Check(Matches(rows) == null && (int)rows.RunObserved([5], log) == 5 &&
            (int)rows.RunChecked([5], default, null, length) == 5 && length.Used.DataBytes == 0 &&
            log.Events.All(e => e.Operation is not ("ColumnAppend.int" or "ColumnSet.int" or "Div")),
            "Record length forced a dormant column");

        var tight = new GiveBuildBudget { Constants = new(Iterations: 2) };
        foreach (var prior in new GivePackage?[] { null, build })
        {
            try { _ = new GivePackage([input], previous: prior, budget: tight); }
            catch (InvalidDataException e) when (e.Message.Contains("GV2080") && e.Message.Contains("--const-iterations"))
            {
                checks++;
                continue;
            }
            throw new Exception("Build budget bypassed");
        }
        var exact = new GiveBuildBudget { Constants = new(Iterations: 3) };
        Check(new GivePackage([input], previous: build, budget: exact).Model.Write().SequenceEqual(model.Write()),
            "Reused constant changed");
        Dictionary();
        return checks;
    }

    private static void Dictionary()
    {
        const string client = """
            namespace Client;
            import FrozenCollections;
            public int Look(int spacing, int key) {
                var d = StartFrozen<int,int>();
                for (var i = 0; i < 8; i++) { d = AddFrozen<int,int>(d, i * spacing, i + 11); }
                var frozen = Freeze<int,int>(d);
                return FrozenGetOr<int,int>(frozen, key, -1);
            }
            """;
        var path = Path.Combine(AppContext.BaseDirectory, "FrozenDictionary.gv");
        var model = new GivePackage([new(File.ReadAllText(path), path), new(client, "Client.gv")],
            entries: ["Client.Look"]).Model;
        var runner = Runner(model, "Client.Look");
        var methods = model.Analyze("Client.Look").Dependencies.ToDictionary(d => d.Name);
        foreach (int spacing in new[] { 1, 1700 })
        {
            object[] args = [spacing, spacing * 7];
            var log = new ApplicationLog();
            var direct = Budget();
            var baseline = Budget();
            Check((int)runner.RunObserved(args, log) == 18 && !log.Truncated &&
                (int)runner.Run(args) == 18 && (int)runner.Run([spacing, -1]) == -1 &&
                (int)runner.RunChecked(args, default, null, direct) == 18 &&
                (int)runner.RunChecked(args, default, new(observe: _ => { }), baseline) == 18 &&
                direct.Used == baseline.Used && direct.DataPeak == baseline.DataPeak, "Dense or sparse lookup");
            var sets = log.Events.Where(e => e.Operation == "ColumnSet.int" && e.Phase == "settled").ToArray();
            Check(sets.Length == 8 && sets.All(e => Matches(runner)!.Contains(methods[e.Method].Plan) == (spacing == 1)),
                "Only the dense offset loop owns its input");
        }
    }
}
