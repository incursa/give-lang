// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;
using static Monad.Runtime.CollectionExecution;

internal static class Program
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Main()
    {
        Arguments();
        ConcurrentCalls();
        using (CpuExecution.Limit(4))
        {
            Order();
            Nested();
        }
        using (CpuExecution.Limit(2))
        {
            Saturated();
            DoubleFault();
            FaultDuringCancellation();
            Drain(cancel: false);
            Drain(cancel: true);
            Order(); // Detect lost permits or a leaked nesting marker after exceptions.
        }
        Console.WriteLine("PASS collection map: stable order, dynamic claims, caller, shared budget, nesting, faults, cancellation and drain");
    }

    private static void Arguments()
    {
        Throws<ArgumentNullException>(() => Map<int, int>(null!, x => x, 1));
        Throws<ArgumentNullException>(() => Map<int, int>([], null!, 1));
        foreach (int workers in new[] { 0, -1, 257 })
            Throws<ArgumentOutOfRangeException>(() => Map<int, int>([], x => x, workers));
        Require(Map<int, int>([], x => x, 256).Length == 0, "Empty input");
        using var cancel = new CancellationTokenSource();
        int calls = 0;
        Throws<OperationCanceledException>(() => Map(new[] { 42 }, i =>
        {
            cancel.Cancel();
            return ++calls;
        }, 1, cancel.Token));
        Throws<OperationCanceledException>(() => Map(new[] { 42 }, _ => ++calls, 2, cancel.Token));
        Throws<OperationCanceledException>(() => Map(Array.Empty<int>(), _ => ++calls, 2, cancel.Token));
        Require(calls == 1, "Cancellation admitted another item");

        using var budget = CpuExecution.Limit(2);
        foreach (int workers in new[] { 1, 2 })
        {
            using var duringRead = new CancellationTokenSource();
            var items = new CancelOnAccess(duringRead);
            Throws<OperationCanceledException>(() => Map(items, _ => Interlocked.Increment(ref calls),
                workers, duringRead.Token));
            Require(calls == 1, "An indexer cancellation still admitted the callback");
        }
    }

    private sealed class CancelOnAccess(CancellationTokenSource source) : IReadOnlyList<int>
    {
        public int Count => 2;
        public int this[int index] { get { source.Cancel(); return index; } }
        public IEnumerator<int> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void ConcurrentCalls()
    {
        const int callers = 4, helpers = 2;
        using var budget = CpuExecution.Limit(helpers + 1);
        using var ready = new Barrier(callers);
        int active = 0;
        var input = Enumerable.Range(0, 257).ToArray();
        void Caller(int id)
        {
            Require(ready.SignalAndWait(Timeout), "Concurrent callers could not start");
            for (int round = 0; round < 16; round++)
            {
                int[] result = Map(input, x =>
                {
                    int current = Interlocked.Increment(ref active);
                    try
                    {
                        Require(current <= callers + helpers, "Exceeded shared helper budget");
                        if (x % 13 == 0) Thread.Yield();
                        return x + id;
                    }
                    finally { Interlocked.Decrement(ref active); }
                }, 256);
                Require(result.SequenceEqual(input.Select(x => x + id)), "Cross-call data leak");
            }
        }
        var tasks = Enumerable.Range(0, callers).Select(id => Task.Factory.StartNew(() => Caller(id),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Require(Task.WaitAll(tasks, Timeout) && active == 0, "Concurrent maps did not drain");
    }

    private static void Order()
    {
        using var last = new ManualResetEventSlim();
        int caller = Environment.CurrentManagedThreadId;
        int[] input = Enumerable.Range(0, 4097).ToArray();
        int[] counts = new int[input.Length];
        int helper = 0;
        var output = Map(input, index =>
        {
            Interlocked.Increment(ref counts[index]);
            int thread = Environment.CurrentManagedThreadId;
            if (index == 0)
            {
                Require(thread == caller, "Caller lost index zero");
                Require(last.Wait(Timeout), "A blocked caller stalled independent items");
            }
            else
            {
                if (index == 1) helper = thread;
                Require(thread != caller && thread == helper, "Exceeded the two-worker cap");
                if (index == input.Length - 1) last.Set();
            }
            return (long)index * index;
        }, 2);
        Require(counts.All(n => n == 1), "Duplicate or missing index");
        Require(output.SequenceEqual(input.Select(i => (long)i * i)), "Completion order leaked into results");
    }

    private static int InlineMap()
    {
        int thread = Environment.CurrentManagedThreadId;
        var ids = Map(Enumerable.Range(0, 2048).ToArray(), _ => Environment.CurrentManagedThreadId, 256);
        Require(ids.All(id => id == thread), "Unexpected nested or over-budget helper");
        return thread;
    }

    private struct Pair : ICpuPair<int, int>
    {
        public int Left() => InlineMap();
        public int Right() => Environment.CurrentManagedThreadId;
    }

    private static void Nested()
    {
        var site = new CpuSite("CollectionCheck", 1, 2);
        using var trace = CpuExecution.Trace();
        var ids = Map(new[] { 0, 1 }, _ =>
        {
            int id = InlineMap();
            var pair = new Pair();
            site.Evaluate<Pair, int, int>(ref pair, out int a, out int b);
            Require(a == id && b == id, "A nested pair forked");
            return id;
        }, 2);
        Require(ids.Length == 2 && trace.Snapshot() is { Length: 8 } events && events.All(e => e.Reason == "nested"),
            "Collection callback did not set the nesting marker");
        var outer = new Pair();
        new CpuSite("Outer", 3, 4).Evaluate<Pair, int, int>(ref outer, out _, out _);
        Require(trace.Snapshot()[^1].Reason == "sample", "Nesting marker leaked");
        using (CpuExecution.Limit(1)) InlineMap();
    }

    // Use an independent caller so the test never consumes a worker permit itself.
    private static Task<int[]> Start(Func<int, int> apply, CancellationToken token = default) =>
        Task.Factory.StartNew(() => Map(new[] { 0, 1, 2, 3 }, apply, 256, token),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Saturated()
    {
        using var active = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var map = Start(i =>
        {
            if (i < 2) active.Signal();
            Require(release.Wait(Timeout), "Busy budget stalled a second caller");
            return i;
        });
        try
        {
            Require(active.Wait(Timeout), "Missing shared helper");
            InlineMap(); // No spare permit. A second caller must make progress immediately.
        }
        finally
        {
            release.Set();
            map.GetAwaiter().GetResult();
        }
    }

    private static void DoubleFault()
    {
        using var both = new Barrier(2);
        var first = new InvalidDataException("index zero");
        var error = Throws<InvalidDataException>(() => Map<int, int>([0, 1], i =>
        {
            Require(both.SignalAndWait(Timeout), "Expected overlapping callbacks");
            throw i == 0 ? first : new InvalidDataException("index one");
        }, 2));
        Require(ReferenceEquals(first, error), "Lost lowest indexed exception");
    }

    private static void FaultDuringCancellation()
    {
        using var source = new CancellationTokenSource();
        using var both = new Barrier(2);
        var fault = new IOException("late failure");
        var error = Throws<IOException>(() => Map<int, int>([0, 1], i =>
        {
            Require(both.SignalAndWait(Timeout), "Expected two admitted callbacks");
            if (i == 0)
            {
                source.Cancel();
                source.Token.ThrowIfCancellationRequested();
            }
            Require(source.Token.WaitHandle.WaitOne(Timeout), "Missed cancellation");
            throw fault;
        }, 2, source.Token));
        Require(ReferenceEquals(fault, error), "Cancellation masked a fault");
    }

    private static void Drain(bool cancel)
    {
        using var source = new CancellationTokenSource();
        using var waiting = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0, completed = 0;
        var fault = new IOException("caller failure");
        var map = Start(i =>
        {
            Interlocked.Increment(ref calls);
            try
            {
                if (i == 0)
                {
                    Require(waiting.Wait(Timeout), "Helper missing");
                    if (cancel) source.Cancel();
                    stop.Set();
                    if (!cancel) throw fault;
                    source.Token.ThrowIfCancellationRequested();
                }
                waiting.Set();
                Require(release.Wait(Timeout), "Test did not release helper");
                return i;
            }
            finally { Interlocked.Increment(ref completed); }
        }, source.Token);
        try
        {
            Require(stop.Wait(Timeout), "Caller never signaled");
            Require(!SpinWait.SpinUntil(() => map.IsCompleted, 50), "Returned with a live callback");
        }
        finally { release.Set(); }
        if (cancel)
            Require(Throws<OperationCanceledException>(() => map.GetAwaiter().GetResult()).CancellationToken == source.Token,
                "Wrong cancellation token");
        else
            Require(ReferenceEquals(fault, Throws<IOException>(() => map.GetAwaiter().GetResult())), "Wrapped fault");
        Require(calls == 2 && completed == 2, "Admission continued after stop or a callback escaped");
    }
}
