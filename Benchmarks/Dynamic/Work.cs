using System.Runtime.CompilerServices;

namespace Dynamic;

internal readonly record struct Job(uint Seed, int Rounds, int Remaining, ulong Path)
{
    public static Job Tree(uint seed, int depth, ulong path = 1) =>
        new(seed, 64 << (int)((seed >> 13) & 3), depth, path);
}

internal readonly record struct Visit(Job Job, uint Hash = 0, bool Split = false)
{
    public Job Child(uint side) => Job.Tree(unchecked(Hash * 2 + 1 + side),
        Job.Remaining - 1, checked(2 * Job.Path + side));
}

internal static class Kernel
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static uint Mix(uint x, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return x;
    }

    public static Visit Evaluate(Job job)
    {
        uint hash = Mix(job.Seed, job.Rounds);
        return new(job, hash, job.Remaining > 0 && (hash & 3) != 0);
    }
}

internal sealed class Counters
{
    public int Batches { get; set; }
    public int PlansBuilt { get; set; }
    public int MaxSteps { get; set; }
    public int Executed { get; set; }
    public int Skipped { get; set; }
    public int PeakPending { get; set; }
    public int PeakBatch { get; set; }
}

// Peak overlap is sampled separately, so tiny timings don't include atomics.
internal sealed class Pool(int workers, bool probe)
{
    private readonly ParallelOptions options = new() { MaxDegreeOfParallelism = workers };
    private int active, high;
    public int Peak => high;

    public void Map(int count, Action<int> action)
    {
        void Run(int index)
        {
            if (!probe) { action(index); return; }
            int live = Interlocked.Increment(ref active);
            if (live > workers) throw new InvalidOperationException("Worker bound exceeded");
            if (live == 2) Interlocked.Exchange(ref high, 2);
            else Interlocked.CompareExchange(ref high, 1, 0);
            try { action(index); }
            finally { Interlocked.Decrement(ref active); }
        }

        if (workers == 1 || count == 1)
            for (int i = 0; i < count; i++) Run(i);
        else
            Parallel.For(0, count, options, Run);
    }
}

internal readonly record struct Answer(long Total, int Nodes, int Leaves, ulong Fingerprint, long Iterations);

internal sealed class Tree(int depth, int width, int limit, int capacity)
{
    private readonly Job root = Job.Tree(42, depth);

    // Scalar baseline. It neither creates fragments nor walks a batch queue.
    public Answer Direct()
    {
        long sum = 0, iterations = 0;
        int count = 0, leaves = 0;
        ulong fingerprint = 0;
        void Walk(Job job)
        {
            if (++count > limit) throw new InvalidDataException("Node budget exhausted");
            var visit = Kernel.Evaluate(job);
            sum = checked(sum + visit.Hash);
            fingerprint ^= checked(job.Path * visit.Hash);
            iterations += job.Rounds;
            if (!visit.Split) { leaves++; return; }
            Walk(visit.Child(0));
            Walk(visit.Child(1));
        }
        Walk(root);
        return new(sum, count, leaves, fingerprint, iterations);
    }

    public Answer Run(string mode, Pool pool, Counters stats)
    {
        // Allocation and the lifetime of the fragment cache are per traversal.
        var cache = mode == "plan" ? new Fragment?[width + 1] : null;
        var pending = new Job[capacity];
        var jobs = new Job[width];
        var values = new Visit[width];
        var slots = mode == "batch" ? [] : new Visit[257];
        pending[0] = root;
        int queued = 1, admitted = 1, done = 0, leaves = 0;
        long sum = 0, iterations = 0;
        ulong fingerprint = 0;
        stats.PeakPending = queued;
        while (queued > 0)
        {
            int n = Math.Min(width, queued);
            stats.Batches++;
            stats.PeakBatch = Math.Max(stats.PeakBatch, n);
            for (int i = 0; i < n; i++) jobs[i] = pending[--queued];
            if (mode == "batch")
                pool.Map(n, i => values[i] = Kernel.Evaluate(jobs[i]));
            else
            {
                var fragment = cache?[n];
                if (fragment == null)
                {
                    fragment = new Fragment(n, tree: true);
                    if (cache != null) cache[n] = fragment;
                    stats.PlansBuilt++;
                }
                fragment.Execute(jobs, values, slots, pool, stats);
            }

            // The join closes before new children are admitted. Never allocate
            // a task, plan or queue entry for a possible but unchosen child.
            for (int i = 0; i < n; i++)
            {
                var v = values[i];
                done++;
                sum = checked(sum + v.Hash);
                iterations += v.Job.Rounds;
                fingerprint ^= checked(v.Job.Path * v.Hash);
                if (!v.Split) { leaves++; continue; }
                if (admitted + 2 > limit) throw new InvalidDataException("Node budget exhausted");
                if (queued + 2 > capacity) throw new InvalidDataException("Pending capacity exhausted");
                pending[queued++] = v.Child(1);
                pending[queued++] = v.Child(0);
                admitted += 2;
            }
            stats.PeakPending = Math.Max(stats.PeakPending, queued);
        }
        if (done != admitted || done != 2 * leaves - 1) throw new InvalidDataException("Incomplete tree");
        return new(sum, done, leaves, fingerprint, iterations);
    }
}
