using System.Collections.Immutable;
using Monad.Computation;
using Monad.Scheduler;

namespace SchedulerChecks;

internal static class Cases
{
    private static Activity Work(int id, ImmutableArray<int> inputs, ImmutableArray<int> after = default) =>
        new(id, Form.Apply, $"work{id}", "int", inputs, [], after.IsDefault ? [] : after);

    private static void Require(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException(scenario);
    }

    internal static object Matched()
    {
        var plan = Plan.Create([Work(1, []), Work(2, []), Work(3, [1, 2])], 3);
        var evidence = new List<object>();
        foreach (var (left, right) in new[] { (0, 0), (1, 1), (2, 2), (32, 32), (257, 257),
                     (8_000_000, 8_000_000), (1, 8_000_000), (8_000_000, 1) })
        {
            int[] rounds = [0, left, right, 0];
            uint[] seeds = [0, 123456789, 987654321];
            uint[] expected = [0, XorShift.Expected(seeds[1], left), XorShift.Expected(seeds[2], right)];
            uint sum = unchecked(expected[1] + expected[2]);
            if (left == 8_000_000 && left == right) Require(sum == 2918781402u, "long pair anchor");
            var cpu = new CpuPlan(plan, a => rounds[a.Id]);
            foreach (int workers in new[] { 1, 2 })
            {
                long Run(Activity a, ReadOnlySpan<long> args, CancellationToken token)
                {
                    if (a.Id == 3)
                    {
                        Require(args.Length == 2 && args[0] == expected[1] && args[1] == expected[2], "pair operands");
                        return unchecked((uint)(args[0] + args[1]));
                    }
                    return XorShift.Run(seeds[a.Id], rounds[a.Id]);
                }
                var report = cpu.Run(Run, workers: workers);
                Require(report.Success && report.Value == sum && report.Completed == 3 && report.Trace.Length == 0,
                    $"pair {left}/{right} workers={workers}");
                evidence.Add(new { left, right, workers, expected = sum, actual = report.Value, report.Started,
                    report.Completed, report.Skipped, report.Peak, report.Queued });
            }
        }
        return evidence;
    }

    internal static object Skew(string path)
    {
        var plan = PlanDocument.Read(File.ReadAllBytes(path)).Single().Plan;
        // Evaluate the intended fork independently of the supplied graph's edges.
        uint left = XorShift.Expected(123456789, 8_000_000);
        uint right = XorShift.Expected(987654321, 500_000);
        uint sum = unchecked(XorShift.Expected(right, 3_000_000) + XorShift.Expected(right, 1_000_000));
        uint expected = unchecked(left + XorShift.Expected(sum, 250_000));
        static int Cost(Activity a) => a.Name switch
        {
            "long" => 8_000_000, "short" => 500_000, "medium" => 3_000_000,
            "small" => 1_000_000, "tail" => 250_000, "add" => 0,
            _ => throw new InvalidOperationException($"Unexpected skew work: {a.Name}")
        };
        var cpu = new CpuPlan(plan, a => Cost(a));
        var rows = new List<object>();
        foreach (int workers in new[] { 1, 2 })
        {
            int settled = 0;
            long Invoke(Activity a, ReadOnlySpan<long> args, CancellationToken token)
            {
                if (a.Name == "add") return unchecked((uint)(args[0] + args[1]));
                if (a.Name == "tail") Require(Volatile.Read(ref settled) == 1, "skew permission");
                uint value = XorShift.Run((uint)args[0], Cost(a));
                if (a.Name == "long") Volatile.Write(ref settled, 1);
                return value;
            }
            var r = cpu.Run(Invoke, [123456789, 987654321], workers, grain: 50_000, trace: true);
            Require(r.Success && r.Value == expected && r.Completed == 9 && r.Skipped == 1 &&
                r.Trace.Single(t => t.Name == "tail").Deps.Contains(r.Trace.Single(t => t.Name == "long").Id),
                $"skew {workers}");
            rows.Add(new { workers, expected, actual = r.Value, r.Started, r.Completed, r.Skipped, r.Queued, r.Peak });
        }
        return rows;
    }

