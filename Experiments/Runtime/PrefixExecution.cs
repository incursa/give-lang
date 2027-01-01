// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

public sealed record PrefixReport(long Solutions, long Candidates, long Pairs,
    long Rejected, int Frontier, int MapThreads);

public delegate void PrefixVisit(byte[] buffer, int row, int alphabet, int split, PrefixState state);

/// <summary>Private counters for one subtree. Only the root builds the fixed frontier.</summary>
public sealed class PrefixState
{
    private readonly CancellationToken token;
    private readonly List<(int Ordinal, byte[] Buffer)>? frontier;
    private readonly PrefixExecution.Team? team;
    private readonly int ordinal, start;

    internal PrefixState(CancellationToken token, List<(int, byte[])>? frontier = null,
        PrefixExecution.Team? team = null, int ordinal = 0, int start = 0) =>
        (this.token, this.frontier, this.team, this.ordinal, this.start) = (token, frontier, team, ordinal, start);

    public long Solutions, Candidates, Pairs, Rejected;
    public void Check() => token.ThrowIfCancellationRequested();

    public void Enqueue(byte[] buffer, int length, int split)
    {
        if (frontier == null || length != split || length >= buffer.Length)
            throw new InvalidDataException("Invalid split action.");
        if (frontier.Count == 65536) throw new InvalidDataException("Frontier exceeds 65536 prefixes.");
        frontier.Add((frontier.Count + 1, (byte[])buffer.Clone()));
    }

    /// <summary>True transfers this descent to the team. On false, visit locally.</summary>
    public bool Offer(byte[] buffer, int length) =>
        team != null && length > start && length < buffer.Length && team.Offer(buffer, length, ordinal);

    internal void Add(PrefixState part)
    {
        checked
        {
            Solutions += part.Solutions;
            Candidates += part.Candidates;
            Pairs += part.Pairs;
            Rejected += part.Rejected;
        }
    }

    public static void Invalid() => throw new InvalidDataException("Invalid decision or descent past depth.");
}

/// <summary>Bind private storage and a bounded parallel join to emitted traversal code.</summary>
public static class PrefixExecution
{
    private static readonly AsyncLocal<bool> Enabled = new();

    public static IDisposable Redistribute()
    {
        bool previous = Enabled.Value;
        Enabled.Value = true;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => Enabled.Value = previous;
    }

    public static PrefixReport Run(int alphabet, int depth, int split, int workers,
        CancellationToken token, PrefixVisit visit)
    {
        ArgumentNullException.ThrowIfNull(visit);
        if (alphabet is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(alphabet));
        if (depth is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(depth));
        if (split is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(split));
        if (workers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workers));
        token.ThrowIfCancellationRequested();
        var trace = TraversalTrace.Current;
        List<(int Ordinal, byte[] Buffer)> frontier = [];
        var total = new PrefixState(token, frontier);
        bool nested = CpuExecution.InsidePair;
        bool parallel = !nested && workers > 1 && !CpuExecution.Current.Single;
        void Visit(byte[] buffer, int row, PrefixState state, int ordinal, int parent)
        {
            long start = trace?.Now ?? 0;
            // The producer allocates consecutive prefixes together. Traversal
            // repeatedly writes the suffix. Copy at admission on the consuming
            // worker to avoid parallel writes to adjacent frontier arrays.
            if (parallel && row != 0) buffer = (byte[])buffer.Clone();
            visit(buffer, row, alphabet, split, state);
            trace?.Record("subtree", ordinal, parent, row, state.Candidates, buffer.Length, start);
        }

