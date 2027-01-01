// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class ApplicationChecks
{
    private static int checks;
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
        checks++;
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new Exception($"Expected {typeof(T).Name} at application check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(runner) != null;

    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Zero(int id) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: 0);
    private static Activity Op(int id, string name, string type, params int[] args) =>
        new(id, Form.Apply, name, type, [.. args], [], []);
    private static Activity Ordered(int id, int value) =>
        Op(id, "host.Book.Store", "int", value) with { Effect = Effect.Ordered, Resource = "book" };

    public static int Run()
    {
        RecordedGive();
        Reentry(replace: false);
        Reentry(replace: true);
        SharedState();
        return checks;
    }

    private static void RecordedGive()
    {
        const string source = """
            namespace Ledger;
            public int Build(int n) {
                var seed = Append(int[](), 17);
                var xs = seed;
                for (var i = 0; i < n; i++) { xs = Append(xs, i + 23); }
                return xs[Count(xs) - 1] + seed[0] + Count(seed);
            }
            """;
        // Keep the source loop intact. Supply a checked caller for the ordered
        // ports, which are unavailable inside an array source unit.
        var compiled = new GivePackage([new(source, "Ledger.gv")], entries: ["Ledger.Build"]).Model;
        var logCaller = Plan.Create([Arg(1, "int"), Ordered(2, 1), Op(3, "call.Ledger.Build", "int", 2),
            Ordered(4, 3)], 4);
        var visit = Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Zero(3), Op(4, "Truth", "bool", 3),
            Ordered(5, 2), Op(6, "ColumnAppend.int", "bytes", 1, 2),
            Op(7, "IterationResult", "iteration.bytes", 4, 6)], 7);
        var walk = Plan.Create([Arg(1, "int"),
            new Activity(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(Empty("int")) },
            Op(3, "Iterate.Ledger.Visit", "bytes", 1, 2) with { Effect = Effect.Ordered, Resource = "book" },
            Op(4, "ColumnCount.int", "int", 3)], 4);
        var package = EntryPackage.Read(new EntryPackage([.. compiled.Definitions, new("Ledger.Log", logCaller),
            new("Ledger.Each", walk), new("Ledger.Visit", visit)], ["Ledger.Log", "Ledger.Each"]).Write());
        var linked = package.Link(package.Exports,
            [new(new("host.Book.Store", ["int"], "int", Effect.Ordered, "book"), "ledger")]);
        List<int> writes = [];
        object Mark(HostBinding binding, object[] values)
        {
            writes.Add((int)values[0]);
            return values[0];
        }
        var build = new EntryRunner(linked["Ledger.Log"], Mark);
        var each = new EntryRunner(linked["Ledger.Each"], Mark);
        Check(Eligible(build) && !Eligible(each), "Ordered roots must not be elided");
        string step = compiled.Analyze("Ledger.Build").Dependencies.Single().Name;
        foreach (int n in new[] { 0, 7, 700 })
        {
            var log = new ApplicationLog();
            int answer = (n == 0 ? 17 : n + 22) + 18;
            writes.Clear();
            Check((int)build.RunObserved([n], log) == answer && writes.SequenceEqual([n, answer]),
                "Recorded loop changed its result, old seed or required writes");
            if (n == 700)
                Check(log.Truncated && log.Events.Count == 4096 &&
                    log.Events.Count(e => e.Operation == "host.Book.Store") == 1, "Expected truncation before final effect");
            else
                Check(!log.Truncated && log.Events.Count(e => e.Method == step &&
                    e.Operation == "ColumnAppend.int" && e.Phase == "settled") == n &&
                    log.Events.Count(e => e.Operation == "host.Book.Store" && e.Phase == "settled") == 2,
                    "Expected one settled append per visit and both ledger writes");
            Reject<InvalidOperationException>(() => build.RunObserved([n], log));
            Check(writes.Count == 2, "Rejected replay repeated an effect");
            writes.Clear();
            Check((int)build.RunChecked([n]) == answer && (int)build.Run([n]) == answer &&
                writes.SequenceEqual([n, answer, n, answer]), "Checked/guided disagreement");
        }
        writes.Clear();
        var observed = new ApplicationLog();
        Check((int)each.RunObserved([9], observed) == 9 && writes.SequenceEqual(Enumerable.Range(0, 9)) &&
            observed.Events.Count(e => e.Operation == "host.Book.Store") == 9, "Skipped ordered loop effect");
    }

    private static void Reentry(bool replace)
    {
        // Pass one actual twice, as both owned seed and captured old value.
        // The callback receives only the latter. Re-enter the same linked
        // runner during its second visit, after the first update has settled.
        var visit = Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, "bytes"),
            Zero(4), Op(5, "Truth", "bool", 4), Op(6, "host.Keys.Number", "int", 2, 3),
            replace ? Op(7, "ColumnSet.int", "bytes", 1, 2, 6) : Op(7, "ColumnAppend.int", "bytes", 1, 6),
            Op(8, "IterationResult", "iteration.bytes", 5, 7)], 8);
        var walk = Plan.Create([Arg(1, "int"), Arg(2, "bytes"),
            Op(3, "Iterate.Keys.Step", "bytes", 1, 2, 2)], 3);
        var package = EntryPackage.Read(new EntryPackage([new("Keys.Make", walk), new("Keys.Step", visit)],
            ["Keys.Make"]).Write());
        var link = package.Link(["Keys.Make"], [new(new("host.Keys.Number", ["int", "bytes"], "int", Effect.Pure))]);
        var seed = Append("int", Empty("int"), 17);
        var innerSeed = Append("int", Empty("int"), 31);
        var expected = Append("int", Append("int", Append("int", seed, 17), 18), 19);
        var innerExpected = Append("int", Append("int", innerSeed, 31), 32);
        if (replace)
        {
            seed = Append("int", Append("int", seed, 0), 0);
            innerSeed = Append("int", innerSeed, 0);
            expected = Set("int", Set("int", Set("int", seed, 0, 27), 1, 28), 2, 29);
            innerExpected = Set("int", Set("int", innerSeed, 0, 41), 1, 42);
        }
        var old = seed.ToArray();
        var innerOld = innerSeed.ToArray();
        string operation = replace ? "ColumnSet.int" : "ColumnAppend.int";
        var events = new List<int>();
        bool nested = false;
        int mode = 0;
        CancellationTokenSource? cancel = null;
        var refusal = new InvalidDataException("Host refused.");
        EntryRunner? runner = null;
        object Provider(HostBinding binding, object[] args)
        {
            int index = (int)args[0];
            byte[] snapshot = (byte[])args[1];
            Check(snapshot.SequenceEqual(nested ? innerOld : old), "Host observed a partial or wrong prefix");
            int key = (int)Get("int", snapshot, 0) + index;
            events.Add(key);
            Array.Clear(snapshot);
            if (!nested && index == 1)
            {
                nested = true;
                try
                {
                    object[] call = [2, innerSeed];
                    var result = (byte[])(mode == 1 ? runner!.RunChecked(call) : runner!.Run(call));
                    Check(result.SequenceEqual(innerExpected), "Re-entry reused caller storage");
                    Array.Clear(result);
                }
                finally { nested = false; }
            }
            if (index == 2)
            {
                if (mode == 3) throw refusal;
                cancel?.Cancel();
            }
            return replace ? key + 10 : key;
        }

        runner = new EntryRunner(link["Keys.Make"], Provider);
        Check(Eligible(runner), "Independent alias should allow private state");
        object[] input = [3, seed];
        foreach (int execution in new[] { 0, 1, 2, 3, 4, 5, 0 })
        {
            mode = execution;
            events.Clear();
            var log = new ApplicationLog();
            if (mode == 3)
            {
                try { runner.RunObserved(input, log); throw new Exception("Lost provider fault"); }
                catch (InvalidDataException e) when (ReferenceEquals(e, refusal)) { checks++; }
                Check(log.Events.Any(e => e.Operation == "host.Keys.Number" && e.Phase == "fault") &&
                    log.Events.Any(e => e.Operation == operation && e.Phase == "propagated"),
                    "Wrong fault origin");
            }
            else if (mode >= 4)
            {
                using var stop = new CancellationTokenSource();
                cancel = stop;
                Reject<OperationCanceledException>(() => _ = mode == 4
                    ? runner.RunChecked(input, stop.Token) : runner.Run(input, stop.Token));
                cancel = null;
            }
            else
            {
                var output = (byte[])(mode == 0 ? runner.RunChecked(input) :
                    mode == 1 ? runner.Run(input) : runner.RunObserved(input, log));
                Check(output.SequenceEqual(expected), "Publication exposed stale header, spare capacity or wrong state");
                Array.Clear(output);
                if (mode == 2)
                    Check(log.Events.Count(e => e.Operation == operation) == 3, "Nested run leaked into log");
            }
            Check(events.SequenceEqual([17, 18, 31, 32, 19]) && seed.SequenceEqual(old) &&
                innerSeed.SequenceEqual(innerOld), "Alias, provider order or retry");
        }
    }

    private static void SharedState()
    {
        static EntryRunner Bind(Plan visit)
        {
            var walk = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"),
                Op(4, "Iterate.Join.Step", "bytes", 1, 2, 3)], 4);
            var model = EntryPackage.Read(new EntryPackage([new("Join.Make", walk), new("Join.Step", visit)],
                ["Join.Make"]).Write());
            return new(model.Link(["Join.Make"], [])["Join.Make"], (_, _) => throw new Exception());
        }
        static CheckedWorkMeter Meter() => new(new(1000, 100, 10000));

        // A join chooses between the old state and the guarded new state.
        // A bad column must not be decoded through the unselected arm.
        var branch = Bind(Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"),
            Op(4, "ColumnAppend.int", "bytes", 1, 2) with { Guards = [3] },
            new(5, Form.Select, "Select", "bytes", [3, 4, 1], [], []),
            Zero(6), Op(7, "Truth", "bool", 6), Op(8, "IterationResult", "iteration.bytes", 7, 5)], 8));
        Check(!Eligible(branch), "Branch admitted");
        var wrong = Empty("uint");
        var dormant = Meter();
        var log = new ApplicationLog();
        Check(wrong.SequenceEqual((byte[])branch.RunChecked([3, wrong, 0], default, null, dormant)) &&
            wrong.SequenceEqual((byte[])branch.RunObserved([3, wrong, 0], log)) &&
            log.Events.All(e => e.Operation != "ColumnAppend.int") &&
            dormant.Used == new CheckedWork(28, 3, 0) && dormant.OutputUsed == 44, "Dormant append forced");
        var failed = Meter();
        Reject<InvalidDataException>(() => branch.RunChecked([3, wrong, 1], default, null, failed));
        Check(failed.Used == new CheckedWork(12, 1, 44) && failed.OutputUsed == 0, "Wrong failed scan debit");
        Reject<InvalidDataException>(() => branch.Run([3, wrong, 1]));
        var good = Empty("int");
        var expected = Append("int", Append("int", Append("int", good, 0), 1), 2);
        Check(expected.SequenceEqual((byte[])branch.Run([3, good, 1])), "Selected update lost");

        // Demand the new count first, then read the old count. They must
        // differ by one so the stop bit is set on the very first visit.
        var shared = Bind(Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"),
            Op(4, "ColumnAppend.int", "bytes", 1, 3), Op(5, "ColumnCount.int", "int", 4),
            Op(6, "ColumnCount.int", "int", 1), Op(7, "Sub", "int", 5, 6), Op(8, "Truth", "bool", 7),
            Op(9, "IterationResult", "iteration.bytes", 8, 4)], 9));
        var work = Meter();
        var one = Append("int", good, 91);
        Check(!Eligible(shared) && one.SequenceEqual((byte[])shared.RunChecked([3, good, 91], default, new(1), work)) &&
            one.SequenceEqual((byte[])shared.Run([3, good, 91], default, new(1))) &&
            work.Used == new CheckedWork(13, 1, 184) && work.OutputUsed == 48 && Count("int", good) == 0,
            "Shared state demand, stop or debit changed");
    }
}
