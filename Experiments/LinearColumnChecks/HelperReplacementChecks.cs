// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class HelperReplacementChecks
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
        throw new Exception($"Expected {typeof(T).Name} at helper replacement check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) is IDictionary { Count: 1 };

    private static EntryRunner Bind(EntryPackage model, string entry = "Test.Replace") =>
        new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));

    private static CheckedWorkMeter Meter(long limit = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, limit), output);

    public static int Run()
    {
        checks = 0;
        Series();
        Relink();
        Boundaries();
        Cancellation();
        return checks;
    }

    private static void Series()
    {
        const string source = """
            namespace Stores;
            import Collections;
            private const Series<int> Saved = Push<int>(Push<int>(Push<int>(Start<int>(), 7), 8), 9);
            private Series<int> Fill(int n) {
                var xs = Saved;
                for (var i = 0; i < n; i++) { xs = Change<int>(xs, i, Saved.values[i] + 10); }
                return xs;
            }
            private const Series<int> Prices = Fill(3);
            public int Stored(int i) { return Prices.values[i] - Saved.values[i]; }
            public int Revise(int n) { return Fill(n).values[2] - Saved.values[2]; }
            public int Closed() { return Revise(3); }
            public int Reuse(int n) {
                var before = Change<int>(Saved, 1, 13);
                var xs = before;
                for (var i = 0; i < n; i++) { xs = Change<int>(xs, 1, i); }
                return xs.values[1] - before.values[1];
            }
            public int SharedIndex(int n) {
                var xs = Saved;
                for (var i = 0; i < n; i++) { xs = Change<int>(xs, xs.values[0] - 7, i + 8); }
                return xs.values[1];
            }
            public int Shared(int n) {
                var xs = Saved;
                for (var i = 0; i < n; i++) { xs = Change<int>(xs, 1, xs.values[1] + 1); }
                return xs.values[1] - Saved.values[1];
            }
            """;
        string path = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        var built = new GivePackage([new(File.ReadAllText(path), path), new(source, "Stores.gv")],
            budget: new() { Constants = new(Iterations: 3) });
        var model = EntryPackage.Read(built.Model.Write());
        var runner = Bind(model, "Stores.Revise");
        var direct = Meter();
        var observed = Meter();
        Check(Eligible(runner) && (int)runner.RunChecked([3], default, null, direct) == 10 &&
            (int)runner.RunChecked([3], default, new(observe: _ => { }), observed) == 10 &&
            direct.Used == new CheckedWork(106, 3, 672) && direct.Used == observed.Used &&
            direct.DataPeak == observed.DataPeak, "Series replacement or work changed");
        var saved = Bind(model, "Stores.Stored");
        for (int i = 0; i < 3; i++)
            Check((int)saved.RunChecked([i], default, new(0)) == 10 && (int)runner.Run([i]) == 0,
                "Folded prices or old snapshot changed");
        var shared = Bind(model, "Stores.Shared");
        var reuse = Bind(model, "Stores.Reuse");
        var index = Bind(model, "Stores.SharedIndex");
        Check(!Eligible(shared) && (int)shared.Run([9]) == 9, "Live value reader admitted");
        Check(!Eligible(index) && (int)index.RunChecked([3]) == 10, "Live index reader admitted");
        var repeated = Meter();
        var baseline = Meter();
        Check(Eligible(reuse) && (int)reuse.Run([1024]) == 1010 &&
            (int)reuse.RunChecked([1024], default, null, repeated) == 1010 && (int)reuse.Run([0]) == 0 &&
            (int)reuse.RunChecked([1024], default, new(observe: _ => { }), baseline) == 1010 &&
            repeated.Used == baseline.Used && repeated.DataPeak == baseline.DataPeak, "Aliased snapshot or cost changed");

        var closed = Bind(model, "Stores.Closed");
        var trace = new CheckedEntryTrace(512);
        var recorded = Meter();
        var plain = Meter();
        Check((int)closed.RunRecorded(default, recorded, trace) == 10 &&
            (int)closed.RunChecked([], default, null, plain) == 10 && recorded.Used == plain.Used &&
            trace.Events.Count(e => e.Operation == "ColumnSet.int" && e.Value == "56 bytes") == 3,
            "Private storage entered a checked trace");
        var shortTrace = new CheckedEntryTrace(1);
        Check((int)closed.RunRecorded(default, Meter(), shortTrace) == 10 && shortTrace.Truncated,
            "Truncated recording changed the result");
    }

    private enum Edit { None, Swap, Repeat, Order, Alias, Capture }
    private static EntryPackage Model(Edit edit = Edit.None, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Test";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        static Activity Number(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);

        var set = Op(5, "ColumnSet.int", "bytes", 4, 2, 3);
        set = edit switch
        {
            Edit.Swap => set with { Inputs = [4, 3, 2] },
            Edit.Repeat => set with { Inputs = [4, 2, 2] },
            Edit.Order => set with { After = [1] },
            _ => set
        };
        var helper = Plan.Create([Arg(1, box), Arg(2, "int"), Arg(3, "int"),
            Op(4, "Field.0", "bytes", 1), set, Op(6, "Record", box, 5)], 6);
        var step = Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, "bytes"), Number(4, 0),
            Op(5, "Truth", "bool", 4), Op(6, "Record", box, 1),
            edit == Edit.Capture ? Op(7, "host.Test.Price", "int", 2, 3) : Number(7, 1),
            Op(8, "call.Test.Change", box, 6, 2, 7), Op(9, "Field.0", "bytes", 8),
            edit == Edit.Alias ? Op(10, "ColumnCount.int", "int", 1) : Number(10, 0),
            Op(11, "IterationResult", "iteration.bytes", 5, 9)], 11);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"),
            Op(3, "Iterate.Test.Visit", "bytes", 1, 2, 2)], 3);
        return new([new("Test.Replace", root), new("Test.Visit", step), new("Test.Change", helper)],
            ["Test.Replace"], previous);
    }

    private static byte[] Seed() => Append("int", Append("int", Append("int", Empty("int"), 7), 8), 9);

    private static void Relink()
    {
        var old = EntryPackage.Read(Model().Write());
        var runner = Bind(old);
        var seed = Seed();
        var expected = Set("int", Set("int", seed, 0, 1), 1, 1);
        Check(Eligible(runner), "Private checked replacement missed");
        foreach (var edit in new[] { Edit.Swap, Edit.Repeat, Edit.Order, Edit.Alias })
        {
            var newer = Model(edit, old);
            var changed = Bind(newer);
            var answer = edit switch
            {
                Edit.Swap => Set("int", seed, 1, 1),
                Edit.Repeat => Set("int", expected, 0, 0),
                _ => expected
            };
            Check(!Eligible(changed) && answer.SequenceEqual((byte[])changed.Run([2, seed])) &&
                answer.SequenceEqual((byte[])changed.RunChecked([2, seed])) &&
                Eligible(Bind(Model(previous: newer))) && expected.SequenceEqual((byte[])runner.Run([2, seed])),
                $"Stale helper proof after {edit}");
        }
    }

    private static void Boundaries()
    {
        var runner = Bind(Model());
        var seed = Seed();
        var malformed = Empty("uint");
        var invalid = Meter();
        Check(malformed.SequenceEqual((byte[])runner.Run([0, malformed])), "Undemanded seed validated");
        Reject<InvalidDataException>(() => runner.RunChecked([1, malformed], default, null, invalid));
        Check(invalid.Used.DataBytes == 44 && invalid.OutputUsed == 0, "Invalid schema lost precedence");
        Reject<ArgumentOutOfRangeException>(() => runner.Run([1, Empty("int")]));
        var late = Meter();
        Reject<ArgumentOutOfRangeException>(() => runner.RunChecked([4, seed], default, null, late));
        Check(late.Used.DataBytes == 392 && late.OutputUsed == 0 && seed.SequenceEqual(Seed()),
            "Failed index charged write or leaked state");
        Reject<IterationLimitException>(() => runner.Run([3, seed], default, new(2)));
        foreach (long limit in new long[] { 55, 111, 167, 223, 279, 335 })
        {
            var a = Meter(limit);
            var b = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked([3, seed], default, null, a));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked([3, seed], default, new(observe: _ => { }), b));
            Check(a.Used == b.Used && a.DataPeak == b.DataPeak && a.OutputUsed == 0, "Refusal moved");
        }
        Reject<CheckedWorkLimitException>(() => runner.RunChecked([3, seed], default, null, Meter(336, 55)));
        var exact = Meter(336, 56);
        var output = (byte[])runner.RunChecked([3, seed], default, null, exact);
        Check(exact.Used.DataBytes == 336 && exact.OutputUsed == 56 && (int)Get("int", output, 2) == 1,
            "Exact publication refused");
        Array.Clear(output);
        Check(seed.SequenceEqual(Seed()) && seed.SequenceEqual((byte[])runner.Run([0, seed])), "Output aliased seed");
    }

    private static void Cancellation()
    {
        var linked = Model(Edit.Capture).Link(["Test.Replace"],
            [new(new("host.Test.Price", ["int", "bytes"], "int", Effect.Pure))])["Test.Replace"];
        using var stop = new CancellationTokenSource();
        var seed = Seed();
        var seen = new List<int>();
        var runner = new EntryRunner(linked, (_, args) =>
        {
            seen.Add((int)args[0]);
            Check(((byte[])args[1]).SequenceEqual(Seed()), "Capture saw replacement");
            Array.Clear((byte[])args[1]);
            if ((int)args[0] == 1) stop.Cancel();
            return args[0];
        });
        Reject<OperationCanceledException>(() => runner.RunChecked([3, seed], stop.Token));
        Check(Eligible(runner) && seen.SequenceEqual([0, 1]) && seed.SequenceEqual(Seed()), "Cancellation moved");
        var expected = Set("int", Set("int", seed, 0, 0), 1, 1);
        var log = new ApplicationLog();
        Check(expected.SequenceEqual((byte[])runner.Run([2, seed])) &&
            expected.SequenceEqual((byte[])runner.RunObserved([2, seed], log)) &&
            log.Events.Count(e => e.Operation == "ColumnSet.int" && e.Phase == "settled") == 2 &&
            seed.SequenceEqual(Seed()), "Retry or application recording changed");
    }
}
