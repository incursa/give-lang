// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class GuardedArrayChecks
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
        throw new Exception($"Expected {typeof(T).Name} at guarded array check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) != null;

    private static CheckedWorkMeter Meter(long data = 1 << 20, long output = 1 << 20) =>
        new(new(100000, 4096, data), output);

    private static EntryRunner Bind(EntryPackage package, string name = "Rows.Run") =>
        new(package.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));

    public static int Run()
    {
        checks = 0;
        Source();
        Retained();
        return checks;
    }

    private static void Source()
    {
        const string source = """
            namespace Rows;
            public int Run(int n) {
                var xs = int[]();
                for (var i = 0; i < n; i++) {
                    if (i % 2 == 0) { xs = Append(xs, 100 / (i - 1)); }
                }
                return Count(xs);
            }
            public int Last(int n) {
                var xs = Append(int[](), 42);
                var old = xs;
                for (var i = 0; i < n; i++) {
                    if (i % 2 == 0) { continue; }
                    xs = Append(xs, 15 / (i - 5));
                }
                return xs[^1] - old[0];
            }
            public int Shared(int n) {
                var xs = int[]();
                for (var i = 0; i < n; i++) {
                    if (Count(xs) < 2) { xs = Append(xs, i); }
                }
                return Count(xs);
            }
            public int Closed() { return Run(10); }
            """;
        var model = EntryPackage.Read(new GivePackage([new(source, "Rows.gv")]).Model.Write());
        var runner = Bind(model);
        var direct = Meter();
        var observed = Meter();
        Check(Eligible(runner) && (int)runner.RunChecked([10], default, null, direct) == 5 &&
            (int)runner.RunChecked([10], default, new(observe: _ => { }), observed) == 5 &&
            direct.Used == new CheckedWork(208, 10, 648) && direct.Used == observed.Used &&
            (int)runner.Run([257]) == 129, "Direct append or skipped divisor");
        var trace = new CheckedEntryTrace(512);
        Check((int)Bind(model, "Rows.Closed").RunRecorded(default, Meter(), trace) == 5 &&
            trace.Events.Where(e => e.Operation == "ColumnAppend.int").Select(e => e.Value)
                .SequenceEqual(["48 bytes", "52 bytes", "56 bytes", "60 bytes", "64 bytes"]),
            "Recorder saw skipped updates or private storage");
        var last = Bind(model, "Rows.Last");
        Check(Eligible(last) && (int)last.Run([1]) == 0 && (int)last.RunChecked([5]) == -49,
            "Skip, old seed or negative guard");
        var failure = Meter();
        var reference = Meter();
        Reject<DivideByZeroException>(() => last.RunChecked([6], default, null, failure));
        Reject<DivideByZeroException>(() => last.RunChecked([6], default, new(observe: _ => { }), reference));
        Reject<DivideByZeroException>(() => last.Run([6]));
        Check(failure.Used == reference.Used && failure.Used.Iterations == 6 && failure.OutputUsed == 0,
            "Fault moved across a skip");
        var shared = Bind(model, "Rows.Shared");
        Check(!Eligible(shared) && (int)shared.Run([5]) == 2, "Predicate observed private state");
    }

    private enum Edit { None, UnguardedRead, OtherBox, Seed, Old, Field, Updated, New, Join, Order }

    private static EntryPackage Model(Edit edit = Edit.None, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Rows";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);
        var main = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"),
            Op(4, "Iterate.Rows.Step", "bytes", 1, 2, 3, 2)], 4);

        // Both boxes happen to hold the same initial bytes. Reusing a distinct
        // box as the other arm is nevertheless outside the ownership proof.
        List<Activity> steps = [Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"), Arg(4, "bytes"),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(6, "Truth", "bool", 5),
            Op(7, "Record", box, 1), Op(8, "Less", "int", 2, 3),
            Op(9, "Field.0", "bytes", 7) with { Guards = edit == Edit.UnguardedRead ? [] : [-8] },
            Op(10, "ColumnAppend.int", "bytes", 9, 2) with { Guards = [-8], After = edit == Edit.Order ? [7] : [] },
            Op(11, "Record", box, 10) with { Guards = [-8] }, Op(12, "Record", box, 4),
            new(13, Form.Select, "Select", box, [8, edit == Edit.OtherBox ? 12 : 7, 11], [], []),
            Op(14, "Field.0", "bytes", 13)];
        Activity? extra = edit switch
        {
            Edit.Seed => Op(15, "ColumnCount.int", "int", 1),
            Edit.Old => Op(15, "Field.0", "bytes", 7),
            Edit.Field => Op(15, "ColumnCount.int", "int", 9) with { Guards = [-8] },
            Edit.Updated => Op(15, "ColumnCount.int", "int", 10) with { Guards = [-8] },
            Edit.New => Op(15, "Field.0", "bytes", 11) with { Guards = [-8] },
            Edit.Join => Op(15, "Field.0", "bytes", 13),
            _ => null
        };
        if (extra != null) steps.Add(extra);
        steps.Add(Op(steps.Count + 1, "IterationResult", "iteration.bytes", 6, 14));
        return new([new("Rows.Run", main), new("Rows.Step", Plan.Create([.. steps], steps.Count))],
            ["Rows.Run"], previous);
    }

    private static void Retained()
    {
        var model = EntryPackage.Read(Model().Write());
        var runner = Bind(model);
        var bad = Empty("uint");
        foreach (int n in new[] { 0, 3 })
        {
            var none = Meter(0);
            Check(bad.SequenceEqual((byte[])runner.RunChecked([n, bad, 3], default, null, none)) &&
                none.Used.DataBytes == 0 && none.Used.Iterations == n && none.OutputUsed == 44,
                "Dormant malformed seed inspected");
        }
        var failed = Meter();
        Reject<IterationLimitException>(() => runner.Run([4, bad, 3], default, new(3)));
        Reject<InvalidDataException>(() => runner.RunChecked([4, bad, 3], default, null, failed));
        Check(failed.Used.DataBytes == 44 && failed.Used.Iterations == 4 && failed.OutputUsed == 0,
            "Malformed prefix failed before demand");
        var seed = Empty("int");
        var expected = Append("int", Append("int", seed, 3), 4);
        object[] args = [5, seed, 3];
        var exact = Meter(192, 52);
        var order = new List<int>();
        var watched = new IterationOptions(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit) order.Add(e.Visits);
        });
        Check(Eligible(runner) && expected.SequenceEqual((byte[])runner.RunChecked(args, default, null, exact)) &&
            expected.SequenceEqual((byte[])runner.Run(args, default, watched)) &&
            order.SequenceEqual([1, 2, 3, 4, 5]) && exact.Used.DataBytes == 192 && exact.OutputUsed == 52,
            "Selected cells, observer order or exact debit");
        var log = new ApplicationLog();
        Check(expected.SequenceEqual((byte[])runner.RunObserved(args, log)) &&
            log.Events.Count(e => e.Operation == "ColumnAppend.int" && e.Phase == "settled") == 2,
            "Skipped write in application log");
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, Meter(192, 51)));
        foreach (long limit in new long[] { 43, 91, 139, 191 })
        {
            var a = Meter(limit);
            var b = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, a));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, watched, b));
            Check(a.Used == b.Used && a.DataPeak == b.DataPeak && a.OutputUsed == 0, "Refusal moved");
        }
        foreach (var edit in Enum.GetValues<Edit>().Where(e => e != Edit.None))
        {
            var changed = Model(edit, model);
            var fallback = Bind(changed);
            Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.Run(args)) &&
                Eligible(Bind(Model(previous: changed))) && seed.SequenceEqual(Empty("int")), $"Reused after {edit}");
        }
    }
}
