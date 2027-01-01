// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class ConditionalTransferChecks
{
    private const string Source = """
        namespace Filter;
        import Collections;
        public int Run(int n) {
            var xs = Start<int>();
            for (var i = 0; i < n; i++) {
                if (i % 2 == 0) { xs = Push<int>(xs, 100 / (i - 1)); }
            }
            return Count(xs.values);
        }
        public int Closed() { return Run(10); }
        public int FromText(string keys) {
            var xs = Start<int>();
            foreach (var c in keys) {
                if (c != 'x') { xs = Push<int>(xs, (int)c); }
            }
            return Count(xs.values);
        }
        public int Late(int n) {
            var xs = Start<int>();
            for (var i = 0; i < n; i++) {
                if (i % 2 == 1) { continue; }
                xs = Push<int>(xs, 100 / (i - 4));
            }
            return Count(xs.values);
        }
        public int Shared(int n) {
            var xs = Start<int>();
            for (var i = 0; i < n; i++) {
                if (i % 2 == 0) { xs = Push<int>(xs, Count(xs.values)); }
            }
            return Read<int>(xs, 2, -1);
        }
        public int ChangeOne(int n) {
            var xs = Push<int>(Start<int>(), 42);
            for (var i = 0; i < n; i++) {
                if (i == 1) { xs = Change<int>(xs, 0, i); }
            }
            return xs.values[0];
        }
        """;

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
        throw new Exception($"Expected {typeof(T).Name} at conditional check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) != null;

    private static CheckedWorkMeter Meter(long data = 1 << 20, long output = 1 << 20) =>
        new(new(100000, 4096, data), output);

    private static EntryRunner Bind(EntryPackage package, string entry = "Guard.Run", int? calls = null) =>
        new(package.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"), null, 65536, calls);

    public static int Run()
    {
        checks = 0;
        Series();
        Raw();
        Observation();
        return checks;
    }

    private static void Series()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        var model = new GivePackage([new(File.ReadAllText(path), path), new(Source, "Filter.gv")]).Model;
        var package = EntryPackage.Read(model.Write());
        var runner = Bind(package, "Filter.Run");
        Check(Eligible(runner), "Single guarded Push missed");
        foreach (int n in new[] { 0, 1, 10, 257 })
        {
            int kept = (n + 1) / 2;
            var exact = Meter();
            var observed = Meter();
            Check((int)runner.RunChecked([n], default, null, exact) == kept && (int)runner.Run([n]) == kept &&
                (int)runner.RunChecked([n], default, new(observe: _ => { }), observed) == kept &&
                exact.Used == observed.Used && exact.DataPeak == observed.DataPeak && exact.Used.Iterations == n,
                "Skipped item, count or work changed");
            if (n == 10) Check(exact.Used == new CheckedWork(248, 10, 648), "Original debit changed");
        }
        var chars = Bind(package, "Filter.FromText");
        var text = Meter();
        Check(Eligible(chars) && (int)chars.RunChecked(["Ax🚆xxZ"], default, null, text) == 3 &&
            (int)chars.Run(["xxxx"]) == 0 && text.Used == new CheckedWork(124, 6, 400), "Guarded foreach");
        var late = Bind(package, "Filter.Late");
        Check(Eligible(late) && (int)late.Run([4]) == 2, "Negative guard missed");
        var failed = Meter();
        var prior = Meter();
        Reject<DivideByZeroException>(() => late.RunChecked([5], default, null, failed));
        Reject<DivideByZeroException>(() => late.RunChecked([5], default, new(observe: _ => { }), prior));
        Reject<DivideByZeroException>(() => late.Run([5]));
        Check(failed.Used == prior.Used && failed.Used.Iterations == 5 && failed.Used.DataBytes == 236 &&
            failed.OutputUsed == 0, "Skipped visits moved item fault");
        var shared = Bind(package, "Filter.Shared");
        var replace = Bind(package, "Filter.ChangeOne");
        Check(!Eligible(shared) && (int)shared.Run([6]) == 2 && Eligible(replace) &&
            (int)replace.Run([3]) == 1, "Shared item admitted or private replacement declined");

        var trace = new CheckedEntryTrace(1024);
        Check((int)Bind(package, "Filter.Closed").RunRecorded(default, Meter(), trace) == 5 &&
            trace.Events.Where(e => e.Operation == "ColumnAppend.int").Select(e => e.Value)
                .SequenceEqual(["48 bytes", "52 bytes", "56 bytes", "60 bytes", "64 bytes"]),
            "Unselected visit or private buffer in recording");
    }

    private enum Edge { None, ReadState, ReadCall, ReadJoin, DifferentBypass, Order, Host }

    // The step keeps the previous box for i < skip and appends a scalar otherwise.
    // Capture the original bytes independently, even for an unselected call.
    private static EntryPackage Model(Edge edge = Edge.None, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Guard";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"),
            Op(4, "Iterate.Guard.Step", "bytes", 1, 2, 3, 2)], 4);
        var push = Plan.Create([Arg(1, box), Arg(2, "char"), Op(3, "Field.0", "bytes", 1),
            Op(4, "ColumnAppend.char", "bytes", 3, 2), Op(5, "Record", box, 4)], 5);
        var value = edge == Edge.Host ? Op(9, "host.Guard.Item", "char", 2, 4) : Op(9, "CastChecked", "char", 2);
        List<Activity> step = [Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"), Arg(4, "bytes"),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(6, "Truth", "bool", 5),
            Op(7, "Record", box, 1), Op(8, "Less", "int", 2, 3), value with { Guards = [-8] },
            Op(10, "call.Guard.Push", box, 7, 9) with { Guards = [-8], After = edge == Edge.Order ? [7] : [] },
            Op(11, "Record", box, 4),
            new(12, Form.Select, "Select", box, [8, edge == Edge.DifferentBypass ? 11 : 7, 10], [], []),
            Op(13, "Field.0", "bytes", 12)];
        if (edge == Edge.ReadState) step.Add(Op(14, "Field.0", "bytes", 7));
        if (edge == Edge.ReadCall) step.Add(Op(14, "Field.0", "bytes", 10) with { Guards = [-8] });
        if (edge == Edge.ReadJoin) step.Add(Op(14, "Field.0", "bytes", 12));
        step.Add(Op(step.Count + 1, "IterationResult", "iteration.bytes", 6, 13));
        var visit = Plan.Create([.. step], step.Count);
        return new([new("Guard.Run", root), new("Guard.Step", visit), new("Guard.Push", push)], ["Guard.Run"], previous);
    }

    private static void Raw()
    {
        var model = EntryPackage.Read(Model().Write());
        var runner = Bind(model);
        var seed = Append("char", Empty("char"), new Rune(0x1f686));
        var bad = seed.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(44), 0xd800);
        var limited = Bind(model, calls: 0);
        Check(Eligible(runner), "Raw branch not recognized");
        foreach (int n in new[] { 0, 4 })
        {
            var meter = Meter(0);
            Check(bad.SequenceEqual((byte[])limited.RunChecked([n, bad, 4], default, null, meter)) &&
                bad.SequenceEqual((byte[])limited.Run([n, bad, 4])) && meter.Used.DataBytes == 0 &&
                meter.Used.Iterations == n && meter.OutputUsed == 48, "Unselected call validated a dormant prefix");
        }
        var failed = Meter();
        Reject<EntryCallLimitException>(() => limited.Run([5, bad, 4]));
        Reject<InvalidDataException>(() => runner.RunChecked([5, bad, 4], default, null, failed));
        Reject<InvalidDataException>(() => runner.Run([5, bad, 4]));
        Check(failed.Used.DataBytes == 48 && failed.Used.Iterations == 5 && failed.OutputUsed == 0,
            "Bad prefix rejection moved");
        Reject<IterationLimitException>(() => runner.Run([5, bad, 4], default, new(4)));

        var expected = seed;
        for (int i = 2; i < 5; i++) expected = Append("char", expected, new Rune(i));
        object[] input = [5, seed, 2];
        var exact = Meter(324, 60);
        var output = (byte[])runner.RunChecked(input, default, null, exact);
        Check(expected.SequenceEqual(output) && exact.Used.DataBytes == 324 && exact.OutputUsed == 60,
            "Selected append bytes or logical cost");
        Array.Clear(output);
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, Meter(324, 59)));
        foreach (int limit in new[] { 47, 99, 151, 207, 263, 323 })
        {
            var actual = Meter(limit);
            var reference = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, actual));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, new(observe: _ => { }), reference));
            Check(actual.Used == reference.Used && actual.DataPeak == reference.DataPeak && actual.OutputUsed == 0,
                "Refusal moved after skip");
        }
        foreach (var edge in new[] { Edge.ReadState, Edge.ReadCall, Edge.ReadJoin, Edge.DifferentBypass, Edge.Order })
        {
            var changed = Model(edge, model);
            var fallback = Bind(changed);
            Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.Run(input)) &&
                Eligible(Bind(Model(previous: changed))) && expected.SequenceEqual((byte[])runner.Run(input)),
                $"Stale proof {edge}");
        }
    }

    private static void Observation()
    {
        var linked = Model(Edge.Host).Link(["Guard.Run"],
            [new(new("host.Guard.Item", ["int", "bytes"], "char", Effect.Pure))])["Guard.Run"];
        var seed = Append("char", Empty("char"), new Rune(42));
        var saved = seed.ToArray();
        var order = new List<int>();
        CancellationTokenSource? cancel = null;
        var runner = new EntryRunner(linked, (_, args) =>
        {
            Check(saved.SequenceEqual((byte[])args[1]), "Host observed a partial append");
            Array.Clear((byte[])args[1]);
            order.Add((int)args[0]);
            if ((int)args[0] == 3) cancel?.Cancel();
            return new Rune((int)args[0]);
        });
        object[] input = [5, seed, 2];
        var expected = (byte[])runner.Run(input);
        Check(Eligible(runner) && order.SequenceEqual([2, 3, 4]), "Skipped host called");
        order.Clear();
        var options = new IterationOptions(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit) order.Add(-e.Visits);
        });
        Check(expected.SequenceEqual((byte[])runner.RunChecked(input, default, options)) &&
            order.SequenceEqual([-1, -2, -3, 2, -4, 3, -5, 4]), "Observer order");
        order.Clear();
        using var stop = new CancellationTokenSource();
        cancel = stop;
        Reject<OperationCanceledException>(() => runner.Run(input, stop.Token));
        Check(order.SequenceEqual([2, 3]) && seed.SequenceEqual(saved), "Cancellation leaked a partial append");
        cancel = null;
        order.Clear();
        var interrupted = new IterationOptions(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit && e.Visits == 4) throw new InvalidDataException("observer");
        });
        Reject<InvalidDataException>(() => runner.RunChecked(input, default, interrupted));
        Check(order.SequenceEqual([2]), "Observer failed after the guarded call");
        order.Clear();
        var log = new ApplicationLog();
        Check(expected.SequenceEqual((byte[])runner.RunObserved(input, log)) && order.SequenceEqual([2, 3, 4]) &&
            log.Events.Count(e => e.Operation == "ColumnAppend.char" && e.Phase == "settled") == 3 &&
            seed.SequenceEqual(saved), "Skipped append in log or shared snapshot");
    }
}
