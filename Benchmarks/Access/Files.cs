using System.Buffers.Binary;
using System.Security.Cryptography;
using Bench;

namespace Access;

// Multiple FileStreams address one counter. Every method uses its provider's
// claim, independent of which handle performs the positional I/O.
internal sealed class Ledger
{
    private readonly string path;
    private readonly AccessGate gate = new();

    public Ledger(string file)
    {
        path = file;
        File.WriteAllBytes(path, new byte[4]);
    }

    public View Open() => new(this);

    // Bind each newly opened handle back to the same physical owner's gate.
    internal sealed class View : IDisposable
    {
        private readonly FileStream stream;
        private readonly AccessGate gate;
        private readonly Func<int, CancellationToken, Task<int>> update;

        public View(Ledger ledger)
        {
            stream = new(ledger.path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 1, true);
            gate = ledger.gate;
            update = new Operation<int>(gate, Claim.Exclusive, Promise.Settles | Promise.WholeUpdate,
                async (delta, ct) => await Store(stream, checked(await Load(stream, ct) + delta), ct))
                .Bind(gate, Claim.Exclusive, Promise.WholeUpdate);
        }

        public Task<int> Read() => gate.Run(Claim.Shared, ct => Load(stream, ct));
        public Task<int> Set(int value) => gate.Run(Claim.Exclusive, ct => Store(stream, value, ct));
        public Task<int> Increment() => update(1, default);
        public void Dispose() => stream.Dispose();
    }

    private static async Task<int> Load(FileStream stream, CancellationToken token)
    {
        var data = new byte[4];
        int count = 0;
        while (count < data.Length)
        {
            int n = await RandomAccess.ReadAsync(stream.SafeFileHandle, data.AsMemory(count), count, token);
            if (n == 0) throw new EndOfStreamException();
            count += n;
        }
        return BinaryPrimitives.ReadInt32LittleEndian(data);
    }

    private static async Task<int> Store(FileStream stream, int value, CancellationToken token)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(data, value);
        await RandomAccess.WriteAsync(stream.SafeFileHandle, data, 0, token);
        return value;
    }
}

internal sealed record ScanResult(int Files, int Selected, int Pairs, int Admitted, int Skipped, int PrefixStops,
    int FullHashes, long Bytes, int Updates, int PeakReaders, string Digest);

internal static class Files
{
    private const int Count = 48, Prefix = 4096, BaseSize = 65536;
    private static string Name(string dir, int id) => Path.Combine(dir, $"{id:D2}.probe");

