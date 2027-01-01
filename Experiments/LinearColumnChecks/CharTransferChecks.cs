// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class CharTransferChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Rune Train = new(0x1f686);
    private static int checks;

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
        checks++;
    }

    private static T Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { checks++; return error; }
        throw new Exception($"Expected {typeof(T).Name} at char transfer check {checks + 1}");
    }

    private static CheckedWorkMeter Meter(long data = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, data), output);

    private static EntryRunner Bind(EntryPackage package, string name = "Marks.Run") =>
        new(package.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));

    private static int Matches(EntryRunner runner) =>
        (typeof(EntryRunner).GetField("columnLoops", Hidden)!.GetValue(runner) as IDictionary)?.Count ?? 0;

    public static int Run()
    {
        checks = 0;
        Series();
        Reentry();
        foreach (bool set in new[] { false, true })
        foreach (bool wrapped in new[] { false, true })
            Raw(set, wrapped);
        return checks;
    }

    private static void Series()
    {
        const string source = """
            namespace Marks;
            import Collections;
            public char SelectMark(char replacement, bool old) {
                var xs = Start<char>();
                for (var i = 0; i < 4; i++) { xs = Push<char>(xs, '🚆'); }
                var saved = xs;
                for (var j = 0; j < 4; j++) { xs = Change<char>(xs, j, replacement); }
                return if (old) { saved.values[3] } else { xs.values[3] };
            }
            """;
        string path = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        var model = new GivePackage([new(File.ReadAllText(path), path), new(source, "Marks.gv")]).Model;
        var runner = Bind(EntryPackage.Read(model.Write()), "Marks.SelectMark");
        Check(Matches(runner) == 2, "Series<char> transfer");
        var log = new ApplicationLog();
        var high = new Rune(0x10ffff);
        Check(high.Equals(runner.RunObserved([high, false], log)) &&
            log.Events.Count(e => e.Phase == "settled" && e.Operation == "ColumnAppend.char") == 4 &&
            log.Events.Count(e => e.Phase == "settled" && e.Operation == "ColumnSet.char") == 4,
            "Missing recorded column updates");
        foreach (int scalar in new[] { 0, 0xd7ff, 0xe000, 0x10000, 0x10ffff })
        {
            var value = new Rune(scalar);
            Check(value.Equals(runner.Run([value, false])) && value.Equals(runner.RunChecked([value, false])) &&
                Train.Equals(runner.Run([value, true])), "Scalar boundary or saved marks changed");
        }
    }

    private static void Reentry()
    {
        // The outer guard can suppress the whole host-backed loop. Pass the
        // same snapshot as seed and as an independent capture on every visit.
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"),
            Op(4, "Iterate.Marks.Edit", "bytes", 1, 2, 2) with { Guards = [3] },
            new(5, Form.Select, "Select", "bytes", [3, 4, 2], [], [])], 5);
        var edit = Plan.Create([Arg(1, "bytes"), Arg(2, "int"), Arg(3, "bytes"),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(5, "Truth", "bool", 4),
            Op(6, "host.Marks.Next", "char", 2, 3), Op(7, "ColumnSet.char", "bytes", 1, 2, 6),
            Op(8, "IterationResult", "iteration.bytes", 5, 7)], 8);
        var package = new EntryPackage([new("Marks.Run", root), new("Marks.Edit", edit)], ["Marks.Run"]);
        var linked = package.Link(["Marks.Run"], [new(new("host.Marks.Next", ["int", "bytes"], "char", Effect.Pure))]);
        var seed = Append("char", Append("char", Empty("char"), Train), new Rune(0x10ffff));
        var retained = seed.ToArray();
        var inner = new Rune(0x10437);
        bool nested = false, invalid = true;
        int calls = 0;
        EntryRunner? runner = null;
        runner = new(linked["Marks.Run"], (_, args) =>
        {
            calls++;
            var capture = (byte[])args[1];
            Check(capture.SequenceEqual(retained), "Host observed partial replacement");
            if (nested) return inner;
            if ((int)args[0] == 0) return new Rune(0x1f642);
            nested = true;
            var other = (byte[])runner!.RunChecked([2, capture, 1]);
            nested = false;
            Check(inner.Equals(Get("char", other, 0)) && inner.Equals(Get("char", other, 1)),
                "Reentrant scalar replacement");
            Array.Clear(other);
            Array.Clear(capture);
            return invalid ? MemoryMarshal.Read<Rune>(BitConverter.GetBytes(0xd800)) : Train;
        });
        Check(Matches(runner) == 1 && seed.SequenceEqual((byte[])runner.Run([2, seed, 0])) && calls == 0,
            "Guarded caller lost ownership or invoked a dormant host");
        Reject<InvalidDataException>(() => runner.RunChecked([2, seed, 1]));
        Reject<InvalidDataException>(() => runner.Run([2, seed, 1]));
        Check(calls == 8 && retained.SequenceEqual(seed), "Late invalid host scalar leaked state");
        invalid = false;
        var retry = (byte[])runner.Run([2, seed, 1]);
        Check(retained.SequenceEqual(seed) && new Rune(0x1f642).Equals(Get("char", retry, 0)) &&
            Train.Equals(Get("char", retry, 1)), "Reentry changed old or new bytes");
    }

    private static EntryPackage Model(bool set, bool wrapped, bool alias = false, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Marks";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "char"),
            Op(4, "Iterate.Marks.Visit", "bytes", 1, 2, 3)], 4);
        var definitions = ImmutableArray.CreateBuilder<NamedPlan>();
        definitions.Add(new("Marks.Run", root));
        List<Activity> body = [Arg(1, "bytes"), Arg(2, "int"), Arg(3, "char"),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(5, "Truth", "bool", 4)];
        if (wrapped)
        {
            var edit = set
                ? Plan.Create([Arg(1, box), Arg(2, "int"), Arg(3, "char"), Op(4, "Field.0", "bytes", 1),
                    Op(5, "ColumnSet.char", "bytes", 4, 2, 3), Op(6, "Record", box, 5)], 6)
                : Plan.Create([Arg(1, box), Arg(2, "char"), Op(3, "Field.0", "bytes", 1),
                    Op(4, "ColumnAppend.char", "bytes", 3, 2), Op(5, "Record", box, 4)], 5);
            definitions.Add(new("Marks.Edit", edit));
            body.Add(Op(6, "Record", box, 1));
            body.Add(Op(7, "call.Marks.Edit", box, set ? [6, 2, 3] : [6, 3]));
            body.Add(Op(8, "Field.0", "bytes", 7));
        }
        else body.Add(set ? Op(6, "ColumnSet.char", "bytes", 1, 2, 3) : Op(6, "ColumnAppend.char", "bytes", 1, 3));
        int next = body.Count;
        if (alias) body.Add(Op(next + 1, "ColumnCount.char", "int", 1));
        body.Add(Op(body.Count + 1, "IterationResult", "iteration.bytes", 5, next));
        definitions.Add(new("Marks.Visit", Plan.Create([.. body], body.Count)));
        return new(definitions.ToImmutable(), ["Marks.Run"], previous);
    }

    private static byte[] Zeros(int count)
    {
        var data = new byte[44 + count * 4];
        Empty("char").CopyTo(data, 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), count);
        return data;
    }

    private static void Raw(bool set, bool wrapped)
    {
        var model = EntryPackage.Read(Model(set, wrapped).Write());
        var runner = Bind(model);
        var edited = Model(set, wrapped, alias: true, previous: model);
        Check(Matches(runner) == 1 && Matches(Bind(edited)) == 0 &&
            Matches(Bind(Model(set, wrapped, previous: edited))) == 1, "Dormant alias or stale ownership");

        var seed = Zeros(set ? 512 : 0);
        object[] args = [512, seed, Train];
        var expected = Zeros(512);
        for (int i = 44; i < expected.Length; i += 4)
        {
            expected[i] = 0x86;
            expected[i + 1] = 0xf6;
            expected[i + 2] = 1;
        }
        int work = set ? 2142208 : 1093632;
        var exact = Meter(work, expected.Length);
        var prior = Meter();
        var output = (byte[])runner.RunChecked(args, default, null, exact);
        int visits = 0;
        Check(expected.SequenceEqual(output) && expected.SequenceEqual((byte[])runner.Run(args)) &&
            expected.SequenceEqual((byte[])runner.RunChecked(args, default,
                new(observe: e => { if (e.Phase == IterationPhase.Visit) visits++; }), prior)) &&
            visits == 512 && exact.Used.DataBytes == work && exact.Used == prior.Used &&
            exact.DataPeak == prior.DataPeak && exact.OutputUsed == 2092, "Four-byte encoding or work changed");
        Array.Clear(output);
        Check(seed.SequenceEqual(Zeros(set ? 512 : 0)), "Changed detached seed");
        foreach (int limit in new[] { work - expected.Length - 1, work - 1 })
        {
            var failed = Meter(limit);
            var observed = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, failed));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, new(observe: _ => { }), observed));
            Check(failed.Used == observed.Used && failed.DataPeak == observed.DataPeak && failed.OutputUsed == 0,
                "Last scan or write refusal moved");
        }
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, Meter(work, 2091)));
        if (set)
        {
            var late = Meter();
            Reject<ArgumentOutOfRangeException>(() => runner.RunChecked([3, Zeros(2), Train], default, null, late));
            Check(late.Used.DataBytes == 5 * 52 && late.OutputUsed == 0, "Late index charged a write");
        }
        foreach (int invalid in new[] { -1, 0xd800, 0xdfff, 0x110000 })
        {
            var bad = Zeros(3);
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(52), invalid);
            var failure = Meter();
            Check(bad.SequenceEqual((byte[])runner.Run([0, bad, Train])), "Zero visits scanned a bad tail");
            Reject<InvalidDataException>(() => runner.RunChecked([1, bad, Train], default, null, failure));
            Reject<InvalidDataException>(() => runner.Run([1, bad, Train]));
            Check(failure.Used.DataBytes == 56 && failure.OutputUsed == 0, "Unselected corrupt tail ignored");

            var forged = MemoryMarshal.Read<Rune>(BitConverter.GetBytes(invalid));
            var host = Meter();
            Reject<InvalidDataException>(() => runner.RunChecked([2, seed, forged], default, null, host));
            Reject<InvalidDataException>(() => runner.Run([2, seed, forged]));
            Check(host.Used == default && host.OutputUsed == 0, "Malformed host scalar reached the loop");
        }
        if (!wrapped && !System.Diagnostics.Debugger.IsAttached) Storage(model, runner, seed, expected, set);
    }

    // Inspect the actual private buffer without changing the execution API.
    private static void Storage(EntryPackage model, EntryRunner runner, byte[] seed, byte[] expected, bool set)
    {
        var plan = model.Analyze("Marks.Run").Dependencies.Single().Plan;
        var operation = plan.Steps.Single(s => s.Activity.Name.StartsWith("Column", StringComparison.Ordinal)).Activity;
        var start = typeof(EntryRunner).GetMethod("StartColumn", Hidden)!;
        var session = Activator.CreateInstance(start.GetParameters()[2].ParameterType, CancellationToken.None, null)!;
        var state = start.Invoke(runner, [plan, seed, session])!;
        var update = state.GetType().GetMethod("Update", Hidden)!;
        var storage = state.GetType().GetField("data", Hidden)!;
        var buffers = new List<int>();
        var previous = seed;
        for (int i = 0; i < 512; i++)
        {
            update.Invoke(state, [operation, set ? (object)i : Train, set ? Train : null, session]);
            var current = (byte[])storage.GetValue(state)!;
            if (!ReferenceEquals(previous, current)) buffers.Add(current.Length);
            previous = current;
        }
        Check(set ? buffers.SequenceEqual([2092]) : buffers.SequenceEqual([48, 96, 192, 384, 768, 1536, 3072]),
            "Unexpected growth or replacement allocation");
        // Bypass host admission here to verify the second check at the writer.
        var bad = MemoryMarshal.Read<Rune>(BitConverter.GetBytes(0xd800));
        var failure = Reject<TargetInvocationException>(() => update.Invoke(state,
            [operation, set ? (object)0 : bad, set ? bad : null, session]));
        Check(failure.InnerException is InvalidDataException, "Writer admitted a surrogate");
        var finished = (byte[])state.GetType().GetMethod("Finish", Hidden)!.Invoke(state, null)!;
        Check(finished.SequenceEqual(expected) && ReferenceEquals(previous, finished) == set, "Changed final trim");
    }
}