    internal static Stats Graphs()
    {
        var stats = new Stats();
        void Exercise(string name, Plan plan, long[] args, params int[][] failures)
        {
            var cpu = new CpuPlan(plan, a => a.Id % 3 == 0 ? long.MaxValue : 1);
            foreach (var faults in failures.Prepend([]))
            foreach (var (workers, grain) in new[] { (1, 0L), (2, 1L), (2, long.MaxValue) })
                new Oracle(plan, args, faults).Check(name, cpu, workers, grain, stats);
        }

        // A permission edge can block an otherwise ready operation. Edges
        // repeated as operands must stay repeated in the callback's value list.
        var gate = Plan.Create([
            new(1, Form.Argument, "x", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "y", "int", [], [], [], Literal: -17),
            Work(3, [1]), Work(4, [2]), Work(5, [2, 2], [3]), Work(6, [3, 5], [3, 4]),
            Work(7, [4]), Work(8, [6], [7]), Work(9, [8])
        ], 8);
        Exercise("gate", gate, [long.MinValue], [3], [4], [3, 4], [5, 6, 7], [9]);
        var fan = Enumerable.Range(1, 255).Select(i => Work(i, [])).ToArray();
        Exercise("fan", Plan.Create([..fan, Work(256, [..Enumerable.Range(1, 255), 1], [1])], 256),
            [], [1, 128, 255]);
        Exercise("chain", Plan.Create([..Enumerable.Range(1, 256).Select(i => Work(i, i == 1 ? [] : [i - 1]))], 256),
            [], [1], [128, 255]);
        var random = new Random(170019);
        for (int test = 0; test < 32; test++)
        {
            var nodes = new List<Activity>();
            for (int id = 1; id <= 64; id++)
            {
                int[] Edges() => id == 1 ? [] :
                    [.. Enumerable.Range(0, random.Next(5)).Select(_ => random.Next(1, id))];
                nodes.Add(Work(id, [.. Edges()], [.. Edges().Distinct()]));
            }
            Exercise($"generated-{test}", Plan.Create([.. nodes], 64), [], [1, 7, 13, 27, 48], [64]);
        }
        return stats;
    }

    internal static object Cancellation()
    {
        var cpu = new CpuPlan(Plan.Create([Work(1, []), Work(2, [], [1]), Work(3, [])], 2));
        var evidence = new List<object>();
        foreach (int workers in new[] { 1, 2 })
        foreach (string mode in new[] { "before", "cooperate", "lateSuccess", "lateFault", "foreign", "unrequested" })
        {
            using var source = new CancellationTokenSource();
            if (mode == "before") source.Cancel();
            int calls = 0;
            long Cancel(Activity a, ReadOnlySpan<long> inputs, CancellationToken token)
            {
                calls++;
                Require(a.Id == 1 && token == source.Token, "wrong cancellation admission or token");
                if (mode != "unrequested") source.Cancel();
                if (mode == "foreign") throw new OperationCanceledException(new CancellationToken(true));
                if (mode == "lateFault") throw new Oracle.Fault(1);
                if (mode == "lateSuccess") return 42;
                throw new OperationCanceledException(token);
            }
            var r = cpu.Run(Cancel, workers: workers, token: source.Token, trace: true);
            bool fault = mode is "lateFault" or "foreign" or "unrequested";
            Require(!r.Success && r.Canceled == source.IsCancellationRequested && calls == (mode == "before" ? 0 : 1)
                && r.Started == calls && r.Stopped == (mode == "cooperate" ? 1 : 0)
                && r.Completed == (mode == "lateSuccess" ? 1 : 0) && r.Failed == (fault ? 1 : 0)
                && r.Blocked == (fault ? 1 : 0) && r.Skipped == 1 && r.Abandoned == 2 - r.Started - r.Blocked,
                $"cancellation {mode}");
            if (fault) Require(r.Errors[0].Id == 1 && (mode == "lateFault" ? r.Errors[0].Error is Oracle.Fault :
                r.Errors[0].Error is OperationCanceledException), "fault identity");
            evidence.Add(new { mode, workers, calls, r.Canceled, r.Completed, r.Failed, r.Stopped, r.Blocked,
                r.Skipped, r.Abandoned });
        }
        return evidence;
    }

