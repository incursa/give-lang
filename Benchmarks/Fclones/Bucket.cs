using System.Security.Cryptography;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

namespace Fclones;

// One ordered provider per size. An invocation owns this mutable state exclusively.
internal sealed class Bucket(long size, IEnumerable<PhysicalFile> files, int threshold, int? fileWorkers, bool cil)
{
    // A plan item receives stable inventory data. Scratch and ordered callbacks
    // belong solely to the new provider and never escape during evaluation.
    private sealed class Candidate(PhysicalFile file)
    {
        public PhysicalFile File { get; } = file;
        public byte[] Hash { get; set; } = [];
    }

    private static class Plans
    {
        private static MapPlan Declare(string name, string input, string output, Effect effect)
        {
            var plan = MapPlan.Unary(name, input, output, effect);
            // Trace checks exercise the serialized contract with the real bindings.
            return VerifyTrace ? MapPlan.Read(Encoding.UTF8.GetBytes(plan.Write())) : plan;
        }

        public static readonly MapPlan Buckets = Declare("Fclones.DiscoverBucket", "SizePartition", "Bucket", Effect.Read);
        public static readonly MapPlan Digests = Declare("Fclones.Digest", "Candidate", "bytes", Effect.Read);
        public static readonly MapPlan Keep = Declare("Fclones.Rules.Keep", "int", "int", Effect.Pure);
        public static readonly MapBinding<int, int> KeepBinding = new("Fclones.Rules.Keep", "int", "int", Rules.Keep);
    }

    public static Bucket[] Discover(IGrouping<long, PhysicalFile>[] partitions, int threshold,
        int workers, bool groups, bool cil)
    {
        Bucket Evaluate(IGrouping<long, PhysicalFile> partition) =>
            new Bucket(partition.Key, partition, threshold, groups ? null : workers, cil).Run();

        // In files mode each admitted stage gets the budget in turn.
        if (!groups) return partitions.Select(Evaluate).ToArray();
        if (!cil) return CollectionExecution.Map(partitions, Evaluate, workers);
        var binding = new MapBinding<IGrouping<long, PhysicalFile>, Bucket>(
            "Fclones.DiscoverBucket", "SizePartition", "Bucket", Evaluate, Effect.Read);
        return MapRunner.Run(Plans.Buckets, partitions, binding, workers);
    }

    public IEnumerable<IEnumerable<PhysicalFile>> Matches => groups.Select(g => g.Select(c => c.File));
    public int KeepMaps { get; private set; }
    public int PrefixFiles { get; private set; }
    public int SuffixFiles { get; private set; }
    public int FullFiles { get; private set; }
    public int KeepCalls { get; private set; }
    public long PrefixBytes { get; private set; }
    public long SuffixBytes { get; private set; }
    public long FullBytes { get; private set; }
    public int FileMaps { get; private set; }
    public long MappedFiles { get; private set; }

    private static readonly bool VerifyTrace = Environment.GetEnvironmentVariable("FCLONES_VERIFY_TRACE") == "1";
    private List<Candidate[]> groups = [];
    private Candidate[] active = files.Select(f => new Candidate(f)).ToArray();
    [ThreadStatic] private static byte[]? buffer;

