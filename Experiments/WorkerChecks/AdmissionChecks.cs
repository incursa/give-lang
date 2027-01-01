// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using WorkerChecks;

internal static partial class Program
{
    private static Task<int> Accept(EntryLanes scope, Admission expected, int first,
        CancellationToken token = default, IterationOptions? iterations = null)
    {
        var status = scope.TrySubmit([first, 3], out var result, token, iterations);
        Check(status == expected && result != null, $"Expected {expected}, got {status}");
        return result!;
    }

    // Observe two cuts of one real Give loop. A Visit holds an active job.
    // A Close after cancellation holds its cleanup, before the next assignment.
    private sealed class Hold
    {
        internal readonly TaskCompletionSource<object> Entered = Gate(), Resume = Gate(),
            Cleaning = Gate(), Finish = Gate();
        internal int Thread;
        internal int Opens;

        internal IterationOptions Observe(EntryLanes scope) => new(64, e =>
        {
            if (e.Phase == IterationPhase.Open) Interlocked.Increment(ref Opens);
            if (e.Phase == IterationPhase.Visit && e.Visits == 2)
            {
                Thread = Environment.CurrentManagedThreadId;
                // Neither the spare-helper mechanism nor a recursive submit
                // may introduce another lane from inside this one.
                var ids = CollectionExecution.Map<int, int>([0, 1], _ => Environment.CurrentManagedThreadId, 2);
                Check(ids.All(id => id == Thread), "Nested map dispatched a helper");
                Check(scope.TrySubmit([1, 3], out var task) == Admission.Nested && task == null,
                      "Nested work admitted");
                Entered.SetResult(0);
                Join(Resume.Task);
            }
            if (e.Phase == IterationPhase.Close)
            {
                Cleaning.SetResult(0);
                Join(Finish.Task);
            }
        });

        internal void Release()
        {
            Resume.TrySetResult(0);
            Finish.TrySetResult(0);
        }
    }

    // The coordinator never occupies a lane. All ordering comes from the
    // gates and the admission lock. The time bound only diagnoses a hang.
    private static void Join(Task task) => task.WaitAsync(Limit).GetAwaiter().GetResult();
    private static int Answer(Task<int> task) => task.WaitAsync(Limit).GetAwaiter().GetResult();

    private static string Saturate(LinkedEntry shelf, int workers, bool strict)
    {
        using var active = new CancellationTokenSource();
        using var queued = new CancellationTokenSource();
        using var outer = CpuExecution.Limit(2);
        var scope = new EntryLanes(shelf, workers, capacity: 2, strict);
        var holds = Enumerable.Range(0, workers).Select(_ => new Hold()).ToArray();
        int unexpected = 0;
        var unused = new IterationOptions(observe: _ => Interlocked.Increment(ref unexpected));
        try
        {
            var running = holds.Select((hold, i) => Accept(scope, Admission.Assigned,
                i == 0 ? 1 : 7, i == 0 ? active.Token : default, hold.Observe(scope))).ToArray();
            Join(Task.WhenAll(holds.Select(h => h.Entered.Task)));
            int peak = holds.Select(h => h.Thread).Distinct().Count();
            Check(peak == workers && holds.All(h => h.Opens == 1) && scope.Counts == (workers, 0),
                  "Wrong active lane count");

            var promotions = new ConcurrentQueue<int>();
            IterationOptions Record(int bin) => new(64, e =>
            {
                if (e.Phase == IterationPhase.Open) promotions.Enqueue(bin);
            });
            // Withdraw the head with one worker and the tail with two.
            Task<int> QueueFault() => Accept(scope, Admission.Queued, 11, iterations: Record(11));
            var fault = workers == 2 ? QueueFault() : null;

            // A second producer returns from submission while all lanes are held.
            var producer = Task.Run(() =>
            {
                var ticket = Accept(scope, Admission.Queued, 7, queued.Token, unused);
                return (Ticket: ticket, Thread: Environment.CurrentManagedThreadId);
            }).WaitAsync(Limit).GetAwaiter().GetResult();
            Check(producer.Thread != Environment.CurrentManagedThreadId, "No peer producer");
            fault ??= QueueFault();
            var full = scope.TrySubmit([1, 3], out var refused, iterations: unused);
            var saturated = scope.Counts;
            Check(full == Admission.Full && refused == null && saturated == (workers, 2), "Queue bound");

            // Cancellation notifications run newest first. Submit while the token
            // is canceled but before the queue's own withdrawal callback runs.
            int[] bins = [7, 3];
            Task<int>? replacement = null;
            bool replaced = false;
            using var submit = queued.Token.Register(() =>
            {
                replaced = scope.TrySubmit(bins, out replacement, iterations: Record(7)) == Admission.Queued &&
                    producer.Ticket.IsCanceled && scope.Counts == saturated;
            });
            queued.Cancel();
            Join(Canceled(producer.Ticket, queued.Token));
            Check(replaced, "A withdrawn job blocked admission during cancellation");
            bins[0] = 12; // A borrowed producer buffer must not reach a later call.

            active.Cancel();
            holds[0].Resume.SetResult(0);
            Join(holds[0].Cleaning.Task);
            Check(!running[0].IsCompleted && !fault.IsCompleted && !replacement!.IsCompleted &&
                  scope.Counts == saturated && promotions.IsEmpty &&
                  scope.TrySubmit([7, 3], out _, iterations: unused) == Admission.Full,
                  "Active cancellation released a lane before Close finished");
            holds[0].Finish.SetResult(0);
            Join(Canceled(running[0], active.Token));
            try { Answer(fault); throw new InvalidOperationException("Bin 12 should overflow"); }
            catch (OverflowException) { }
            Check(Answer(replacement!) == 6858, "Later input changed or peer fault escaped");
            Check(promotions.SequenceEqual([11, 7]), "Lost FIFO order on the one available lane");
            if (workers == 2)
            {
                holds[1].Release();
                Check(Answer(running[1]) == 6858, "Independent lane lost");
            }
            var limited = Accept(scope, Admission.Assigned, 1, iterations: new IterationOptions(1));
            try { Answer(limited); throw new InvalidOperationException("Missed loop quota"); }
            catch (IterationLimitException e) when (e.Limit == 1) { }
            Check(scope.Counts == (0, 0) && Answer(Accept(scope, Admission.Assigned, 1)) == 2794,
                  "No progress after cancellation and fault");
            Check(unexpected == 0 && scope.Counts == (0, 0), "Rejected or withdrawn job executed");
            return $"scope: {peak} active, {saturated.Waiting} queued, next {full}, " +
                   $"unexpected visits {unexpected}, FIFO [Overflow,6858], quota then 2794";
        }
        finally
        {
            foreach (var hold in holds) hold.Release();
            Join(scope.DisposeAsync().AsTask());
        }
    }