    internal static object Drain()
    {
        // Both callbacks must be active before cancellation. Force one to
        // acknowledge the token and the other to fault after observing it.
        var cpu = new CpuPlan(Plan.Create([Work(1, []), Work(2, []), Work(3, [1, 2])], 3));
        using var source = new CancellationTokenSource();
        using var gate = new Barrier(2);
        int finished = 0;
        long Run(Activity a, ReadOnlySpan<long> inputs, CancellationToken token)
        {
            try
            {
                if (a.Id == 3 || !gate.SignalAndWait(TimeSpan.FromSeconds(15)))
                    throw new InvalidOperationException("Two-worker rendezvous failed");
                if (a.Id == 1)
                {
                    source.Cancel();
                    token.ThrowIfCancellationRequested();
                }
                if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("Cancellation did not arrive");
                throw new Oracle.Fault(a.Id);
            }
            finally { Interlocked.Increment(ref finished); }
        }
        var r = cpu.Run(Run, workers: 2, token: source.Token);
        Require(finished == 2 && r.Canceled && !r.Success && r.Started == 2 && r.Stopped == 1 && r.Peak == 2
            && r.Errors is [{ Id: 2, Error: Oracle.Fault }] && r.Blocked == 1, "in-flight cancellation drain");
        return new { finished, r.Canceled, r.Started, r.Completed, r.Failed, r.Blocked, r.Stopped, r.Peak, r.Queued };
    }

    internal static string[] Negatives()
    {
        var passed = new List<string>();
        void Reject<T>(string test, Action action) where T : Exception
        {
            try { action(); }
            catch (T) { passed.Add(test); return; }
            throw new InvalidOperationException($"Accepted {test}");
        }
        var p = Work(1, []);
        foreach (var unsupported in new[]
        {
            Work(2, [1]) with { Effect = Effect.Read },
            Work(2, [1]) with { Effect = Effect.Ordered, Resource = "console" },
            Work(2, [1]) with { Guards = [-1] },
            Work(2, [1,1,1]) with { Form = Form.Select }
        })
        {
            var plan = Plan.Create([p, unsupported], 1);
            Reject<NotSupportedException>($"unsupported {unsupported.Effect}/{unsupported.Form}", () => new CpuPlan(plan));
        }
        Reject<InvalidDataException>("cycle", () => Plan.Create([Work(1, [1])], 1));
        Reject<InvalidDataException>("repeated After", () => Plan.Create([p, Work(2, [], [1,1])], 2));
        Reject<InvalidDataException>("slot zero", () => Plan.Create([Work(1, [0])], 1));
        var one = Plan.Create([p], 1);
        Reject<ArgumentException>("negative cost", () => new CpuPlan(one, _ => -1));
        var cpu = new CpuPlan(one);
        int admissions = 0;
        long Callback(Activity a, ReadOnlySpan<long> values, CancellationToken token) => ++admissions;
        Reject<ArgumentException>("worker zero", () => cpu.Run(Callback, workers: 0));
        Reject<ArgumentException>("worker 257", () => cpu.Run(Callback, workers: 257));
        Reject<ArgumentException>("negative grain", () => cpu.Run(Callback, grain: -1));
        Reject<ArgumentException>("extra argument", () => cpu.Run(Callback, [1]));
        var argument = new Activity(1, Form.Argument, "x", "int", [], [], [], Literal: 0);
        var withArgument = new CpuPlan(Plan.Create([argument, Work(2, [1])], 2));
        Reject<ArgumentException>("missing argument", () => withArgument.Run(Callback));
        Require(admissions == 0, "admitted invalid execution");
        return [.. passed];
    }
}
