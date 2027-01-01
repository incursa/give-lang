// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class IntegralTransferChecks
{
    private enum PathKind { DirectSet, WrappedSet, WrappedAppend }
    private sealed record Word(string Port, object Seed, object Value, byte[] Bytes);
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
        throw new Exception($"Expected {typeof(T).Name} at integral transfer check {checks + 1}");
    }

    private static EntryRunner Bind(EntryPackage model, string entry = "Widths.Run") =>
        new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) is IDictionary { Count: 1 };

    private static CheckedWorkMeter Meter(long data = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, data), output);

    public static int Run()
    {
        checks = 0;
        Word[] words = [
            new("sbyte", (sbyte)1, sbyte.MinValue, [0x80]),
            new("byte", (byte)1, byte.MaxValue, [0xff]),
            new("short", (short)1, (short)-32767, [1, 0x80]),
            new("ushort", (ushort)1, (ushort)0xfedc, [0xdc, 0xfe]),
            new("int", 1, int.MinValue + 1, [1, 0, 0, 0x80]),
            new("uint", 1u, 0xfedcba98u, [0x98, 0xba, 0xdc, 0xfe]),
            new("long", 1L, long.MinValue + 1, [1, 0, 0, 0, 0, 0, 0, 0x80]),
            new("ulong", 1UL, 0xfedcba9876543210UL, [0x10, 0x32, 0x54, 0x76, 0x98, 0xba, 0xdc, 0xfe])
        ];
        string file = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        var library = new SourceText(File.ReadAllText(file), file);
        foreach (var word in words)
        {
            Give(library, word);
            var opposite = words.Single(other => other.Bytes.Length == word.Bytes.Length && other.Port != word.Port);
            foreach (var kind in Enum.GetValues<PathKind>()) Raw(word, opposite, kind);
        }
        Constrained();
        return checks;
    }

    private static void Give(SourceText library, Word word)
    {
        string t = word.Port;
        string source = $$"""
            namespace Samples;
            import Collections;
            public {{t}} DirectSet({{t}} seed, {{t}} value) {
                var xs = Append(Append({{t}}[](), seed), seed);
                for (var i = 0; i < 2; i++) { xs = ReplaceAt(xs, i, value); }
                return xs[1];
            }
            public {{t}} WrappedSet({{t}} seed, {{t}} value) {
                var xs = Push<{{t}}>(Push<{{t}}>(Start<{{t}}>(), seed), seed);
                for (var i = 0; i < 2; i++) { xs = Change<{{t}}>(xs, i, value); }
                return xs.values[1];
            }
            public {{t}} WrappedAppend({{t}} seed, {{t}} value) {
                var xs = Push<{{t}}>(Start<{{t}}>(), seed);
                for (var i = 0; i < 2; i++) { xs = Push<{{t}}>(xs, value); }
                return xs.values[2];
            }
            """;
        var model = EntryPackage.Read(new GivePackage([library, new(source, "Samples.gv")]).Model.Write());
        foreach (var kind in Enum.GetValues<PathKind>())
        {
            var runner = Bind(model, "Samples." + kind);
            object[] args = [word.Seed, word.Value];
            var direct = Meter();
            var observed = Meter();
            Check(Eligible(runner) && word.Value.Equals(runner.Run(args)) &&
                word.Value.Equals(runner.RunChecked(args, default, null, direct)) &&
                word.Value.Equals(runner.RunChecked(args, default, new(observe: _ => { }), observed)) &&
                direct.Used == observed.Used && direct.Used.Iterations == 2 && direct.DataPeak == observed.DataPeak,
                $"Give {kind} {t}");
        }
    }

    private static EntryPackage Model(string port, PathKind kind, bool negative = false,
        bool alias = false, EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Widths";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        bool append = kind == PathKind.WrappedAppend;
        var definitions = ImmutableArray.CreateBuilder<NamedPlan>();
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, port),
            Op(4, "Iterate.Widths.Step", "bytes", 1, 2, 3)], 4);
        definitions.Add(new("Widths.Run", root));
        var step = ImmutableArray.CreateBuilder<Activity>();
        int Add(string name, string type, params int[] args)
        {
            step.Add(Op(step.Count + 1, name, type, args));
            return step.Count;
        }
        step.Add(Arg(1, "bytes"));
        step.Add(Arg(2, "int"));
        step.Add(Arg(3, port));
        step.Add(new(4, Form.Constant, "Const", "int", [], [], [], Literal: 0));
        int done = Add("Truth", "bool", 4);
        int index = negative ? Add("Sub", "int", 4, 2) : 2;
        if (alias) Add("ColumnCount." + port, "int", 1);
        int next;
        if (kind == PathKind.DirectSet)
            next = Add("ColumnSet." + port, "bytes", 1, index, 3);
        else
        {
            var helper = append
                ? Plan.Create([Arg(1, box), Arg(2, port), Op(3, "Field.0", "bytes", 1),
                    Op(4, "ColumnAppend." + port, "bytes", 3, 2), Op(5, "Record", box, 4)], 5)
                : Plan.Create([Arg(1, box), Arg(2, "int"), Arg(3, port), Op(4, "Field.0", "bytes", 1),
                    Op(5, "ColumnSet." + port, "bytes", 4, 2, 3), Op(6, "Record", box, 5)], 6);
            definitions.Add(new("Widths.Edit", helper));
            int state = Add("Record", box, 1);
            int call = Add("call.Widths.Edit", box, append ? [state, 3] : [state, index, 3]);
            next = Add("Field.0", "bytes", call);
        }
        int end = Add("IterationResult", "iteration.bytes", done, next);
        definitions.Add(new("Widths.Step", Plan.Create(step.ToImmutable(), end)));
        return new(definitions.ToImmutable(), ["Widths.Run"], previous);
    }

    private static void Raw(Word word, Word opposite, PathKind kind)
    {
        bool append = kind == PathKind.WrappedAppend;
        string port = word.Port;
        var model = EntryPackage.Read(Model(port, kind).Write());
        var runner = Bind(model);
        var seed = Empty(port);
        for (int i = 0; i < 3; i++) seed = Append(port, seed, word.Seed);
        int width = word.Bytes.Length;
        int length = 44 + 3 * width;
        var before = seed.ToArray();
        var expected = new byte[append ? length + 2 * width : length];
        before.CopyTo(expected, 0);
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(40), append ? 5 : 3);
        for (int i = 0; i < 2; i++) word.Bytes.CopyTo(expected, (append ? length : 44) + i * width);
        object[] args = [2, seed, word.Value];
        long cost = 4 * length + (append ? 4 * width : 0);
        var exact = Meter(cost, expected.Length);
        var result = (byte[])runner.RunChecked(args, default, null, exact);
        Check(Eligible(runner) && expected.SequenceEqual(result) && expected.SequenceEqual((byte[])runner.Run(args)) &&
            exact.Used.DataBytes == cost && exact.OutputUsed == expected.Length, $"Bytes or cost {kind} {port}");
        Array.Clear(result);
        var edited = Model(port, kind, alias: true, previous: model);
        var fallback = Bind(edited);
        Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.RunChecked(args)) &&
            Eligible(Bind(Model(port, kind, previous: edited))), $"Stale alias {kind} {port}");

        var shortData = Meter(cost - 1);
        var baseline = Meter(cost - 1);
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, shortData));
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, new(observe: _ => { }), baseline));
        Check(shortData.Used == baseline.Used && shortData.DataPeak == baseline.DataPeak && shortData.OutputUsed == 0,
            $"Refusal moved {kind} {port}");
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(args, default, null, Meter(cost, expected.Length - 1)));
        // Same width still requires the correct type digest and boxed argument.
        var other = Append(opposite.Port, Empty(opposite.Port), opposite.Seed);
        Reject<InvalidDataException>(() => runner.Run([1, other, word.Value]));
        Reject<InvalidDataException>(() => runner.RunChecked([1, seed, opposite.Value]));
        var bad = seed[..^1];
        Check(bad.SequenceEqual((byte[])runner.Run([0, bad, word.Value])), "Zero visits validated the seed");
        var failure = Meter();
        Reject<InvalidDataException>(() => runner.RunChecked([1, bad, word.Value], default, null, failure));
        Check(failure.Used.DataBytes == bad.Length && failure.OutputUsed == 0, "Invalid length cost");
        if (!append)
        {
            var negative = Bind(Model(port, kind, negative: true));
            var late = Meter();
            Reject<ArgumentOutOfRangeException>(() => negative.RunChecked(args, default, null, late));
            Reject<ArgumentOutOfRangeException>(() => negative.Run(args));
            Check(Eligible(negative) && late.Used.DataBytes == 3 * length && late.OutputUsed == 0,
                $"Negative second index {kind} {port}");
            Reject<ArgumentOutOfRangeException>(() => runner.Run([4, seed, word.Value]));
        }
        Check(seed.SequenceEqual(before) && expected.SequenceEqual((byte[])runner.Run(args)), "Seed or retry changed");
    }

    private static void Constrained()
    {
        (string Port, object Value)[] cases = [("bool", true), ("bit", new Bit(1)), ("char", new Rune('A'))];
        foreach (var (port, value) in cases)
        foreach (var kind in Enum.GetValues<PathKind>())
        {
            var runner = Bind(Model(port, kind));
            var input = Append(port, Append(port, Empty(port), value), value);
            Check(Eligible(runner) && Count(port, (byte[])runner.Run([1, input, value])) ==
                (kind == PathKind.WrappedAppend ? 3 : 2), $"Constrained {kind} {port}");
            // Corrupt the unselected second row, including a lone surrogate.
            if (port == "char") BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(48), 0xd800);
            else input[^1] = 2;
            Reject<InvalidDataException>(() => runner.RunChecked([1, input, value]));
        }
    }
}
