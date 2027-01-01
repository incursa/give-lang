// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using WorkerChecks;

internal static partial class Program
{
    // Both producers try for the last reservation. Even if one runs before
    // the other leaves the barrier, its job stays in the evaluator.
    private static void LastLane(LinkedEntry shelf, bool strict)
    {
        var scope = new EntryLanes(shelf, workers: 1, capacity: 0, strict);
        using var start = new Barrier(2);
        var holds = new[] { new Hold(), new Hold() };
        Task<int>? Offer(int i)
        {
            Check(start.SignalAndWait(Limit), "Missing producer");
            var status = scope.TrySubmit([i == 0 ? 1 : 7, 3], out var result, iterations: holds[i].Observe(scope));
            Check(status == (result == null ? Admission.Full : Admission.Assigned), "Last lane status");
            return result;
        }

        Task<int>? right = null;
        var peer = Task.Run(() => { right = Offer(1); });
        try
        {
            var left = Offer(0);
            Join(peer);
            Check((left == null) != (right == null), "Expected exactly one assignment");
            int winner = left == null ? 1 : 0;
            Join(holds[winner].Entered.Task);
            Check(scope.Counts == (1, 0), "Zero-capacity queue accepted work");
            holds[winner].Release();
            Check(Answer((left ?? right)!) == (winner == 0 ? 2794 : 6858) &&
                  holds[1 - winner].Opens == 0 && scope.Counts == (0, 0), "Wrong job executed");
        }
        finally
        {
            foreach (var hold in holds) hold.Release();
            Join(scope.DisposeAsync().AsTask());
            Join(Drain(peer));
        }
    }

    // Compete for the transition from queued to assigned, accepting either
    // linearization. The saturated cases separately force both sides.
    private static void Handoff(LinkedEntry shelf, bool strict)
    {
        var scope = new EntryLanes(shelf, workers: 1, capacity: 1, strict);
        try
        {
            for (int trial = 0; trial < 8; trial++)
            {
                var hold = new Hold();
                using var stop = new CancellationTokenSource();
                using var start = new Barrier(2);
                var first = Accept(scope, Admission.Assigned, 1, iterations: hold.Observe(scope));
                int opens = 0, closes = 0;
                var trace = new IterationOptions(observe: e =>
                {
                    if (e.Phase == IterationPhase.Open) Interlocked.Increment(ref opens);
                    if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closes);
                });
                Task? cancel = null;
                try
                {
                    Join(hold.Entered.Task);
                    var second = Accept(scope, Admission.Queued, 7, stop.Token, trace);
                    cancel = Task.Run(() =>
                    {
                        Check(start.SignalAndWait(Limit), "Missing handoff");
                        stop.Cancel();
                    });
                    Check(start.SignalAndWait(Limit), "Missing canceler");
                    hold.Release();
                    Join(cancel);
                    Check(Answer(first) == 2794, "Cancellation crossed between jobs");
                    try { Check(Answer(second) == 6858 && opens == 1, "Wrong handoff value"); }
                    catch (OperationCanceledException e) when (second.IsCanceled && e.CancellationToken == stop.Token) { }
                    Check(opens == closes && opens <= 1 && scope.Counts == (0, 0),
                          "Handoff leaked, repeated, or completed before cleanup");
                }
                finally
                {
                    hold.Release();
                    if (cancel != null) Join(Drain(cancel));
                }
            }
            Check(Answer(Accept(scope, Admission.Assigned, 7)) == 6858, "No lane after handoffs");
        }
        finally { Join(scope.DisposeAsync().AsTask()); }
    }

    private static void Shutdown(LinkedEntry shelf, int workers, bool strict)
    {
        var scope = new EntryLanes(shelf, workers, capacity: 1, strict);
        var holds = Enumerable.Range(0, workers).Select(_ => new Hold()).ToArray();
        try
        {
            var active = holds.Select(h => Accept(scope, Admission.Assigned, 1, iterations: h.Observe(scope))).ToArray();
            Join(Task.WhenAll(holds.Select(h => h.Entered.Task)));
            int events = 0;
            var queued = Accept(scope, Admission.Queued, 7,
                iterations: new IterationOptions(observe: _ => Interlocked.Increment(ref events)));
            var joined = scope.DisposeAsync().AsTask();
            var again = scope.DisposeAsync().AsTask();
            Check(queued.IsCanceled && scope.Counts == (workers, 0) &&
                  scope.TrySubmit([1, 3], out var ticket) == Admission.Closed && ticket == null,
                  "Shutdown left admission open");
            foreach (var hold in holds) hold.Resume.SetResult(0);
            Join(Task.WhenAll(holds.Select(h => h.Cleaning.Task)));
            Check(!joined.IsCompleted && !again.IsCompleted && active.All(t => !t.IsCompleted),
                  "Shutdown completed before cleanup");
            foreach (var hold in holds) hold.Finish.SetResult(0);
            Join(Task.WhenAll(joined, again));
            Check(active.All(t => t.IsCanceled) && events == 0 && scope.Counts == (0, 0) &&
                  scope.TrySubmit([1, 3], out _) == Admission.Closed, "Shutdown lost work or reopened");
        }
        finally
        {
            foreach (var hold in holds) hold.Release();
            Join(scope.DisposeAsync().AsTask());
        }
    }

    private static void Profile(LinkedEntry order, LinkedEntry shelf)
    {
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}");
        }

        static void Open(LinkedEntry entry, int workers = 1, int capacity = 1) =>
            Join(new EntryLanes(entry, workers, capacity).DisposeAsync().AsTask());

        Reject<ArgumentOutOfRangeException>(() => Open(shelf, 0));
        Reject<ArgumentOutOfRangeException>(() => Open(shelf, capacity: -1));
        Reject<InvalidDataException>(() => Open(order));
        Reject<InvalidDataException>(() => Open(order with
        {
            Entry = order.Entry with { Requirements = [] }, Bindings = order.Bindings.Clear()
        }));

        const string text = """
            namespace Factory;
            public int Gross(int net) { return net * 3; }
            public bool Positive(int n) { return n > 0; }
            """;
        var factory = new GivePackage([new SourceText(text, "Factory.gv")],
            entries: ["Factory.Gross", "Factory.Positive"]).Model.Link(["Factory.Gross", "Factory.Positive"], []);
        Reject<InvalidDataException>(() => Open(factory["Factory.Positive"]));
        var scope = new EntryLanes(factory["Factory.Gross"], 1, 0);
        try
        {
            Reject<ArgumentException>(() => scope.TrySubmit([1, 2], out _));
            Check(scope.TrySubmit([8], out var skipped, new CancellationToken(true)) == Admission.Canceled &&
                  skipped == null, "Pre-canceled work admitted");
            Check(scope.TrySubmit([8], out var task) == Admission.Assigned && Answer(task!) == 24,
                  "Unrelated entry failed");
        }
        finally { Join(scope.DisposeAsync().AsTask()); }
    }
}
