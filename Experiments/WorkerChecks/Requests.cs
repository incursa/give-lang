// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Program
{
    private static TaskCompletionSource<object> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task<object> Run(AsyncEntryRunner runner, bool strict, int input,
        CancellationToken token = default, AsyncEntryLog? log = null) =>
        strict ? runner.RunCheckedAsync([input], token, log: log) : runner.RunAsync([input], token, log: log);

    private static async Task Observe(AsyncEntryLog log, int occurrence, string phase)
    {
        var view = log.Read();
        while (!view.Events.Any(e => e.Occurrence == occurrence && e.Phase == phase))
        {
            Check(!view.Finished && !view.Truncated, $"Missing #{occurrence} {phase}");
            await log.WaitForChangeAsync(view.Events.Count).WaitAsync(Limit);
            view = log.Read();
        }
    }

    // Always release outstanding callbacks on a failed assertion. The expected
    // terminal outcome is checked separately on the normal path.
    private static async Task Drain(Task task)
    {
        await task.WaitAsync(Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Check(task.IsCompleted, "Request failed to drain");
    }

    private static async Task Canceled(Task task, CancellationToken token)
    {
        try { await task.WaitAsync(Limit); }
        catch (OperationCanceledException e) when (task.IsCanceled && e.CancellationToken == token) { return; }
        throw new InvalidOperationException("Missing caller cancellation");
    }

    private static async Task Reads(LinkedEntry entry, bool strict, int number, int capacity,
        bool serial = false, bool fail = false, Func<string>? work = null)
    {
        int[] bins = number == 1 ? [8] : [number, 8];
        var expected = number == 1 ? 762 : 2032;
        var replies = bins.Select(_ => Gate()).ToArray();
        var faults = bins.Select(bin => new IOException($"bin {bin}")).ToArray();
        var calls = new ConcurrentQueue<int>();
        var log = new AsyncEntryLog();
        int caller = Environment.CurrentManagedThreadId;
        int starts = 0;
        var runner = new AsyncEntryRunner(entry, (_, args, _) =>
        {
            int i = Interlocked.Increment(ref starts) - 1;
            calls.Enqueue((int)args.Single());
            if (i == 0) Check(Environment.CurrentManagedThreadId == caller, "Provider missed caller");
            return replies[i].Task;
        }, maxPending: capacity);

        var request = Run(runner, strict, number, log: log);
        try
        {
            int initial = log.Read().Events.Count(e => e.Phase == "pending");
            Check(initial == Math.Min(serial ? 1 : capacity, bins.Length) && calls.Count == initial &&
                  !request.IsCompleted, "Initial read demand");
            // Submit independent work on the initiating thread before any await or release.
            string? totals = work?.Invoke();
            Check(!request.IsCompleted && replies.All(g => !g.Task.IsCompleted) && calls.Count == initial,
                  "Reads did not remain suspended throughout independent work");
            if (totals != null) Console.WriteLine($"  {initial} pending reads during {totals}");

            for (int turn = 0; turn < replies.Length; turn++)
            {
                int i = initial == 2 ? 1 - turn : turn;
                await Observe(log, i + 1, "pending");
                Check(!request.IsCompleted, "Returned with an outstanding supplier");
                if (fail) replies[i].SetException(faults[i]);
                else replies[i].SetResult(bins.Length == 2 && i == 0 ? 5 : 3);
                await Observe(log, i + 1, fail ? "failed" : "settled");
            }

            string outcome;
            try
            {
                var answer = await request.WaitAsync(Limit);
                Check(!fail && (int)answer == expected, "Wrong order total");
                outcome = answer.ToString()!;
            }
            catch (IOException error) when (fail && error == faults[0]) { outcome = error.Message + " failed"; }

            var view = log.Read();
            var order = view.Events.Where(e => e.Occurrence > 0 && e.Phase is "settled" or "failed")
                .Select(e => e.Occurrence).ToArray();
            int outstanding = 0, peak = 0;
            foreach (var e in view.Events.Where(e => e.Occurrence > 0))
            {
                if (e.Phase == "admitted") peak = Math.Max(peak, ++outstanding);
                if (e.Phase is "settled" or "failed") outstanding--;
                Check(outstanding >= 0 && outstanding <= capacity, "Pending limit crossed");
            }
            Check(view.Finished && !view.Truncated && calls.SequenceEqual(bins) &&
                  peak == initial && outstanding == 0 &&
                  order.SequenceEqual(initial == 2 ? [2, 1] : Enumerable.Range(1, bins.Length)),
                  "Freshness, admission or settlement order");
            Console.WriteLine($"  {(serial ? "serial" : "ordinary")} bin {number}, cap {capacity}: " +
                $"suppliers [{string.Join(",", calls)}], peak pending {peak}, " +
                $"settled occurrences [{string.Join(",", order)}] -> {outcome}");
        }
        finally
        {
            foreach (var gate in replies) gate.TrySetCanceled();
            await Drain(request);
        }
    }

    // A request can fill its own single slot while a peer on the very same
    // runner is full. Cancel only the first, keeping its callback suspended.
    private static async Task IndependentRequests(LinkedEntry order, bool strict)
    {
        using var stop = new CancellationTokenSource();
        var held = Gate();
        var peer = Gate();
        var calls = new ConcurrentQueue<int>();
        CancellationToken active = default;
        var runner = new AsyncEntryRunner(order, (_, args, token) =>
        {
            int bin = (int)args.Single();
            calls.Enqueue(bin);
            if (bin == 2)
            {
                active = token;
                return held.Task;
            }
            return bin == 4 ? peer.Task : Task.FromResult<object>(3);
        }, maxPending: 1);
        var log = new AsyncEntryLog();
        var first = Run(runner, strict, 2, stop.Token, log);
        var second = Run(runner, strict, 4);
        try
        {
            Check(calls.SequenceEqual([2, 4]) && !first.IsCompleted && !second.IsCompleted,
                  "Expected one pending read per request");
            stop.Cancel();
            Check(active.IsCancellationRequested, "Supplier missed cancellation");
            peer.SetResult(7);
            Check((int)await second.WaitAsync(Limit) == 2540 && !first.IsCompleted,
                  "Canceled request interfered with its peer or missed drain");
            held.SetResult(5);
            await Canceled(first, stop.Token);
            Check(calls.SequenceEqual([2, 4, 8]) && log.Read().Finished &&
                  log.Read().Events.Count(e => e.Phase == "admitted") == 1,
                  "Canceled order started its second quote");
            Console.WriteLine($"  cap 1 each: suppliers [{string.Join(",", calls)}], peer finished before canceled read drained");
        }
        finally
        {
            held.TrySetResult(5);
            peer.TrySetResult(7);
            await Drain(Task.WhenAll(first, second));
        }
    }

    private static async Task Receiver(EntryPackage package, bool strict, bool cancelQueued)
    {
        const string name = "Printer.Issue";
        var domain = new EffectDomain();
        var queue = domain.Scope("paper");
        var grant = new HostBinding(new("host.Printer.Print", ["int"], "int", Effect.Ordered, "paper"), "paper");
        var started = new ConcurrentQueue<int>();
        var reply = Gate();
        var cleaning = Gate();
        var release = Gate();
        CancellationToken active = default;
        int inside = 0;
        async Task<object> Print(HostBinding _, object[] args, CancellationToken token)
        {
            int ticket = (int)args.Single();
            Check(Interlocked.Increment(ref inside) == 1, "Overlapping printer callbacks");
            started.Enqueue(ticket);
            try
            {
                if (ticket != 1) return ticket + 100;
                active = token;
                try { return await reply.Task; }
                finally
                {
                    cleaning.SetResult(0);
                    await release.Task;
                }
            }
            finally { Interlocked.Decrement(ref inside); }
        }

        // Even distinct links have to coordinate access to the same physical receiver.
        AsyncEntryRunner Link() => new(package.Link([name], [grant])[name], Print, domain, maxPending: 1);
        var printer = Link();
        var other = Link();
        using var stop = new CancellationTokenSource();
        var first = Run(printer, strict, 1, cancelQueued ? default : stop.Token);
        var second = Run(other, strict, 2, cancelQueued ? stop.Token : default);
        try
        {
            Check(started.SequenceEqual([1]) && queue.Waiting == 1, "Missing printer waiter");
            stop.Cancel();
            if (cancelQueued) await Canceled(second, stop.Token);
            reply.SetResult(101);
            await cleaning.Task.WaitAsync(Limit);
            Check(!first.IsCompleted && active.IsCancellationRequested == !cancelQueued &&
                  started.SequenceEqual([1]) && queue.Waiting == (cancelQueued ? 0 : 1),
                  "Lost receiver before cleanup");
            release.SetResult(0);
            if (cancelQueued) Check((int)await first.WaitAsync(Limit) == 101, "First ticket lost");
            else
            {
                await Canceled(first, stop.Token);
                Check((int)await second.WaitAsync(Limit) == 102, "Second ticket lost");
            }
            Check((int)await Run(printer, strict, 3).WaitAsync(Limit) == 103 &&
                  started.SequenceEqual(cancelQueued ? [1, 3] : [1, 2, 3]) && queue.Waiting == 0 && inside == 0,
                  "Printer did not recover");
            Console.WriteLine($"  cancel {(cancelQueued ? "queued" : "active")} print: " +
                $"started [{string.Join(",", started)}], waiting {queue.Waiting}, active {inside}");
        }
        finally
        {
            reply.TrySetResult(101);
            release.TrySetResult(0);
            await Drain(Task.WhenAll(first, second));
        }
    }
}
