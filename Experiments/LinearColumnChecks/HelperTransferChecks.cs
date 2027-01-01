// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Computation.Frozen.OwnedColumn;

internal static class HelperTransferChecks
{
    private const string Entry = "Test.Run";
    private const string Box = "record.Box.cells.bytes@unit.Test";
    private static int checks;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        checks++;
    }

    private static T Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { checks++; return error; }
        throw new Exception($"Expected {typeof(T).Name} at helper transfer check {checks + 1}");
    }

    private static CheckedWorkMeter Meter(long data = long.MaxValue, long output = long.MaxValue) =>
        new(new(100000, 4096, data), output);

    private static EntryRunner Bind(EntryPackage model, string entry = Entry, int? calls = null) =>
        new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host call"), null, 65536, calls);

    private static bool Eligible(EntryRunner runner) =>
        typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runner) is IDictionary { Count: 1 };

    public static int Run()
    {
        checks = 0;
        Growth();
        Alphabet();
        Boundaries();
        Reenter();
        return checks;
    }

    private static SourceText Load(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name + ".gv");
        return new(File.ReadAllText(path), path);
    }

    private static void Growth()
    {
        var library = Load("Series");
        const string newest = "Growth.Newest";
        var model = EntryPackage.Read(new GivePackage([library, Load("Growth")],
            entries: [newest, "Growth.Stored"]).Model.Write());
        var runner = Bind(model, newest);
        Check(Eligible(runner), "Imported single-use helper did not transfer state");
        var stored = Bind(model, "Growth.Stored");
        foreach (int n in new[] { 0, 1, 17, 512 })
        {
            int answer = n == 0 ? -1 : (n - 1) * 3;
            var meter = Meter();
            var reference = Meter();
            var visits = new List<IterationEvent>();
            Check((int)runner.RunChecked([n], default, null, meter) == answer &&
                (int)runner.Run([n]) == answer &&
                (int)runner.RunChecked([n], default, new(observe: visits.Add), reference) == answer,
                "Growth.Newest mismatch");
            Check(meter.Used == reference.Used && meter.DataPeak == reference.DataPeak &&
                meter.OutputUsed == reference.OutputUsed && visits.Count(e => e.Phase == IterationPhase.Visit) == n,
                "Changed growth visit or work charge");
            if (n == 17) Check(meter.Used == new CheckedWork(356, 17, 3032), "Original work changed");
        }
        Check((int)stored.Run([10]) == 30 && (int)stored.RunChecked([11]) == -1, "Folded snapshot changed");

        const string client = """
            namespace Other;
            import Collections;
            public int Closed() {
                var seed = Push<int>(Start<int>(), 13);
                var xs = seed;
                for (var i = 0; i < 4; i++) { xs = Push<int>(xs, seed.values[0] + i); }
                return Count(seed.values) * 100 + xs.values[^1];
            }
            """;
        var app = new GivePackage([library, new(client, "Other.gv")], entries: ["Other.Closed"]).Model;
        var closed = Bind(app, "Other.Closed");
        var trace = new CheckedEntryTrace(512);
        var direct = Meter();
        var recorded = Meter();
        Check(Eligible(closed) && (int)closed.RunChecked([], default, null, direct) == 116 &&
            (int)closed.RunRecorded(default, recorded, trace) == 116 && direct.Used == recorded.Used,
            "Shared helper, old capture or recording changed");
        Check(trace.Events.Where(e => e.Operation == "ColumnAppend.int").Select(e => e.Value)
            .SequenceEqual(["48 bytes", "52 bytes", "56 bytes", "60 bytes", "64 bytes"]),
            "Private state reached a trace");
        var truncated = new CheckedEntryTrace(1);
        Check((int)closed.RunRecorded(default, Meter(), truncated) == 116 && truncated.Truncated,
            "Truncated recording changed execution");
    }

    // Exercise the real two-phase accumulator. Only the filling loop can transfer.
    // The replacement loop consults old state and carries another local.
    private static void Alphabet()
    {
        const string digit = "Incursa.FastDigits.Digit";
        const string trial = "Incursa.FastDigits.Trial";
        var library = Load("Series");
        var alphabet = Load("Alphabet");
        var exact = new GiveBuildBudget { Constants = new(Iterations: 75) };
        var compiled = new GivePackage([library, alphabet], entries: [digit], budget: exact);
        var tight = new GiveBuildBudget { Constants = new(Iterations: 74) };
        var refusal = Reject<InvalidDataException>(() => new GivePackage([library, alphabet],
            previous: compiled, entries: [digit], budget: tight));
        Check(refusal.Message.Contains("GV2080"), "Folded build quota changed");
        var folded = Bind(compiled.Model, digit);
        Check((int)folded.RunChecked([new System.Text.Rune('Z')], default, new(0)) == 31 &&
            (int)folded.Run([new System.Text.Rune('U')], default, new(0)) == -1, "Folded positions changed");

        // Invoke the same private builder dynamically to inspect the retained loops.
        var source = new SourceText(alphabet.Text +
            "\npublic int Trial(int i) { return Read<int>(Build(Alphabet), i, -1); }", alphabet.Path);
        var app = new GivePackage([library, source], entries: [trial]).Model;
        var runner = Bind(app, trial);
        var direct = Meter();
        var baseline = Meter();
        Check(Eligible(runner) && (int)runner.RunChecked([42], default, null, direct) == 31 &&
            (int)runner.RunChecked([42], default, new(observe: _ => { }), baseline) == 31 &&
            (int)runner.Run([37]) == -1 && direct.Used.Iterations == 75 && direct.Used == baseline.Used &&
            direct.DataPeak == baseline.DataPeak, "Two-phase accumulator or charges changed");
    }

    private static Activity Arg(int id, string type) => new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] args) =>
        new(id, Form.Apply, name, type, [.. args], [], []);

    // Use raw byte ports on the outer caller only. The record parameter must
    // still prevent the helper itself from being selected as a public entry.
    private enum Edge { None, OldState, Wrapped, Unwrapped, InHelper, Ordered }

    private static EntryPackage Model(Edge extra = Edge.None, bool host = false, EntryPackage? previous = null)
    {
        ImmutableArray<Activity> helper = [Arg(1, Box), Arg(2, "int"), Op(3, "Field.0", "bytes", 1),
            Op(4, "ColumnAppend.int", "bytes", 3, 2), Op(5, "Record", Box, 4)];
        if (extra == Edge.Ordered) helper = helper.SetItem(3, helper[3] with { After = [1] });
        if (extra == Edge.InHelper) helper = helper.Add(Op(6, "ColumnCount.int", "int", 3));
        var edit = Plan.Create(helper, 5);
        var step = ImmutableArray.CreateBuilder<Activity>();
        step.Add(Arg(1, "bytes"));
        step.Add(Arg(2, "int"));
        if (host) step.Add(Arg(3, "bytes"));
        int Add(string name, string type, params int[] inputs)
        {
            step.Add(Op(step.Count + 1, name, type, inputs));
            return step.Count;
        }
        step.Add(new(step.Count + 1, Form.Constant, "Const", "int", [], [], [], Literal: 0));
        int stop = Add("Truth", "bool", step.Count);
        int owner = Add("Record", Box, 1);
        int item = host ? Add("host.Test.Item", "int", 2, 3) : 2;
        int call = Add("call.Test.Edit", Box, owner, item);
        if (extra == Edge.OldState) Add("ColumnCount.int", "int", 1);
        if (extra == Edge.Wrapped) Add("Field.0", "bytes", owner);
        if (extra == Edge.Unwrapped) Add("Field.0", "bytes", call);
        int value = Add("Field.0", "bytes", call);
        int last = Add("IterationResult", "iteration.bytes", stop, value);
        var visit = Plan.Create(step.ToImmutable(), last);
        var walk = Plan.Create([Arg(1, "int"), Arg(2, "bytes"),
            Op(3, "Iterate.Test.Visit", "bytes", host ? [1, 2, 2] : [1, 2])], 3);
        return new([new(Entry, walk), new("Test.Visit", visit), new("Test.Edit", edit)], [Entry], previous);
    }

    private static void Boundaries()
    {
        var old = EntryPackage.Read(Model().Write());
        var runner = Bind(old);
        Check(Eligible(runner), "Single layer helper missed");
        Reject<InvalidDataException>(() => new EntryPackage(old.Definitions, ["Test.Edit"]));
        var seed = Empty("int");
        var expected = Append("int", Append("int", Append("int", seed, 0), 1), 2);
        object[] input = [3, seed];
        foreach (var edge in Enum.GetValues<Edge>().Where(edge => edge != Edge.None))
        {
            var edited = Model(edge, previous: old);
            var fallback = Bind(edited);
            Check(!Eligible(fallback) && expected.SequenceEqual((byte[])fallback.Run(input)) &&
                Eligible(Bind(Model(previous: edited))), $"Retained extra edge or stale ownership at {edge}");
        }
        var exact = Meter(300, 56);
        var result = (byte[])runner.RunChecked(input, default, null, exact);
        Check(expected.SequenceEqual(result) && exact.Used == new CheckedWork(42, 3, 300) &&
            exact.OutputUsed == 56, "Changed call or publication cost");
        Array.Clear(result);
        Check(seed.SequenceEqual(Empty("int")) && expected.SequenceEqual((byte[])runner.Run(input)), "Escaped storage");
        foreach (long allowance in new long[] { 43, 91, 139, 191, 243, 299 })
        {
            var first = Meter(allowance);
            var second = Meter(allowance);
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, first));
            Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, new(observe: _ => { }), second));
            Check(first.Used == second.Used && first.DataPeak == second.DataPeak && first.OutputUsed == 0,
                "Scan or output refusal moved");
        }
        Reject<CheckedWorkLimitException>(() => runner.RunChecked(input, default, null, Meter(300, 55)));
        var limited = Bind(old, calls: 2);
        Reject<EntryCallLimitException>(() => limited.Run(input));
        Reject<EntryCallLimitException>(() => limited.RunChecked(input));
        Reject<IterationLimitException>(() => runner.Run(input, default, new(2)));
        var malformed = Empty("uint");
        Check(malformed.SequenceEqual((byte[])runner.Run([0, malformed])), "Zero visits decoded seed");
        var failed = Meter();
        Reject<InvalidDataException>(() => runner.RunChecked([1, malformed], default, null, failed));
        Check(failed.Used.DataBytes == 44 && failed.OutputUsed == 0, "Invalid seed cost");

        var almost = new byte[TextConstants.MaxBodyBytes - 4];
        seed.CopyTo(almost, 0);
        BinaryPrimitives.WriteInt32LittleEndian(almost.AsSpan(40), ColumnOperation.Capacity("int") - 1);
        Check(((byte[])runner.Run([1, almost])).Length == TextConstants.MaxBodyBytes, "Exact capacity");
        Reject<InvalidDataException>(() => runner.Run([2, almost]));
        var full = Meter();
        Reject<InvalidDataException>(() => runner.RunChecked([2, almost], default, null, full));
        Check(full.Used.DataBytes == 3 * TextConstants.MaxBodyBytes - 4 && full.OutputUsed == 0,
            "Capacity failure charged an unpublished update");
        Check(Count("int", almost) == ColumnOperation.Capacity("int") - 1, "Partial update published");
    }

    private static void Reenter()
    {
        var app = Model(host: true);
        var linked = app.Link([Entry], [new(new("host.Test.Item", ["int", "bytes"], "int", Effect.Pure))])[Entry];
        var seed = Append("int", Empty("int"), 9);
        var next = Append("int", Append("int", seed, 0), 1);
        EntryRunner? runner = null;
        CancellationTokenSource? stop = null;
        runner = new(linked, (_, args) =>
        {
            Check(((byte[])args[1]).SequenceEqual(seed), "Captured seed changed");
            Array.Clear((byte[])args[1]);
            if ((int)args[0] == 1)
            {
                var inner = (byte[])runner!.Run([1, seed]);
                Check(inner.SequenceEqual(Append("int", seed, 0)), "Reentry shared a builder");
                Array.Clear(inner);
                stop?.Cancel();
            }
            return args[0];
        });
        Check(Eligible(runner), "Independent capture lost eligibility");
        using var source = new CancellationTokenSource();
        stop = source;
        Reject<OperationCanceledException>(() => runner.RunChecked([2, seed], source.Token));
        stop = null;
        var log = new ApplicationLog();
        Check(next.SequenceEqual((byte[])runner.Run([2, seed])) &&
            next.SequenceEqual((byte[])runner.RunObserved([2, seed], log)) &&
            log.Events.Count(e => e.Operation == "ColumnAppend.int") == 2 && Count("int", seed) == 1,
            "Retry, nested trace or publication changed");
    }
}
