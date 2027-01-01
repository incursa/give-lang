// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class FlagTransferChecks
{
    private enum Edge { None, ReadSeed, ReadProduct, Host }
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
        throw new Exception($"Expected {typeof(T).Name} at flag transfer check {checks + 1}");
    }

    private static int Matches(EntryRunner runner) =>
        (typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) as IDictionary)?.Count ?? 0;

    private static CheckedWorkMeter Meter(long data = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, data), output);

    private static EntryRunner Bind(EntryPackage model, string entry = "Flags.Run") =>
        new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));

    public static int Run()
    {
        checks = 0;
        foreach (var port in new[] { "bool", "bit" })
        {
            object zero = port == "bool" ? false : new Bit(0);
            object one = port == "bool" ? true : new Bit(1);
            Give(port, zero, one);
            foreach (bool set in new[] { false, true })
            foreach (bool wrapped in new[] { false, true })
                Exercise(port, zero, one, set, wrapped);
        }
        return checks;
    }

    private static void Give(string port, object zero, object one)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Series.gv");
        string source = $$"""
            namespace Flags;
            import Collections;
            public {{port}} Build({{port}} a, {{port}} b, bool old) {
                var xs = Start<{{port}}>();
                for (var i = 0; i < 5; i++) { xs = Push<{{port}}>(xs, a); }
                var saved = xs;
                for (var j = 0; j < 5; j++) { xs = Change<{{port}}>(xs, j, b); }
                return if (old) { saved.values[4] } else { xs.values[4] };
            }
            """;
        var model = new GivePackage([new(File.ReadAllText(path), path), new(source, "Flags.gv")]).Model;
        var runner = Bind(model, "Flags.Build");
        var normal = Meter();
        var observed = Meter();
        Check(Matches(runner) == 2 && one.Equals(runner.RunChecked([zero, one, false], default, null, normal)) &&
            one.Equals(runner.RunChecked([zero, one, false], default, new(observe: _ => { }), observed)) &&
            normal.Used == observed.Used && normal.DataPeak == observed.DataPeak && normal.Used.Iterations == 10 &&
            zero.Equals(runner.Run([zero, one, true])) && zero.Equals(runner.Run([one, zero, false])),
            "Give private flag snapshots " + port);
    }

    private static EntryPackage Model(string port, bool set, bool wrapped, Edge edge = Edge.None,
        EntryPackage? previous = null)
    {
        const string box = "record.Box.cells.bytes@unit.Flags";
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        var definitions = ImmutableArray.CreateBuilder<NamedPlan>();
        var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Arg(3, port), Arg(4, port),
            Op(5, "Iterate.Flags.Step", "bytes", 1, 2, 3, 4)], 5);
        definitions.Add(new("Flags.Run", root));
        var step = ImmutableArray.CreateBuilder<Activity>();
        int Add(string name, string type, params int[] args)
        {
            step.Add(Op(step.Count + 1, name, type, args));
            return step.Count;
        }
        step.Add(Arg(1, "bytes"));
        step.Add(Arg(2, "int"));
        step.Add(Arg(3, port));
        step.Add(Arg(4, port));
        step.Add(new(5, Form.Constant, "Const", "int", [], [], [], Literal: 0));
        int done = Add("Truth", "bool", 5);
        step.Add(edge == Edge.Host ? Op(7, "host.Flags.Next", port, 2)
            : new(7, Form.Select, "Select", port, [2, 4, 3], [], []));
        if (edge == Edge.ReadSeed) Add("ColumnCount." + port, "int", 1);
        int next;
        if (wrapped)
        {
            var helper = set
                ? Plan.Create([Arg(1, box), Arg(2, "int"), Arg(3, port), Op(4, "Field.0", "bytes", 1),
                    Op(5, "ColumnSet." + port, "bytes", 4, 2, 3), Op(6, "Record", box, 5)], 6)
                : Plan.Create([Arg(1, box), Arg(2, port), Op(3, "Field.0", "bytes", 1),
                    Op(4, "ColumnAppend." + port, "bytes", 3, 2), Op(5, "Record", box, 4)], 5);
            definitions.Add(new("Flags.Edit", helper));
            int state = Add("Record", box, 1);
            int call = Add("call.Flags.Edit", box, set ? [state, 2, 7] : [state, 7]);
            next = Add("Field.0", "bytes", call);
        }
        else next = set ? Add("ColumnSet." + port, "bytes", 1, 2, 7) : Add("ColumnAppend." + port, "bytes", 1, 7);
        if (edge == Edge.ReadProduct) Add("ColumnCount." + port, "int", next);
        int end = Add("IterationResult", "iteration.bytes", done, next);
        definitions.Add(new("Flags.Step", Plan.Create(step.ToImmutable(), end)));
        return new(definitions.ToImmutable(), ["Flags.Run"], previous);
    }

    private static void Exercise(string port, object zero, object one, bool set, bool wrapped)
    {
        string name = $"{port} set={set} wrapped={wrapped}";
        var model = EntryPackage.Read(Model(port, set, wrapped).Write());
        var runner = Bind(model);
        Check(Matches(runner) == 1, "Missing transfer " + name);
        byte[] seed = Append(port, Empty(port), one);
        for (int i = 0; i < 4; i++) seed = Append(port, seed, zero);
        byte[] original = seed.ToArray();
        byte[] expected = set ? seed.ToArray() : [.. seed, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(40), set ? 5 : 9);
        new byte[] { 0, 1, 1, 1 }.CopyTo(expected, set ? 44 : seed.Length);
        object[] input = [4, seed, zero, one];
        int work = set ? 392 : 408;
        var exact = Meter(work, expected.Length);
        var baseline = Meter();
        var visits = new List<IterationEvent>();
        var output = (byte[])runner.RunChecked(input, default, null, exact);
        Check(output.SequenceEqual(expected) && expected.SequenceEqual((byte[])runner.Run(input)) &&
            expected.SequenceEqual((byte[])runner.RunChecked(input, default, new(observe: visits.Add), baseline)) &&
            exact.Used == baseline.Used && exact.DataPeak == baseline.DataPeak && exact.Used.DataBytes == work &&
            exact.OutputUsed == expected.Length && visits.Count(e => e.Phase == IterationPhase.Visit) == 4, name);
        Array.Clear(output);
        var log = new ApplicationLog();
        Check(expected.SequenceEqual((byte[])runner.RunObserved(input, log)) &&
            log.Events.Count(e => e.Operation == (set ? "ColumnSet." : "ColumnAppend.") + port &&
                e.Phase == "settled") == 4, "Recorded " + name);
        foreach (var edge in new[] { Edge.ReadSeed, Edge.ReadProduct })
        {
            var edited = Model(port, set, wrapped, edge, model);
            var fallback = Bind(edited);
            Check(Matches(fallback) == 0 && expected.SequenceEqual((byte[])fallback.Run(input)) &&
                Matches(Bind(Model(port, set, wrapped, previous: edited))) == 1, $"Extra {edge} {name}");
        }
        int end = expected.Length;
        foreach (int limit in new[] { work - end - 1, work - 1 })
        {
            var direct = Meter(limit);
            var prior = Meter(limit);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, direct));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, new(observe: _ => { }), prior));
            Check(direct.Used == prior.Used && direct.DataPeak == prior.DataPeak && direct.OutputUsed == 0,
                "Changed refusal " + name);
        }
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, Meter(work, end - 1)));
        byte[] malformed = seed.ToArray();
        malformed[^1] = 2;
        var invalid = Meter();
        Check(malformed.SequenceEqual((byte[])runner.Run([0, malformed, zero, one])), "Eager validation " + name);
        Reject<InvalidDataException>(() => runner.RunChecked([1, malformed, zero, one], default, null, invalid));
        Reject<InvalidDataException>(() => runner.Run([1, malformed, zero, one]));
        Check(invalid.Used.DataBytes == seed.Length && invalid.OutputUsed == 0, "Unselected cell " + name);
        if (set)
        {
            var late = Meter();
            Reject<ArgumentOutOfRangeException>(() => runner.RunChecked([6, seed, zero, one], default, null, late));
            Check(late.Used.DataBytes == 11 * seed.Length && late.OutputUsed == 0, "Late bound " + name);
        }
        HostValues(port, set, wrapped, seed, zero, one, runner);
        Check(seed.SequenceEqual(original) && expected.SequenceEqual((byte[])runner.Run(input)), "Alias or retry " + name);
    }

    private static void HostValues(string port, bool set, bool wrapped, byte[] seed, object zero, object one,
        EntryRunner runner)
    {
        // A boxed host scalar can bypass the CLR constructor.
        object raw = port == "bit" ? MemoryMarshal.Read<Bit>(BitConverter.GetBytes(2)) :
            MemoryMarshal.Read<bool>(new byte[] { 2 });
        object[] args = [3, seed, zero, raw];
        if (port == "bit")
        {
            var meter = Meter();
            Reject<InvalidDataException>(() => runner.RunChecked(args, default, null, meter));
            Check(meter.Used == default && meter.OutputUsed == 0, "Invalid bit admitted at boundary");
        }
        else
        {
            var prior = (byte[])runner.RunChecked(args, default, new(observe: _ => { }));
            Check(prior.SequenceEqual((byte[])runner.Run(args)) && Count(port, prior) == (set ? 5 : 8),
                "Non-normal CLR bool changed");
        }
        var linked = Model(port, set, wrapped, Edge.Host).Link(["Flags.Run"],
            [new(new("host.Flags.Next", ["int"], port, Effect.Pure))])["Flags.Run"];
        using var stop = new CancellationTokenSource();
        int seen = 0;
        var host = new EntryRunner(linked, (_, inputs) =>
        {
            seen++;
            if ((int)inputs[0] == 1)
            {
                if (port == "bit") return raw;
                stop.Cancel();
            }
            return one;
        });
        if (port == "bit") Reject<InvalidDataException>(() => host.RunChecked([3, seed, zero, one]));
        else Reject<OperationCanceledException>(() => host.RunChecked([3, seed, zero, one], stop.Token));
        Check(Matches(host) == 1 && seen == 2, "Second visit host refusal moved");
    }
}
