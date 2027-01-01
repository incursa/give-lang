// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Exercise the two retained schedulers through reloaded, linked Give exports.
// Exercise execution limits and traces independently of optimizer decisions.
internal static class FoldRunnerChecks
{
    private const string Root = "Ledger.Run";
    private static readonly IterationOptions NoLoops = new(0, _ => throw new Exception("Unexpected loop event"));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Retained fold: " + message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static EntryPackage Compile(string source, bool record = false)
    {
        SourceText file = new("namespace Ledger;\n" + source, "Ledger.gv");
        var app = record ? new GivePackage([file], recordEntries: [Root]) :
            new GivePackage([file], entries: [Root]);
        var model = EntryPackage.Read(app.Model.Write());
        Check(model.UsesRetainedFolds, "missing fold dispatch");
        return model;
    }

    private static EntryRunner Closed(EntryPackage model, int? limit = null) =>
        new(model.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"), null, 65536, limit);

    private static object Invoke(EntryRunner runner, bool prepared, object[] args, CancellationToken token = default) =>
        prepared ? runner.Run(args, token, NoLoops) : runner.RunChecked(args, token, NoLoops);

    public static void Run()
    {
        HostOrder();
        Limits();
        Snapshots();
        Trace();
        DeepCalls();
        Console.WriteLine("PASS retained fold scheduling, ordered hosts, quotas, snapshots, traces and deep calls");
    }

    private static void HostOrder()
    {
        var model = Compile("""
            read int Left();
            read int Right();
            ordered sink int Put(int n);
            private record Pair { int x; int y; }
            private Pair Step(Pair p, int i) { return Pair(p.x + p.y, p.x + i); }
            public int Run(int n) {
                var begin = Put(-1);
                var seed = Pair(Left(), Right());
                var result = Fold(n, seed, Step);
                return Put(result.x);
            }
            """);
        var link = model.Link([Root], [
            new(new("host.Ledger.Left", [], "int", Effect.Read)),
            new(new("host.Ledger.Right", [], "int", Effect.Read)),
            new(new("host.Ledger.Put", ["int"], "int", Effect.Ordered, "sink"), "sink")
        ])[Root];
        foreach (bool prepared in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            var events = new List<string>();
            bool cancel = false, fail = false;
            var runner = new EntryRunner(link, (binding, args) =>
            {
                string op = binding.Contract.Name;
                if (op == "host.Ledger.Put")
                {
                    events.Add(FormattableString.Invariant($"put:{args[0]}"));
                    return args[0];
                }
                events.Add(op);
                if (cancel) stop.Cancel();
                if (fail) throw new IOException("seed");
                return op switch
                {
                    "host.Ledger.Left" => 2,
                    "host.Ledger.Right" => 4,
                    _ => throw new Exception(op)
                };
            });
            int Run(int n) => (int)Invoke(runner, prepared, [n], stop.Token);
            Throws<ArgumentOutOfRangeException>(() => Run(-1));
            Check(events is ["put:-1"], "invalid count evaluated seed or dropped ordered root");
            events.Clear();
            // Both updates must read the same prior x, even after x + y has settled.
            foreach (var (count, expected) in new[] { (0, 2), (2, 8), (3, 15) })
            {
                Check(Run(count) == expected && events.SequenceEqual(
                    ["put:-1", "host.Ledger.Left", "host.Ledger.Right", "put:" + expected]), "input order or publication");
                events.Clear();
            }
            fail = true;
            Throws<IOException>(() => Run(0));
            Check(events is ["put:-1", "host.Ledger.Left"], "advanced after first seed failure");
            events.Clear();
            fail = false;
            cancel = true;
            Throws<OperationCanceledException>(() => Run(3));
            Check(events is ["put:-1", "host.Ledger.Left"], "advanced after cancellation");
        }
    }

    private static void Limits()
    {
        var step = Compile("""
            private int Next(int x) { return x + 1; }
            private int Step(int x, int i) { return Next(x); }
            public int Run(int n) { return Fold(n, 3, Step); }
            """);
        var strict = Compile("""
            private record Pair { int first; int last; }
            private int Later(int x) { return x + 1; }
            private Pair Step(Pair p, int i) { return Pair(1 / i, Later(p.last)); }
            public int Run(int n) {
                var row = Fold(n, Pair(3, 7), Step);
                return row.last;
            }
            """);
        var bytes = Closed(Compile("""
            private int Step(int x, int b) { return x + b; }
            public int Run(bytes data, int n) { return FoldBytes(data, 3 / n, Step); }
            """));
        foreach (bool prepared in new[] { false, true })
        {
            Check((int)Invoke(Closed(step, 0), prepared, [0]) == 3, "zero dispatch");
            Check((int)Invoke(Closed(step, 4), prepared, [2]) == 5, "exact dispatch budget");
            Throws<EntryCallLimitException>(() => Invoke(Closed(step, 3), prepared, [2]));
            // A whole-product join would try Later even after the division failed.
            Throws<DivideByZeroException>(() => Invoke(Closed(strict, 1), prepared, [1]));
            Throws<DivideByZeroException>(() => Invoke(bytes, prepared, [Array.Empty<byte>(), 0]));
            Throws<ArgumentOutOfRangeException>(() => Invoke(bytes, prepared, [new byte[65537], 0]));
            Check((int)Invoke(bytes, prepared, [new byte[65536], 1]) == 3, "maximum byte source");
            Check((int)Invoke(bytes, prepared, [new byte[] { 0, 128, 255 }, 1]) == 386, "unsigned byte promotion");
        }
    }

    private static void Snapshots()
    {
        var runner = Closed(Compile("""
            public record Row { lines tags; bytes payload; int n; }
            private Row Step(Row r, int b) {
                if (b == 0) { return r; }
                return Row(r.tags, r.payload, r.n + b);
            }
            public Row Run(lines tags, bytes data) {
                return FoldBytes(data, Row(tags, data, 1), Step);
            }
            """, record: true));
        string[] tags = ["🧪", "a\nb", ""];
        byte[] bytes = [5, 8, 0];
        foreach (bool prepared in new[] { false, true })
        {
            var result = (PublishedRecord)Invoke(runner, prepared, [tags, bytes]);
            var saved = (string[])result.Fields["tags"];
            var payload = (byte[])result.Fields["payload"];
            Check(saved.SequenceEqual(tags) && payload.SequenceEqual(bytes) && (int)result.Fields["n"] == 14,
                "record carry");
            saved[0] = "changed";
            payload[0] = 99;
            Check(tags[0] == "🧪" && bytes[0] == 5, "mutable snapshot escaped");
        }
    }

    private static void Trace()
    {
        var model = Compile("""
            private int Step(int x, int i) { return x + i; }
            public int Run() { return Fold(3, 4, Step); }
            """);
        var runner = Closed(model);
        var root = model.Analyze(Root);
        int slots = root.Plan.Steps.Length + 3 * root.Dependencies.Single().Plan.Steps.Length;
        CheckedWorkMeter Meter() => new(new(slots, 3, 0));
        var meter = Meter();
        var trace = new CheckedEntryTrace(32);
        Check((int)runner.RunRecorded(default, meter, trace) == 7 && meter.Used == new CheckedWork(slots, 3, 0),
            "step activation charges");
        Check(!trace.Truncated && trace.Events.Where(e => e.Method == "Ledger.Step" && e.Operation == "Add")
            .Select(e => (e.Iteration, e.Value)).SequenceEqual([(0, "4"), (1, "5"), (2, "7")]), "step observations");
        var prefix = new CheckedEntryTrace(3);
        Check((int)runner.RunRecorded(default, Meter(), prefix) == 7 && prefix.Truncated &&
            prefix.Events.SequenceEqual(trace.Events.Take(3)), "truncated trace affected value or visit order");
        Throws<CheckedWorkLimitException>(() => runner.RunChecked([], default, NoLoops, new(new(slots - 1, 3, 0))));
        Throws<CheckedWorkLimitException>(() => runner.RunChecked([], default, NoLoops, new(new(slots, 2, 0))));

        var app = new ApplicationLog();
        Check((int)runner.RunObserved([], app) == 7 && app.Events.Count(e =>
            e is { Method: "Ledger.Step", Operation: "Add", Phase: "settled" }) == 3, "prepared settlement log");
        var longRun = Closed(Compile("""
            private int Step(int x, int i) { return x + 1; }
            public int Run(int count) { return Fold(count, 0, Step); }
            """));
        var bounded = new ApplicationLog();
        Check((int)longRun.RunObserved([4097], bounded) == 4097 && bounded.Truncated &&
            bounded.Events.Count == 4096, "truncated application recording changed demand");
        var badSource = Closed(Compile("""
            private int Step(int x, int i) { return x + i; }
            public int Run() { return Attempt(Fold(-1, 1 / 0, Step)).error; }
            """), 0);
        var bounds = new CheckedEntryTrace(32);
        Check((int)badSource.RunRecorded(default, new(new(256, 0, 0)), bounds) == 3 &&
            bounds.Events.Single(e => e.Fault) is { Operation: "Fold.Ledger.Step", Value: "Bounds" } &&
            !bounds.Events.Any(e => e.Operation == "Div"), "bounds precedence or seed demand");
        var blocked = new ApplicationLog();
        Check((int)badSource.RunObserved([], blocked) == 3 &&
            blocked.Events.Single(e => e.Phase == "fault").Operation == "Fold.Ledger.Step" &&
            !blocked.Events.Any(e => e.Operation == "Div"), "prepared bounds attribution");

        var overflow = Closed(Compile("""
            private int Plus(int n) { return n + 1; }
            private int Step(int x, int i) { return Plus(x); }
            public int Run() { return Attempt(Fold(3, 2147483646, Step)).error; }
            """));
        var failure = new CheckedEntryTrace(32);
        Check((int)overflow.RunRecorded(default, new(new(256, 3, 0)), failure) == 1 &&
            failure.Events.Single(e => e.Fault) is { Method: "Ledger.Plus", Operation: "Add", Iteration: 1 },
            "failed helper attribution");
        Check((int)overflow.Run([]) == 1, "prepared state changed overflow");
    }

    private static void DeepCalls()
    {
        // Construct the chain directly so source nesting limits cannot mask
        // recursion in either runtime walk. The step still owns both arguments.
        static Activity Arg(int i) => new(i, Form.Argument, "Parameter", "int", [], [], [], Literal: i - 1);
        static Activity Call(int i, string name, params int[] inputs) =>
            new(i, Form.Apply, name, "int", [.. inputs], [], []);
        const int depth = 900;
        List<NamedPlan> plans = [
            new(Root, Plan.Create([Arg(1), Arg(2), Call(3, "Fold.Ledger.Step", 1, 2)], 3)),
            new("Ledger.Step", Plan.Create([Arg(1), Arg(2), Call(3, "call.Ledger.H0", 1)], 3))
        ];
        for (int i = 0; i < depth; i++)
            plans.Add(new("Ledger.H" + i, i + 1 == depth ? Plan.Create([Arg(1)], 1) :
                Plan.Create([Arg(1), Call(2, "call.Ledger.H" + (i + 1), 1)], 2)));
        var runner = Closed(new EntryPackage([.. plans], [Root]), depth + 1);
        foreach (bool prepared in new[] { false, true })
            Check((int)Invoke(runner, prepared, [1, 17]) == 17, "deep call or argument chain");
    }
}
