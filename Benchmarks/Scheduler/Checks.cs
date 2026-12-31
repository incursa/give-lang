using Monad.Computation;
using static Monad.Scheduler.Workloads;

namespace Monad.Scheduler;

internal static class Checks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    private static void Reject<T>(Action call) where T : Exception
    {
        try { call(); }
        catch (T) { return; }
        throw new InvalidDataException($"Missing {typeof(T).Name}.");
    }

    private static void Inspect(Report r, int count, int workers)
    {
        Require(r.Started == r.Completed + r.Failed + r.Stopped &&
            count == r.Started + r.Blocked + r.Skipped + r.Abandoned, "Accounting mismatch.");
        Require(r.Peak <= workers && r.Trace.Length == count, "Wrong peak or trace length.");
        var busy = new long[workers];
        foreach (var t in r.Trace.Where(t => t.Worker != null).OrderBy(t => t.StartNs))
        {
            int lane = t.Worker!.Value;
            Require(t.ReadyNs <= t.StartNs && t.StartNs <= t.EndNs && t.EndNs <= r.ElapsedNs &&
                t.StartNs >= busy[lane], "Non-monotonic or overlapping logical lane.");
            foreach (int d in t.Deps)
                Require(r.Trace[d - 1].State == "ok" && r.Trace[d - 1].EndNs <= t.ReadyNs,
                    $"Slot {t.Id} admitted before {d}.");
            busy[lane] = t.EndNs!.Value;
        }
        Require(r.Trace.Count(t => t.Worker != null) == r.Started, "Wrong trace admission count.");
    }

    public static void Run()
    {
        Require(Mix(Left, Long) == 2190678960 && Mix(Right, Long) == 728102442 &&
            DirectSkew() == 3617886483, "Checksum mismatch.");
        var pair = new CpuPlan(Pair);
        Reject<ArgumentException>(() => pair.Run(PairKernel(1)));
        Reject<ArgumentOutOfRangeException>(() => pair.Run(PairKernel(1), Seeds, workers: 0));
        Reject<ArgumentOutOfRangeException>(() => pair.Run(PairKernel(1), Seeds, grain: -1));
        Reject<ArgumentOutOfRangeException>(() => new CpuPlan(Pair, _ => -1));
        foreach (var effect in new[] { Effect.Read, Effect.Ordered })
            Reject<NotSupportedException>(() => new CpuPlan(Plan.Create([
                Apply(1, "host") with { Effect = effect, Resource = effect == Effect.Ordered ? "sink" : null }
            ], 1)));
        Reject<NotSupportedException>(() => new CpuPlan(Plan.Create([
            Apply(1, "condition"), Apply(2, "guarded") with { Guards = [1] }
        ], 1)));
        Reject<NotSupportedException>(() => new CpuPlan(Plan.Create([
            Apply(1, "condition"), Apply(2, "choice", 1, 1, 1) with { Form = Form.Select }
        ], 2)));

        foreach (int workers in new[] { 1, 2 })
        {
            var run = new CpuPlan(Skew, Cost).Run(SkewKernel, Seeds, workers, Grain, trace: true);
            Inspect(run, 10, workers);
            Require(run.Success && run.Value == 3617886483 && run.Skipped == 1, "Skew or unreachable work.");
            var inline = pair.Run(PairKernel(1), Seeds, workers, grain: 2);
            Require(inline.Success && inline.Value == 2963372350 && inline.Peak == 1 && inline.Queued == 0,
                "Below-grain execution queued work.");
        }

        // A nested call reuses the enclosing lane, even on a pool worker.
        var nested = pair.Run((a, values, _) =>
        {
            if (a.Name == "add") return values[0] + values[1];
            var child = pair.Run(PairKernel(0), Seeds);
            Require(child.Success && child.Queued == 0 && child.Peak == 1, "Nested oversubscription.");
            return child.Value;
        }, Seeds);
        Require(nested.Success && nested.Value == 2222222220, "Nested result mismatch.");

        FailureAndStop();
        Generated();
    }

    private static void FailureAndStop()
    {
        var plan = new CpuPlan(Plan.Create([
            Apply(1, "first"), Apply(2, "second"), Apply(3, "dependent", 1, 1),
            Apply(4, "after") with { After = [2] }, Apply(5, "unrelated"),
            Apply(6, "join", 3, 4, 5)
        ], 6));
        var r = plan.Run((a, _, _) => a.Id switch
        {
            1 => throw new InvalidOperationException("left"),
            2 => throw new OperationCanceledException(new CancellationToken(true)),
            5 => 1,
            _ => throw new Exception("Blocked work ran.")
        }, trace: true);
        Inspect(r, 6, 2);
        Require(!r.Canceled && !r.Success && r.Blocked == 3 && r.Completed == 1 &&
            r.Errors.Select(f => f.Id).SequenceEqual([1, 2]), "Suppressed an error or an independent node.");

        using var stop = new CancellationTokenSource();
        var pair = new CpuPlan(Pair);
        using var both = new CountdownEvent(2);
        int drained = 0;
        var canceled = pair.Run((a, _, token) =>
        {
            both.Signal();
            // Stall watchdog only. Both bodies must enter before either can exit.
            if (!both.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("No second lane.");
            try
            {
                stop.Cancel();
                if (a.Id == 3) token.ThrowIfCancellationRequested();
                throw new IOException("late fault");
            }
            finally { Interlocked.Increment(ref drained); }
        }, Seeds, token: stop.Token, trace: true);
        Inspect(canceled, 5, 2);
        Require(drained == 2 && canceled.Canceled && canceled.Stopped == 1 && canceled.Peak == 2 &&
            canceled.Failed == 1 && canceled.Errors[0].Id == 4 && canceled.Queued == 1,
            "Did not join cancellation, cleanup and a concurrent fault.");
        var prior = pair.Run(PairKernel(0), Seeds, token: stop.Token, trace: true);
        Inspect(prior, 5, 2);
        Require(prior.Canceled && prior.Started == 0 && prior.Abandoned == 5, "Started after cancellation.");
    }

    // Compare with a direct topological evaluation that never uses the executor.
    private static void Generated()
    {
        var random = new Random(711);
        for (int trial = 0; trial < 64; trial++)
        {
            var nodes = new List<Activity>();
            var expected = new long[257];
            for (int id = 1; id < 256; id++)
            {
                int[] inputs = id <= 8 ? [] :
                    [random.Next(1, id), random.Next(1, id), random.Next(1, id)];
                var node = Apply(id, "mix", inputs) with { After = id <= 8 ? [] : [random.Next(1, id)] };
                nodes.Add(node);
                long value = id;
                foreach (int dep in inputs) value = unchecked(value * 31 + expected[dep]);
                expected[id] = value;
            }
            nodes.Add(Apply(256, "result", 255, 255) with { After = [.. Enumerable.Range(1, 255)] });
            var cpu = new CpuPlan(Plan.Create([.. nodes], 256));
            var seen = new int[257];
            var run = cpu.Run((a, values, _) =>
            {
                Require(Interlocked.Increment(ref seen[a.Id]) == 1, "Duplicate call.");
                long value = a.Id;
                foreach (long input in values) value = unchecked(value * 31 + input);
                if (a.Id < 256) Require(value == expected[a.Id], "Wrong input order or visibility.");
                return value;
            }, workers: 2, trace: true);
            Inspect(run, 256, 2);
            Require(run.Success && run.Completed == 256 &&
                run.Value == unchecked((256 * 31L + expected[255]) * 31 + expected[255]), "Wrong DAG result.");
        }
    }
}
