// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    private static int Total(LinkedEntry shelf, bool strict, int first, int count,
        CancellationToken token, Action<IterationEvent> observe)
    {
        var runner = new EntryRunner(shelf, (_, _) => throw new InvalidOperationException("Unexpected host call"));
        var options = new IterationOptions(maxIterations: 64, observe: observe);
        return (int)(strict ? runner.RunChecked([first, count], token, options)
                            : runner.Run([first, count], token, options));
    }

    private enum Batch { Totals, Faults, Cancel }

    // Count is host code too. A stop observed there must survive the
    // empty fast path, without admitting an indexer or a callback.
    private sealed class EmptyOnStop(CancellationTokenSource stop) : IReadOnlyList<int>
    {
        public int Count { get { stop.Cancel(); return 0; } }
        public int this[int index] => throw new InvalidOperationException("Read an empty collection");
        public IEnumerator<int> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private readonly struct ProbePair : ICpuPair<int, int>
    {
        public int Left() => Environment.CurrentManagedThreadId;
        public int Right() => Environment.CurrentManagedThreadId;
    }

    private static void MapBoundaries()
    {
        int canceled = 0;
        foreach (int workers in new[] { 1, 3 })
        {
            using var stop = new CancellationTokenSource();
            try
            {
                CollectionExecution.Map(new EmptyOnStop(stop), x => x, workers, stop.Token);
            }
            catch (OperationCanceledException error) when (error.CancellationToken == stop.Token && stop.IsCancellationRequested)
            {
                canceled++;
            }
        }

        using var outer = CpuExecution.Limit(3);
        var previous = CpuExecution.Limit(2);
        previous.Dispose();
        using var single = CpuExecution.Limit(1);
        previous.Dispose(); // Late cleanup cannot reopen the outer helper budget.
        using var trace = CpuExecution.Trace();
        var pair = new ProbePair();
        new CpuSite("Probe", 1, 2).Evaluate<ProbePair, int, int>(ref pair, out int left, out int right);
        var events = trace.Snapshot();
        Check(canceled == 2 && left == right && left == Environment.CurrentManagedThreadId && events.Length == 4 &&
            events.All(e => e.Reason == "one-worker"),
            $"Empty map cancellations {canceled}/2, expected one-worker, saw {string.Join(",", events.Select(e => e.Reason))}");
        Console.WriteLine("PASS map cancellation during Count and one-worker scope isolation");
    }

    // One call to Map. At visit 2 the first bin is complete but the second has
    // not run yet. The helper finishes its evaluation before row 0 resumes.
    private static string Map(LinkedEntry shelf, bool strict, int workers, Batch batch)
    {
        int caller = Environment.CurrentManagedThreadId;
        using var stop = new CancellationTokenSource();
        using var both = new CountdownEvent(workers);
        using var helperDone = new ManualResetEventSlim();
        var finished = new ConcurrentQueue<int>();
        var threads = new int[2];
        var visits = new int[2];
        var closes = new int[2];
        var errors = new Exception?[2];
        int active = 0, peak = 0;
        var sync = new Lock();

        int Apply(int row)
        {
            Check(row < 2, "Cancellation admitted the suffix");
            int first = batch == Batch.Faults ? (row == 0 ? 11 : 999) : (row == 0 ? 1 : 7);
            void Observe(IterationEvent e)
            {
                if (e.Phase == IterationPhase.Open)
                {
                    lock (sync) peak = Math.Max(peak, ++active);
                }
                if (e.Phase == IterationPhase.Close)
                {
                    lock (sync) active--;
                    closes[row]++;
                }
                if (e.Phase != IterationPhase.Visit || ++visits[row] != 2) return;
                threads[row] = Environment.CurrentManagedThreadId;
                if (row >= workers) return;
                both.Signal();
                Check(both.Wait(Limit), "Second visit never reached");
                if (batch == Batch.Cancel) stop.Cancel();
                if (workers == 2 && row == 0)
                    Check(helperDone.Wait(Limit), "Helper did not drain");
            }
            try { return Total(shelf, strict, first, 3, stop.Token, Observe); }
            catch (Exception error) { errors[row] = error; throw; }
            finally
            {
                finished.Enqueue(row);
                if (row == 1) helperDone.Set();
            }
        }

        int[]? results = null;
        Exception? failure = null;
        int[] indices = batch == Batch.Cancel ? [0, 1, 2] : [0, 1];
        try { results = CollectionExecution.Map(indices, Apply, workers, stop.Token); }
        catch (Exception error) { failure = error; }

        int count = batch == Batch.Totals ? 2 : workers;
        Check(active == 0 && peak == workers && finished.Count == count &&
              closes.Sum() == count && closes.Take(count).All(c => c == 1) &&
              visits.Take(count).All(v => v == (batch == Batch.Totals ? 3 : 2)),
              $"Incomplete {batch} at {workers} worker(s): {failure}");
        Check(threads[0] == caller && threads.Take(count).Distinct().Count() == workers &&
              finished.SequenceEqual(workers == 2 ? [1, 0] : Enumerable.Range(0, count)),
              "Caller missing or unexpected completion order");
        switch (batch)
        {
            case Batch.Faults:
                Check(results == null && failure is OverflowException && failure == errors[0] &&
                      (workers == 1 || errors[1] is ContractException), "Wrong primary bin error");
                break;
            case Batch.Cancel:
                Check(results == null && failure is OperationCanceledException canceled &&
                      canceled.CancellationToken == stop.Token &&
                      errors.Take(count).All(e => e is OperationCanceledException),
                      "Cancellation lost or partial results returned");
                break;
            default:
                Check(failure == null && results!.SequenceEqual([2794, 6858]), "Wrong shelf totals");
                break;
        }
        string observed = $"peak {peak} (caller + {peak - 1} extra), finished [{string.Join(",", finished)}]";
        if (results != null) return $"{observed}, totals [{string.Join(",", results)}]";
        if (batch == Batch.Cancel) return $"{observed}, canceled, {closes.Sum()} closed";
        var failures = finished.Select(i => ScalarRunner.Classify(errors[i]!));
        return $"{observed}, faults [{string.Join(",", failures)}] -> {ScalarRunner.Classify(failure!)}";
    }

    // Two independent callers inherit the same zero-spare budget. A Limit
    // scope alone cannot serialize external producers.
    private static void ExternalCallers(LinkedEntry shelf, bool strict)
    {
        using var budget = CpuExecution.Limit(1);
        using var both = new CountdownEvent(2);
        int[] threads = new int[2];
        int[] Invoke(int index)
        {
            int owner = Environment.CurrentManagedThreadId;
            return CollectionExecution.Map<int, int>([1, 7], first =>
            {
                Check(Environment.CurrentManagedThreadId == owner, "Unexpected helper under Limit(1)");
                return Total(shelf, strict, first, 3, default, e =>
                {
                    if (first != 1 || e.Phase != IterationPhase.Visit || e.Visits != 2) return;
                    threads[index] = Environment.CurrentManagedThreadId;
                    both.Signal();
                    Check(both.Wait(Limit), "External callers did not meet");
                });
            }, workers: 2);
        }
        var other = Task.Run(() => Invoke(1));
        try { Check(Invoke(0).SequenceEqual([2794, 6858]), "Wrong first caller"); }
        finally { Check(other.WaitAsync(Limit).GetAwaiter().GetResult().SequenceEqual([2794, 6858]), "Wrong peer"); }
        Check(threads[0] != threads[1], "Missing external caller");
        Console.WriteLine($"  Limit(1) with two external calls: {threads.Distinct().Count()} callers, zero helpers");
    }
}
