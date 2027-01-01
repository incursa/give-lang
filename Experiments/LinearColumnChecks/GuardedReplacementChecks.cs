// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class GuardedReplacementChecks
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
        throw new Exception($"Expected {typeof(T).Name} at guarded replacement check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) != null;

    private static EntryRunner Bind(EntryPackage model, string entry = "Rows.Run", int? calls = null) =>
        new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"), null, 65536, calls);

    private static CheckedWorkMeter Meter(long data = 1 << 20, long output = 1 << 20) =>
        new(new(100000, 4096, data), output);

    // An observer keeps the ordinary immutable path available as an independent reference.
    private static void Fault<T>(EntryRunner runner, object[] args, long visits, long bytes) where T : Exception
    {
        var actual = Meter();
        var reference = Meter();
        Reject<T>(() => runner.RunChecked(args, default, null, actual));
        Reject<T>(() => runner.RunChecked(args, default, new(observe: _ => { }), reference));
        Reject<T>(() => runner.Run(args));
        Check(actual.Used == reference.Used && actual.DataPeak == reference.DataPeak &&
            actual.Used.Iterations == visits && actual.Used.DataBytes == bytes && actual.OutputUsed == 0,
            $"Moved {typeof(T).Name} at {actual.Used}");
    }

    private static void Short(EntryRunner runner, object[] args, CheckedWork budget, long output)
    {
        var a = new CheckedWorkMeter(budget, output);
        var b = new CheckedWorkMeter(budget, output);
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, a));
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, new(observe: _ => { }), b));
        Check(a.Used == b.Used && a.DataPeak == b.DataPeak && a.OutputUsed == 0, "Quota moved");
    }

    public static int Run()
    {
        checks = 0;
        Source();
        (string Port, object Old, object Item)[] cases = [
            ("sbyte", sbyte.MaxValue, sbyte.MinValue), ("byte", byte.MinValue, byte.MaxValue),
            ("short", short.MaxValue, short.MinValue), ("ushort", ushort.MinValue, ushort.MaxValue),
            ("int", int.MaxValue, int.MinValue), ("uint", 0u, uint.MaxValue),
            ("long", long.MaxValue, long.MinValue), ("ulong", 0UL, ulong.MaxValue),
            ("char", new Rune(0x10ffff), new Rune(0x1f686)), ("bool", false, true), ("bit", new Bit(0), new Bit(1))
        ];
        foreach (bool helper in new[] { false, true })
        {
            Relink(helper);
            Reentry(helper);
            foreach (var (port, old, item) in cases) Retained(port, old, item, helper);
            foreach (string port in new[] { "text", "lines", "bytes" })
                Check(!Eligible(Bind(Model(port, helper))), $"Variable width {port}");
        }
        return checks;
    }

    private static void Source()
    {
        const string source = """
            namespace Store;
            import Collections;
            public int SeriesEdit(int n) {
                var xs = Push<int>(Push<int>(Push<int>(Start<int>(), 4), 5), 6);
                var old = xs;
                for (var i = 0; i < n; i++) {
                    if (i % 2 == 0) { xs = Change<int>(xs, i / 2, 60 / (i - 1)); }
                }
                return xs.values[2] - old.values[2];
            }
            public int ArrayEdit(int n) {
                var xs = Append(Append(Append(int[](), 4), 5), 6);
                var old = xs;
                for (var i = 0; i < n; i++) {
                    if (i % 2 == 1) { continue; }
                    xs = ReplaceAt(xs, i / 2, 60 / (i - 1));
                }
                return xs[2] - old[2];
            }
            public int Closed() { return SeriesEdit(5); }
            public int IndexFault(int n) {
                var xs = Push<int>(Start<int>(), 42);
                for (var i = 0; i < n; i++) {
                    if (i != 1) { xs = Change<int>(xs, 1 / (i - 2), i); }
                }
                return xs.values[0];
            }
            public int ItemFault(int n) {
                var xs = Append(int[](), 42);
                for (var i = 0; i < n; i++) {
                    if (i != 1) { xs = ReplaceAt(xs, i, 1 / (i - 2)); }
                }
                return xs[0];
            }
            public char InvalidItem(int n) {
                var xs = Push<char>(Start<char>(), 'a');
                for (var i = 0; i < n; i++) {
                    if (i != 1) { xs = Change<char>(xs, i, (char)(55294 + i)); }
                }
                return xs.values[0];
            }
            public int Shared(int n) {
                var xs = Append(int[](), 42);
                for (var i = 0; i < n; i++) {
                    if (i != 1) { xs = ReplaceAt(xs, Count(xs) - 1, xs[0] + i); }
                }
                return xs[0];
            }
            """;
        string path = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        var package = new GivePackage([new(File.ReadAllText(path), path), new(source, "Store.gv")]).Model;
        var model = EntryPackage.Read(package.Write());
        foreach (string name in new[] { "SeriesEdit", "ArrayEdit" })
        {
            var runner = Bind(model, "Store." + name);
            Check(Eligible(runner), name);
            foreach (int n in new[] { 0, 5 })
            {
                int expected = n == 0 ? 0 : 14;
                int slots = name == "SeriesEdit" ? 46 : 25;
                if (n == 5) slots = name == "SeriesEdit" ? 180 : 150;
                var exact = new CheckedWork(slots, n, n == 0 ? 456 : 792);
                var meter = new CheckedWorkMeter(exact, 4);
                Check((int)runner.RunChecked([n], default, null, meter) == expected &&
                    (int)runner.Run([n]) == expected && meter.Used == exact && meter.OutputUsed == 4, name);
                Short(runner, [n], exact with { DataBytes = exact.DataBytes - 1 }, 4);
                Short(runner, [n], exact with { Slots = slots - 1 }, 4);
                if (n > 0) Short(runner, [n], exact with { Iterations = n - 1 }, 4);
                Short(runner, [n], exact, 3);
            }
            Fault<ArgumentOutOfRangeException>(runner, [7], 7, 792);
        }
        foreach (string name in new[] { "IndexFault", "ItemFault" })
        {
            var runner = Bind(model, "Store." + name);
            Check(Eligible(runner) && (int)runner.Run([2]) == 0, name);
            Fault<DivideByZeroException>(runner, [3], 3, 232);
        }
        var invalid = Bind(model, "Store.InvalidItem");
        Check(Eligible(invalid) && (Rune)invalid.Run([2]) == new Rune(55294), "Legal char before surrogate");
        Fault<InvalidDataException>(invalid, [3], 3, 232);
        var shared = Bind(model, "Store.Shared");
        Check(!Eligible(shared) && (int)shared.Run([4]) == 47, "State reused for index and item");
        var trace = new CheckedEntryTrace(512);
        Check((int)Bind(model, "Store.Closed").RunRecorded(default, Meter(), trace) == 14 &&
            trace.Events.Count(e => e.Operation == "ColumnSet.int" && e.Value == "56 bytes") == 3,
            "Unselected or private value in recorded edits");
    }

    private enum Edge { None, Backwards, Raw, Ordered, Swapped, Host }

    // For i >= skip, write the captured item at i - skip. Capture the original
    // seed separately from the carried column for the reentrant host control.
    private static EntryPackage Model(string port, bool helper, Edge edge = Edge.None,
        int read = 0, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Rows";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"), Arg(4, port),
            Op(5, "Iterate.Rows.Step", "bytes", 1, 2, 3, 4, 2)], 5);
        List<NamedPlan> definitions = [new("Rows.Run", root)];
        List<Activity> body = [Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"), Arg(4, port), Arg(5, "bytes"),
            new(6, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(7, "Truth", "bool", 6),
            Op(8, "Less", "int", 2, 3),
            Op(9, "Sub", "int", edge == Edge.Backwards ? [3, 2] : [2, 3]) with { Guards = [-8] }];
        int Guard(string name, string type, params int[] args)
        {
            body.Add(Op(body.Count + 1, name, type, args) with { Guards = [-8] });
            return body.Count;
        }
        int item = edge == Edge.Host ? Guard("host.Rows.Item", port, 2, 5) : 4;
        int old = 1;
        if (edge != Edge.Raw)
        {
            old = body.Count + 1;
            body.Add(Op(old, "Record", box, 1));
        }
        int updated;
        if (helper)
        {
            var edit = Plan.Create([Arg(1, box), Arg(2, "int"), Arg(3, port), Op(4, "Field.0", "bytes", 1),
                Op(5, "ColumnSet." + port, "bytes", edge == Edge.Swapped ? [4, 3, 2] : [4, 2, 3]),
                Op(6, "Record", box, 5)], 6);
            definitions.Add(new("Rows.Change", edit));
            updated = Guard("call.Rows.Change", box, old, 9, item);
        }
        else
        {
            int data = edge == Edge.Raw ? old : Guard("Field.0", "bytes", old);
            updated = Guard("ColumnSet." + port, "bytes", data, 9, item);
            if (edge != Edge.Raw) updated = Guard("Record", box, updated);
        }
        if (edge == Edge.Ordered) body[^1] = body[^1] with { After = [old] };
        body.Add(new(updated + 1, Form.Select, "Select", edge == Edge.Raw ? "bytes" : box, [8, old, updated], [], []));
        if (edge != Edge.Raw) body.Add(Op(updated + 2, "Field.0", "bytes", updated + 1));
        int result = body.Count;
        if (read != 0)
        {
            var slot = body[read - 1];
            var extra = slot.Type == box ? Op(result + 1, "Field.0", "bytes", read)
                : Op(result + 1, "ColumnCount." + port, "int", read);
            body.Add(extra with { Guards = slot.Guards });
        }
        body.Add(Op(body.Count + 1, "IterationResult", "iteration.bytes", 7, result));
        definitions.Add(new("Rows.Step", Plan.Create([.. body], body.Count)));
        return new([.. definitions], ["Rows.Run"], previous);
    }

    private static void Retained(string port, object old, object item, bool helper)
    {
        var model = EntryPackage.Read(Model(port, helper).Write());
        var runner = Bind(model);
        var seed = Append(port, Append(port, Empty(port), old), old);
        var snapshot = seed.ToArray();
        var expected = Set(port, Set(port, seed, 0, item), 1, item);
        int size = seed.Length;
        object[] input = [4, seed, 2, item];
        var meter = Meter(4 * size, size);
        var output = (byte[])runner.RunChecked(input, default, null, meter);
        Check(Eligible(runner) && expected.SequenceEqual(output) && expected.SequenceEqual((byte[])runner.Run(input)) &&
            meter.Used.DataBytes == 4 * size && meter.Used.Iterations == 4 && meter.OutputUsed == size,
            $"Guarded replacement {port} helper={helper}");
        Array.Clear(output);
        for (int i = 1; i <= 4; i++) Short(runner, input, meter.Used with { DataBytes = i * size - 1 }, size);
        Short(runner, input, meter.Used, size - 1);
        Fault<ArgumentOutOfRangeException>(runner, [5, seed, 2, item], 5, 5 * size);
        var backwards = Bind(Model(port, helper, Edge.Backwards));
        Check(Eligible(backwards), "Independent negative index");
        Fault<ArgumentOutOfRangeException>(backwards, input, 4, 3 * size);

        var bad = seed.ToArray();
        if (port == "char") BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(48), 0xd800);
        else if (port is "bit" or "bool") bad[^1] = 2;
        else bad = bad[..^1];
        var limited = Bind(model, calls: 0);
        foreach (int count in new[] { 0, 2 })
        {
            object[] skipped = [count, bad, 2, item];
            Check(bad.SequenceEqual((byte[])limited.RunChecked(skipped, default, null, Meter(0))) &&
                bad.SequenceEqual((byte[])limited.Run(skipped)), "Skipped prefix validated");
        }
        if (helper) Reject<EntryCallLimitException>(() => limited.Run([3, bad, 2, item]));
        Reject<IterationLimitException>(() => runner.Run([3, bad, 2, item], default, new(2)));
        Fault<InvalidDataException>(runner, [3, bad, 2, item], 3, bad.Length);
        Check(snapshot.SequenceEqual(seed) && expected.SequenceEqual((byte[])runner.Run(input)), "Alias or retry");
    }

    private static void Relink(bool helper)
    {
        var model = Model("int", helper);
        var original = Bind(model);
        var seed = Append("int", Append("int", Empty("int"), 4), 5);
        object[] args = [4, seed, 2, 1];
        var expected = Set("int", Set("int", seed, 0, 1), 1, 1);
        // Every state edge, including the selected arm, join and outgoing projection.
        foreach (int slot in helper ? new[] { 1, 10, 11, 12, 13 } : new[] { 1, 10, 11, 12, 13, 14, 15 })
        {
            var changed = Model("int", helper, read: slot, previous: model);
            var fallback = Bind(changed);
            Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.RunChecked(args)) &&
                Eligible(Bind(Model("int", helper, previous: changed))), $"Stale alias at {slot}");
        }
        var ordered = Bind(Model("int", helper, Edge.Ordered, previous: model));
        Check(!Eligible(ordered) && expected.SequenceEqual((byte[])ordered.Run(args)), "Ordered update");
        if (helper)
        {
            // Change only the callee while the caller and both parameter types remain identical.
            var swapped = Bind(Model("int", true, Edge.Swapped, previous: model));
            Check(!Eligible(swapped) && Set("int", seed, 1, 1).SequenceEqual((byte[])swapped.Run(args)),
                "Reused forwarding proof after swapping index and item");
        }
        else
        {
            var raw = Bind(Model("int", false, Edge.Raw, previous: model));
            Check(!Eligible(raw) && expected.SequenceEqual((byte[])raw.Run(args)), "Raw join admitted");
        }
        Check(Eligible(original) && expected.SequenceEqual((byte[])original.Run(args)), "Original link changed");
    }

    private static void Reentry(bool helper)
    {
        var link = Model("char", helper, Edge.Host).Link(["Rows.Run"],
            [new(new("host.Rows.Item", ["int", "bytes"], "char", Effect.Pure))])["Rows.Run"];
        var old = new Rune(65);
        var item = new Rune(0x1f686);
        var seed = Append("char", Append("char", Empty("char"), old), old);
        var saved = seed.ToArray();
        var once = Set("char", seed, 0, item);
        var expected = Set("char", once, 1, item);
        object[] args = [4, seed, 2, old];
        List<int> calls = [];
        bool invalid = true;
        CancellationTokenSource? cancel = null;
        EntryRunner? runner = null;
        runner = new(link, (_, inputs) =>
        {
            var capture = (byte[])inputs[1];
            Check(saved.SequenceEqual(capture), "Host observed private updates");
            int i = (int)inputs[0];
            calls.Add(i);
            if (i == 3)
            {
                Check(once.SequenceEqual((byte[])runner!.RunChecked([3, capture, 2, old])), "Recursive update");
                cancel?.Cancel();
                if (invalid) return MemoryMarshal.Read<Rune>(BitConverter.GetBytes(0xd800));
            }
            Array.Clear(capture);
            return item;
        });
        Check(Eligible(runner), "Independent item host");
        Reject<InvalidDataException>(() => runner.RunChecked(args));
        Reject<InvalidDataException>(() => runner.Run(args));
        Check(calls.SequenceEqual([2, 3, 2, 2, 3, 2]), "Invalid scalar order");
        invalid = false;
        calls.Clear();
        using var stop = new CancellationTokenSource();
        cancel = stop;
        Reject<OperationCanceledException>(() => runner.Run(args, stop.Token));
        Check(calls.SequenceEqual([2, 3, 2]), "Cancellation order");
        cancel = null;
        calls.Clear();
        var observer = new IterationOptions(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit) calls.Add(-e.Visits);
        });
        Check(expected.SequenceEqual((byte[])runner.RunChecked(args, default, observer)) &&
            calls.SequenceEqual([-1, -2, -3, 2, -4, 3, 2]), "Observer order");
        calls.Clear();
        var log = new ApplicationLog();
        Check(expected.SequenceEqual((byte[])runner.RunObserved(args, log)) && calls.SequenceEqual([2, 3, 2]) &&
            log.Events.Count(e => e.Operation == "ColumnSet.char" && e.Phase == "settled") == 2 &&
            saved.SequenceEqual(seed), "Logged an unselected edit or lost original snapshot");
    }
}