        CpuExecution.InsidePair = true;
        try { Visit(new byte[depth], 0, total, 0, -1); }
        finally { CpuExecution.InsidePair = nested; }
        token.ThrowIfCancellationRequested();
        HashSet<int> threads = [];
        if (Enabled.Value && parallel && frontier.Count > 0)
        {
            new Team(frontier, split, token, Visit).Run(workers, total, threads);
        }
        else
        {
            var parts = CollectionExecution.Map(frontier, item =>
            {
                var local = new PrefixState(token);
                Visit(item.Buffer, split, local, item.Ordinal, 0);
                return (local, Environment.CurrentManagedThreadId);
            }, workers, token);
            foreach (var (part, id) in parts)
            {
                threads.Add(id);
                total.Add(part);
            }
        }
        token.ThrowIfCancellationRequested();
        return new(total.Solutions, total.Candidates, total.Pairs, total.Rejected, frontier.Count, threads.Count);
    }

    // One team for the invocation. The frontier is drained first. Once fewer
    // subtrees remain than lanes, a visitor may publish a copy to fill the gap.
    internal sealed class Team(List<(int Ordinal, byte[] Buffer)> frontier, int split,
        CancellationToken token, Action<byte[], int, PrefixState, int, int> visit)
    {
        private readonly record struct Job(int Ordinal, int Parent, byte[] Buffer, int Length);
        private readonly Queue<Job> ready = new();
        private int cursor, donated, lanes, outstanding = frontier.Count;
        private ExceptionDispatchInfo? failure;
        private int failedAt = int.MaxValue;

        internal bool Offer(byte[] buffer, int length, int parent)
        {
            // Only the first two levels below the frontier can be published.
            // Deep recursive calls and busy teams take the local path.
            if (length > split + 2 || Volatile.Read(ref outstanding) >= lanes ||
                Volatile.Read(ref donated) >= 65536) return false;
            lock (ready)
            {
                if (outstanding == 0 || outstanding >= lanes || donated >= 65536 || failure != null || token.IsCancellationRequested)
                    return false;
                ready.Enqueue(new(frontier.Count + ++donated, parent, (byte[])buffer.Clone(), length));
                outstanding++;
                Monitor.Pulse(ready);
                return true;
            }
        }

        private bool Take(out Job job)
        {
            lock (ready)
            {
                while (outstanding != 0 && failure == null && !token.IsCancellationRequested)
                {
                    if (cursor < frontier.Count)
                    {
                        var item = frontier[cursor++];
                        job = new(item.Ordinal, 0, item.Buffer, split);
                        return true;
                    }
                    if (ready.TryDequeue(out job)) return true;
                    Monitor.Wait(ready);
                }
                // Cancellation can leave queued prefixes unclaimed. Wake
                // idle peers even when the count will never reach zero.
                if (token.IsCancellationRequested) Monitor.PulseAll(ready);
                job = default;
                return false;
            }
        }

        internal void Run(int workers, PrefixState total, HashSet<int> threads)
        {
            var budget = CpuExecution.Current;
            var tasks = new Task[workers - 1];
            int launched = 0;
            lanes = 1;
            try
            {
                while (lanes < workers && budget.TryClaim()) lanes++;
                while (launched < lanes - 1 && !token.IsCancellationRequested)
                {
                    tasks[launched] = Task.Run(Work);
                    launched++;
                }
                Work();
            }
            finally
            {
                Task.WaitAll(tasks.AsSpan(0, launched));
                for (int i = 1; i < lanes; ++i) budget.Return();
            }
            failure?.Throw();

            void Work()
            {
                bool nested = CpuExecution.InsidePair;
                CpuExecution.InsidePair = true;
                int id = 0;
                try
                {
                    while (Take(out var job))
                    {
                        id = job.Ordinal;
                        var local = new PrefixState(token, team: this, ordinal: id, start: job.Length);
                        visit(job.Buffer, job.Length, local, id, job.Parent);
                        lock (ready)
                        {
                            total.Add(local);
                            threads.Add(Environment.CurrentManagedThreadId);
                            if (--outstanding == 0) Monitor.PulseAll(ready);
                        }
                    }
                }
                catch (OperationCanceledException e) when (token.IsCancellationRequested && e.CancellationToken == token)
                {
                    lock (ready) Monitor.PulseAll(ready);
                }
                catch (Exception error)
                {
                    lock (ready)
                    {
                        if (id < failedAt)
                        {
                            failure = ExceptionDispatchInfo.Capture(error);
                            failedAt = id;
                        }
                        Monitor.PulseAll(ready);
                    }
                }
                finally { CpuExecution.InsidePair = nested; }
            }
        }
    }
}