    // Each block starts with two equal sizes. Four of twelve such pairs
    // differ in their last byte so neither length nor prefix proves equality.
    public static string Generate(string dir)
    {
        using var oracle = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < Count; ++i)
        {
            bool pair = i % 4 < 2;
            int seed = pair ? i / 4 : 100 + i;
            var data = new byte[BaseSize + seed];
            new Random(seed).NextBytes(data);
            if (i % 12 == 1) data[^1] ^= 1;
            File.WriteAllBytes(Name(dir, i), data);
            if (pair) oracle.AppendData(SHA256.HashData(data));
        }
        return Convert.ToHexString(oracle.GetHashAndReset());
    }

    // A run includes metadata discovery, payload reads, classification and
    // counter updates. Input generation and the independent oracle are outside.
    public static async Task<ScanResult> Scan(string dir, Admission mode, bool generated, string expected)
    {
        var paths = Directory.GetFiles(dir, "*.probe").Order(StringComparer.Ordinal).ToArray();
        Checks.Require(paths.Length == Count, "generated file count");
        var lengths = paths.Select(p => checked((int)new FileInfo(p).Length)).ToArray();
        var frequency = lengths.GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());
        var owner = new AccessGate();
        int probes = 0, completed = 0, canceled = 0, callbacks = 0;
        long bytes = 0;

        async Task<byte[]> One(int id)
        {
            // Predict every other file before consulting size frequency. The
            // gate fixes the branch decision after exactly one real prefix.
            bool predict = mode == Admission.Prefetch && id % 2 == 0;
            using var stop = predict ? new CancellationTokenSource() : null;
            var prefixReady = predict ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            var decision = predict ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;

            async Task<byte[]> Probe(int index, CancellationToken ct)
            {
                Interlocked.Increment(ref probes);
                using var handle = File.OpenHandle(paths[index], options: FileOptions.Asynchronous);
                var data = new byte[lengths[index]];
                int offset = 0;
                while (offset < data.Length)
                {
                    int end = predict && offset < Prefix ? Prefix : data.Length;
                    int n = await RandomAccess.ReadAsync(handle, data.AsMemory(offset, end - offset), offset, ct);
                    if (n == 0) throw new EndOfStreamException();
                    Interlocked.Add(ref bytes, n);
                    offset += n;
                    if (predict && offset == Prefix)
                    {
                        prefixReady!.SetResult();
                        await decision!.Task;
                        ct.ThrowIfCancellationRequested();
                    }
                }
                Interlocked.Increment(ref completed);
                return SHA256.HashData(data);
            }

            var op = new Operation<byte[]>(owner, Claim.Shared,
                Promise.Settles | Promise.Omissible | Promise.CancelSafe, Probe);
            var read = op.Bind(owner, Claim.Shared, Promise.Omissible |
                (predict ? Promise.CancelSafe : 0));
            Task<byte[]>? started = predict || mode == Admission.Eager ? read(id, stop?.Token ?? default) : null;
            if (predict) await Task.WhenAny(prefixReady!.Task, started!);
            bool keep = frequency[lengths[id]] > 1;
            if (predict && !keep) stop!.Cancel();
            decision?.SetResult();

            Task<byte[]> Fetch(int input, CancellationToken token)
            {
                Checks.Require(input == id && keep, "unexpected callback or file index");
                Interlocked.Increment(ref callbacks);
                return started ??= read(input, token);
            }
            try
            {
                if (generated) return await Rules.Candidate(keep ? 1 : 0, id, [], Fetch, default);
                return keep ? await Fetch(id, default) : [];
            }
            finally
            {
                // Even unselected host work must settle. Suppress only the
                // expected prefetch stop, never an unrelated provider fault.
                if (started != null)
                {
                    try { await started; }
                    catch (OperationCanceledException e) when (predict && !keep && e.CancellationToken == stop!.Token)
                    {
                        Interlocked.Increment(ref canceled);
                    }
                }
            }
        }

        using var oracle = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var ledger = new Ledger(Path.Combine(dir, "ledger"));
        using var stream = ledger.Open();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var pairs = new List<(int, int)>();
        for (int i = 0; i < Count; i += 2)
        {
            var pair = await Task.WhenAll(One(i), One(i + 1));
            for (int j = 0; j < pair.Length; ++j)
            {
                var hash = pair[j];
                if (hash.Length == 0) continue;
                oracle.AppendData(hash);
                string key = Convert.ToHexString(hash);
                if (!seen.TryAdd(key, i + j))
                {
                    pairs.Add((seen[key], i + j));
                    await stream.Increment();
                }
            }
        }
        var expectedPairs = Enumerable.Range(0, 12).Where(i => i % 3 != 0).Select(i => (4 * i, 4 * i + 1));
        Checks.Require(pairs.SequenceEqual(expectedPairs), "missing pair or same-size false positive");
        string digest = Convert.ToHexString(oracle.GetHashAndReset());
        int updates = await stream.Read();
        int stops = mode == Admission.Prefetch ? Count / 4 : 0;
        int full = mode == Admission.Eager ? Count : Count / 2;
        long expectedBytes = lengths.Where((_, i) => mode == Admission.Eager || i % 4 < 2).Sum() + stops * Prefix;
        Checks.Require(digest == expected && pairs.Count == updates && callbacks == Count / 2 &&
            completed == full && canceled == stops && probes == full + stops && bytes == expectedBytes &&
            owner.Grants == probes, "file probe accounting");
        return new(Count, callbacks, pairs.Count, probes, Count - probes, canceled, completed, bytes, updates,
            owner.PeakReaders, digest);
    }
}
