namespace Streaming;

internal sealed record Limits(int Workers = 2, int Window = 16, int Bytes = 256 * 1024, int Keys = 8192)
{
    public void Validate()
    {
        if (Workers is < 1 or > 64 || Window is < 1 or > 4096 || Bytes is < 1 or > 64 * 1024 * 1024 ||
            Keys is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(Limits));
    }
}

internal sealed class Counters
{
    public int Admitted { get; set; }
    public int Committed { get; set; }
    public int Hashes { get; set; }
    public int Compressions { get; set; }
    public int Skipped { get; set; }
    public long RawBytes { get; set; }
    public long PackedBytes { get; set; }
    public int ByteStalls { get; set; }
    public int WindowStalls { get; set; }
    public int Wraps { get; set; }
    public int PeakBytes { get; set; }
    public int PeakItems { get; set; }
    public int PeakWorkers { get; set; }
    public int OutstandingBytes { get; set; }
    public int Active => active;

    private int active;
    private readonly Lock workerLock = new();
    public void Enter()
    {
        int now = Interlocked.Increment(ref active);
        lock (workerLock) PeakWorkers = Math.Max(now, PeakWorkers);
    }
    public void Leave() => Interlocked.Decrement(ref active);
}

internal enum Stage { Hash, Compress }

internal static class Pipeline
{
    private sealed class Job(int ordinal, int start, int length, int charge)
    {
        public readonly int Ordinal = ordinal, Start = start, Length = length, Charge = charge;
        public Task Work = Task.CompletedTask;
        public int Owner = -1, Packed;
    }

    // One coordinator owns admission, first occurrence and commit. Workers only
    // access a leased slice. No worker waits for a predecessor while holding DOP.
    public static async Task RunAsync(ISource source, ISink sink, Limits limits, Counters stats,
        CancellationToken cancellation = default,
        Func<int, Stage, CancellationToken, Task>? before = null)
    {
        limits.Validate();
        if (stats.Admitted != 0) throw new ArgumentException("Provide fresh counters per run.", nameof(stats));
        cancellation.ThrowIfCancellationRequested();
        var arena = new byte[limits.Bytes];
        var index = new Index(limits.Keys);
        var fifo = new Queue<Job>();
        var hashes = new Queue<Job>();
        using var permits = new SemaphoreSlim(limits.Workers);
        using var stop = new CancellationTokenSource();
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellation.Register(() => failure.TrySetResult(new OperationCanceledException(cancellation)));
        int tail = 0;

        Task Schedule(Job job, Stage stage) => Task.Run(async () =>
        {
            try
            {
                await permits.WaitAsync(stop.Token).ConfigureAwait(false);
                stats.Enter();
                try
                {
                    if (before != null) await before(job.Ordinal, stage, stop.Token).ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    if (stage == Stage.Hash) Kernel.Hash(arena, job.Start, job.Length);
                    else job.Packed = Kernel.Compress(arena, job.Start, job.Length);
                }
                finally { stats.Leave(); permits.Release(); }
            }
            catch (Exception error)
            {
                failure.TrySetResult(error);
                throw;
            }
        });

        void CheckStop()
        {
            if (failure.Task.IsCompleted)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.Task.Result).Throw();
        }

        async Task Advance()
        {
            while (true)
            {
                CheckStop();
                var head = fifo.Peek();
                if (head.Owner >= 0 && head.Work.IsCompleted)
                {
                    await head.Work.ConfigureAwait(false);
                    sink.Commit(new Record(arena, head.Start, head.Length, head.Packed, head.Ordinal, head.Owner));
                    stats.Committed++;
                    stats.PackedBytes += head.Packed;
                    stats.OutstandingBytes -= fifo.Dequeue().Charge;
                    return;
                }
                if (hashes.TryPeek(out var job) && job.Work.IsCompleted)
                {
                    await job.Work.ConfigureAwait(false);
                    stats.Hashes++;
                    hashes.Dequeue();
                    job.Owner = index.Claim(arena.AsSpan(job.Start + job.Length, Kernel.HashSize), job.Ordinal);
                    // The old hash task is complete and observed before replacement.
                    if (job.Owner == job.Ordinal)
                    {
                        job.Work = Schedule(job, Stage.Compress);
                        stats.Compressions++;
                    }
                    else stats.Skipped++;
                    continue;
                }
                // A later failure must wake a coordinator waiting on a held prefix.
                if (job == null || job == head)
                    await Task.WhenAny(head.Work, failure.Task).ConfigureAwait(false);
                else
                    await Task.WhenAny(head.Work, job.Work, failure.Task).ConfigureAwait(false);
            }
        }

        try
        {
            while (true)
            {
                CheckStop();
                if (source.NextLength() is not int n) break;
                int cost = Kernel.Charge(n);
                if (cost > arena.Length) throw new InvalidDataException("Chunk exceeds byte credits.");
                // Each FIFO lease includes its leading wrap gap, if any. Only
                // removing the head returns the gap or makes its slice reusable.
                int pad;
                while (true)
                {
                    if (fifo.Count == 0) tail = 0;
                    pad = tail + cost > arena.Length ? arena.Length - tail : 0;
                    if (fifo.Count == limits.Window) stats.WindowStalls++;
                    else if (stats.OutstandingBytes + pad + cost > arena.Length) stats.ByteStalls++;
                    else break;
                    await Advance().ConfigureAwait(false);
                }
                CheckStop();
                if (tail + cost > arena.Length) { tail = 0; stats.Wraps++; }
                var job = new Job(checked(stats.Admitted++), tail, n, cost + pad);
                fifo.Enqueue(job);
                stats.OutstandingBytes += job.Charge;
                stats.PeakBytes = Math.Max(stats.PeakBytes, stats.OutstandingBytes);
                stats.PeakItems = Math.Max(stats.PeakItems, fifo.Count);
                source.Fill(arena.AsSpan(tail, n));
                tail += cost;
                stats.RawBytes += n;
                CheckStop();
                job.Work = Schedule(job, Stage.Hash);
                hashes.Enqueue(job);
            }
            while (fifo.Count != 0) await Advance().ConfigureAwait(false);
            CheckStop();
        }
        catch (Exception primary)
        {
            // Cancel once, await every admitted worker and observe late faults.
            // The original error is also on its failing job. Report it only once.
            var errors = new List<Exception> { primary };
            var callbacks = stop.CancelAsync();
            foreach (var job in fifo)
            {
                try { await job.Work.ConfigureAwait(false); }
                catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
                catch (Exception ex) { if (!ReferenceEquals(ex, primary)) errors.Add(ex); }
            }
            try { await callbacks.ConfigureAwait(false); }
            catch (Exception ex) { errors.Add(ex); }
            stats.OutstandingBytes = 0;
            if (errors.Count > 1) throw new AggregateException(errors);
            throw;
        }
    }
}