    private static byte[] Digest(PhysicalFile file, long offset, long length, CancellationToken token)
    {
        using var handle = File.OpenHandle(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var block = buffer ??= new byte[65536];
        void Fill(Span<byte> target)
        {
            while (!target.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                int got = RandomAccess.Read(handle, target, offset);
                if (got == 0) throw new EndOfStreamException("Input shortened during scan.");
                target = target[got..];
                offset += got;
            }
        }

        if (length <= block.Length)
        {
            var span = block.AsSpan(0, (int)length);
            Fill(span);
            return SHA256.HashData(span);
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (length > 0)
        {
            var span = block.AsSpan(0, (int)Math.Min(length, block.Length));
            Fill(span);
            hash.AppendData(span);
            length -= span.Length;
        }
        return hash.GetHashAndReset();
    }

    private int Regroup(int count, long offset, long length, bool combine, CancellationToken token)
    {
        if (active.Length != count || count < 2) throw new InvalidOperationException("Invalid stage admission.");
        byte[] Read(Candidate candidate)
        {
            var hash = Digest(candidate.File, offset, length, token);
            if (combine)
                for (int i = 0; i < hash.Length; ++i) hash[i] ^= candidate.Hash[i];
            return hash;
        }

        if (cil || fileWorkers.HasValue)
        {
            // No input is updated until every independent read has settled.
            int width = fileWorkers ?? 1;
            var hashes = cil
                ? MapRunner.Run(Plans.Digests, active, new MapBinding<Candidate, byte[]>(
                    "Fclones.Digest", "Candidate", "bytes", Read, Effect.Read), width, token)
                : CollectionExecution.Map(active, Read, width, token);
            FileMaps++;
            MappedFiles += hashes.Length;
            for (int i = 0; i < hashes.Length; i++) active[i].Hash = hashes[i];
        }
        else
        {
            foreach (var candidate in active) candidate.Hash = Read(candidate);
        }

        // Regroup globally by digest within the size bucket, including XOR
        // collisions across prefixes. The plan sees only physical counts.
        var partitions = active.GroupBy(f => f.Hash, DigestComparer.Instance).ToArray();
        groups = [];
        if (cil)
        {
            var counts = partitions.Select(p => p.Count()).ToArray();
            var keep = MapRunner.Run(Plans.Keep, counts, Plans.KeepBinding, fileWorkers ?? 1, token);
            KeepMaps++;
            KeepCalls += keep.Length;
            for (int i = 0; i < keep.Length; i++)
                if (keep[i] != 0) groups.Add(partitions[i].ToArray());
        }
        else
        {
            foreach (var partition in partitions)
                if (partition.Count() > 1) groups.Add(partition.ToArray());
        }
        active = groups.SelectMany(g => g).ToArray();
        return active.Length;
    }

    private sealed class DigestComparer : IEqualityComparer<byte[]>
    {
        public static readonly DigestComparer Instance = new();
        public int GetHashCode(byte[] hash) => BitConverter.ToInt32(hash);
        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);
    }

    private int Prefix(int count, int length, CancellationToken token)
    {
        PrefixFiles = count;
        PrefixBytes = (long)count * length;
        return Regroup(count, 0, length, false, token);
    }

    private int Suffix(int count, int length, CancellationToken token)
    {
        SuffixFiles = count;
        SuffixBytes = (long)count * length;
        return Regroup(count, size - length, length, true, token);
    }

    private int Contents(int count, CancellationToken token)
    {
        FullFiles = count;
        FullBytes = count * size;
        return Regroup(count, 0, size, false, token);
    }

    private int Direct()
    {
        int n = active.Length;
        if (n < 2) return 0;
        n = Prefix(n, (int)Math.Min(size, 4096), default);
        if (n > 1 && size >= threshold) n = Suffix(n, 4096, default);
        if (n > 1 && size >= 4096) n = Contents(n, default);
        return n;
    }

    private Bucket Run()
    {
        // Only threshold comparisons need the size in CIL. Keep the true file
        // size for all I/O and byte accounting, including files above 2 GiB.
        using var trace = cil && VerifyTrace ? CallbackTrace.Begin() : null;
        int result = cil
            ? Rules.Discover(active.Length, (int)Math.Min(size, int.MaxValue), threshold,
                (n, length, ct) => Task.FromResult(Prefix(n, length, ct)),
                (n, length, ct) => Task.FromResult(Suffix(n, length, ct)),
                (n, ct) => Task.FromResult(Contents(n, ct)), default).GetAwaiter().GetResult()
            : Direct();
        if (result != groups.Sum(g => g.Length)) throw new InvalidOperationException("Unexpected survivor count.");
        if (trace != null)
        {
            var expected = new List<string>();
            if (PrefixFiles > 0) expected.Add("Prefix");
            if (SuffixFiles > 0) expected.Add("Suffix");
            if (FullFiles > 0) expected.Add("Contents");
            var events = trace.Snapshot().Select(e => (e.Import, e.Phase));
            if (!events.SequenceEqual(expected.SelectMany(name => new[] { (name, "start"), (name, "ok") })))
                throw new InvalidOperationException("Generated callback trace disagrees with completed stages.");
        }
        return this;
    }
}
