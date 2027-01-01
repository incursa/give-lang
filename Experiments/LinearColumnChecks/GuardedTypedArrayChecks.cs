// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class GuardedTypedArrayChecks
{
    private sealed record Cell(string Port, object Seed, object Value, byte[] Bytes);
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
        throw new Exception($"Expected {typeof(T).Name} at guarded typed check {checks + 1}");
    }

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) != null;

    private static EntryRunner Bind(EntryPackage model, string name = "Pick.Run") =>
        new(model.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));

    private static CheckedWorkMeter Meter(long data = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, data), output);

    public static int Run()
    {
        checks = 0;
        Cell[] cells = [
            new("sbyte", sbyte.MaxValue, sbyte.MinValue, [0x80]),
            new("byte", byte.MinValue, byte.MaxValue, [0xff]),
            new("short", short.MaxValue, short.MinValue, [0, 0x80]),
            new("ushort", ushort.MinValue, (ushort)0x80ff, [0xff, 0x80]),
            new("int", int.MaxValue, int.MinValue, [0, 0, 0, 0x80]),
            new("uint", 0u, uint.MaxValue, [0xff, 0xff, 0xff, 0xff]),
            new("long", long.MaxValue, long.MinValue, [0, 0, 0, 0, 0, 0, 0, 0x80]),
            new("ulong", 0UL, 0xfedcba9876543210UL, [0x10, 0x32, 0x54, 0x76, 0x98, 0xba, 0xdc, 0xfe]),
            new("bit", new Bit(0), new Bit(1), [1]),
            new("bool", true, false, [0]),
            new("char", new Rune(0x10ffff), new Rune(0x1f686), [0x86, 0xf6, 1, 0])
        ];
        foreach (var cell in cells)
        {
            Source(cell);
            Retained(cell);
        }
        foreach (string port in new[] { "text", "bytes", "lines" })
            Check(!Eligible(Bind(Model(port))), $"Variable-width {port} admitted");
        return checks;
    }

    private static void Source(Cell cell)
    {
        string source = $$"""
            namespace Pick;
            public {{cell.Port}} Run({{cell.Port}} x, int position) {
                var values = {{cell.Port}}[]();
                for (var i = 0; i < 5; i++) {
                    if (i % 2 == 0) { values = Append(values, x); }
                }
                return values[position];
            }
            public {{cell.Port}} Edit({{cell.Port}} first, {{cell.Port}} x) {
                var values = Append({{cell.Port}}[](), first);
                for (var i = 0; i < 3; i++) {
                    if (i == 1) { values = ReplaceAt(values, 0, x); }
                }
                return values[0];
            }
            """;
        var model = EntryPackage.Read(new GivePackage([new(source, "Pick.gv")]).Model.Write());
        var runner = Bind(model);
        var edit = Bind(model, "Pick.Edit");
        Check(Eligible(edit) && cell.Value.Equals(edit.Run([cell.Seed, cell.Value])),
            $"Guarded replacement {cell.Port}");
        var direct = Meter();
        var observed = Meter();
        object[] args = [cell.Value, 2];
        Check(Eligible(runner) && cell.Value.Equals(runner.Run(args)) &&
            cell.Value.Equals(runner.RunChecked(args, default, null, direct)) &&
            cell.Value.Equals(runner.RunChecked(args, default, new(observe: _ => { }), observed)) &&
            direct.Used == observed.Used && direct.DataPeak == observed.DataPeak &&
            direct.Used.Iterations == 5 && direct.Used.DataBytes == 352 + 12 * cell.Bytes.Length,
            $"Guarded Give {cell.Port}");
        Reject<ArgumentOutOfRangeException>(() => runner.Run([cell.Value, 3]));
        Reject<ArgumentOutOfRangeException>(() => runner.RunChecked([cell.Value, -1]));
    }

    // The first two visits can pass the old record straight through. Retain
    // optional unused readers to exercise ownership after incremental relink.
    private static EntryPackage Model(string port, int? read = null, bool raw = false, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Pick";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, "int"), Arg(4, port),
            Op(5, "Iterate.Pick.Step", "bytes", 1, 2, 3, 4)], 5);
        List<Activity> steps = [Arg(1, "bytes"), Arg(2, "int"), Arg(3, "int"), Arg(4, port),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 0), Op(6, "Truth", "bool", 5),
            Op(7, "Less", "int", 2, 3)];
        if (raw)
        {
            steps.Add(Op(8, "ColumnAppend." + port, "bytes", 1, 4) with { Guards = [-7] });
            steps.Add(new(9, Form.Select, "Select", "bytes", [7, 1, 8], [], []));
        }
        else
        {
            steps.Add(Op(8, "Record", box, 1));
            steps.Add(Op(9, "Field.0", "bytes", 8) with { Guards = [-7] });
            steps.Add(Op(10, "ColumnAppend." + port, "bytes", 9, 4) with { Guards = [-7] });
            steps.Add(Op(11, "Record", box, 10) with { Guards = [-7] });
            steps.Add(new(12, Form.Select, "Select", box, [7, 8, 11], [], []));
            steps.Add(Op(13, "Field.0", "bytes", 12));
        }
        int result = steps.Count;
        if (read is int slot)
        {
            var consumer = slot is 8 or 11 or 12 ? Op(result + 1, "Field.0", "bytes", slot)
                : Op(result + 1, "ColumnCount." + port, "int", slot);
            steps.Add(consumer with { Guards = steps[slot - 1].Guards });
        }
        steps.Add(Op(steps.Count + 1, "IterationResult", "iteration.bytes", 6, result));
        var step = Plan.Create([.. steps], steps.Count);
        return new([new("Pick.Run", root), new("Pick.Step", step)], ["Pick.Run"], previous);
    }

    private static void Retained(Cell cell)
    {
        var port = cell.Port;
        var model = EntryPackage.Read(Model(port).Write());
        var runner = Bind(model);
        var seed = Append(port, Empty(port), cell.Seed);
        var original = seed.ToArray();
        int width = cell.Bytes.Length;
        byte[] expected = [.. original, .. cell.Bytes, .. cell.Bytes];
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(40), 3);
        object[] args = [4, seed, 2, cell.Value];
        int total = 4 * (seed.Length + width);
        var exact = Meter(total, expected.Length);
        var output = (byte[])runner.RunChecked(args, default, null, exact);
        Check(Eligible(runner) && expected.SequenceEqual(output) && expected.SequenceEqual((byte[])runner.Run(args)) &&
            exact.Used.DataBytes == total && exact.OutputUsed == expected.Length, $"Stored bytes {port}");
        Array.Clear(output);
        var raw = Bind(Model(port, raw: true));
        Check(!Eligible(raw) && expected.SequenceEqual((byte[])raw.Run(args)), $"Raw join {port}");
        foreach (int slot in new[] { 1, 8, 9, 10, 11, 12, 13 })
        {
            var edit = Model(port, slot, previous: model);
            var fallback = Bind(edit);
            Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.RunChecked(args)) &&
                Eligible(Bind(Model(port, previous: edit))), $"Stale alias at {port} slot {slot}");
        }
        foreach (int limit in new[] { total - expected.Length - 1, total - 1 })
        {
            var a = Meter(limit);
            var b = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, a));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, new(observe: _ => { }), b));
            Check(a.Used == b.Used && a.DataPeak == b.DataPeak && a.OutputUsed == 0, "Moved quota refusal");
        }
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, Meter(total, expected.Length - 1)));

        var bad = Append(port, seed, cell.Seed);
        if (port == "char") BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(48), 0xd800);
        else if (port is "bit" or "bool") bad[^1] = 2;
        else bad = bad[..^1];
        var failure = Meter();
        Check(bad.SequenceEqual((byte[])runner.RunChecked([2, bad, 2, cell.Value], default, null, Meter(0))),
            "Validated skipped prefix");
        Reject<InvalidDataException>(() => runner.RunChecked([3, bad, 2, cell.Value], default, null, failure));
        Reject<InvalidDataException>(() => runner.Run([3, bad, 2, cell.Value]));
        Check(failure.Used.Iterations == 3 && failure.Used.DataBytes == bad.Length && failure.OutputUsed == 0 &&
            seed.SequenceEqual(original) && expected.SequenceEqual((byte[])runner.Run(args)), $"Fault or retry {port}");
        if (port is "byte" or "ulong") Capacity(cell, runner);
    }

    private static void Capacity(Cell cell, EntryRunner runner)
    {
        int width = cell.Bytes.Length;
        int capacity = ColumnOperation.Capacity(cell.Port);
        int end = 44 + capacity * width;
        byte[] seed = new byte[end - width];
        Empty(cell.Port).CopyTo(seed, 0);
        BinaryPrimitives.WriteInt32LittleEndian(seed.AsSpan(40), capacity - 1);
        byte[] full = (byte[])runner.Run([2, seed, 1, cell.Value]);
        Check(full.Length == end && cell.Value.Equals(Get(cell.Port, full, capacity - 1)), "Last legal append");
        var failed = Meter();
        Reject<InvalidDataException>(() => runner.RunChecked([3, seed, 1, cell.Value], default, null, failed));
        Check(failed.Used.DataBytes == 3 * end - width && failed.OutputUsed == 0 &&
            Count(cell.Port, seed) == capacity - 1, "Over-capacity update changed seed or charged a write");
    }
}