    // A sibling can publish while another lane is still closing. The caller's
    // stop wins only if requested before the failing lane publishes its fault.
    private static void FailureAtClose(LinkedEntry shelf, bool strict, bool stopFirst)
    {
        using var stop = new CancellationTokenSource();
        var scope = new EntryLanes(shelf, workers: 2, capacity: 0, strict);
        var hold = new Hold();
        var error = new IOException("shelf cleanup");
        try
        {
            var closing = Accept(scope, Admission.Assigned, 1, stop.Token, hold.Observe(scope));
            Join(hold.Entered.Task);
            hold.Resume.SetResult(0);
            Join(hold.Cleaning.Task);
            var peer = Accept(scope, Admission.Assigned, 7);
            Check(Answer(peer) == 6858 && !closing.IsCompleted && scope.Counts == (1, 0),
                "Peer blocked on independent cleanup");
            if (stopFirst) stop.Cancel();
            hold.Finish.SetException(error);
            if (stopFirst) Join(Canceled(closing, stop.Token));
            else
            {
                try { Answer(closing); throw new InvalidOperationException("Lost cleanup fault"); }
                catch (IOException e) when (e == error) { }
                stop.Cancel();
                Check(closing.IsFaulted, "Late cancellation replaced a published failure");
            }
            Check(Answer(peer) == 6858 && scope.Counts == (0, 0), "Peer result or lane lost");
        }
        finally
        {
            hold.Release();
            Join(scope.DisposeAsync().AsTask());
        }
    }

    private static void AdmissionChecks(LinkedEntry order, LinkedEntry shelf)
    {
        Profile(order, shelf);
        foreach (bool strict in new[] { true, false })
        {
            Console.WriteLine(strict ? "Host admission, checked" : "Host admission, prepared");
            foreach (int workers in new[] { 1, 2 })
            {
                Join(Reads(order, strict, 2, 2, work: () => Saturate(shelf, workers, strict)));
                Shutdown(shelf, workers, strict);
            }
            FailureAtClose(shelf, strict, stopFirst: true);
            FailureAtClose(shelf, strict, stopFirst: false);
            Console.WriteLine("  Peer completed during cleanup, caller stop before fault, late stop kept fault");
            LastLane(shelf, strict);
            Handoff(shelf, strict);
            Console.WriteLine("  One reservation for two producers, 8 handoff races, shutdown drained both sizes");
        }
        Console.WriteLine("PASS bounded admission");
    }
}
