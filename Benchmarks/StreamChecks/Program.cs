using Monad.Runtime;

namespace StreamChecks;

internal static partial class Program
{
    private static readonly StreamOptions Options = new(2, 8, 100, 8, 1 << 26, 0);
    private static readonly BufferOperation Copy = new(0, 1, 1, (input, output) =>
    {
        Check(!input.Overlaps(output), "Write destination aliases borrowed input");
        input.CopyTo(output);
        return input.Length;
    });

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static T Throws<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T e) { return e; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static StreamReport Execute(IEnumerable<byte[]> source, StreamOptions options,
        BufferOperation? project = null, BufferDecision? decide = null, BufferOperation? transform = null,
        BufferCommit? commit = null, CancellationToken token = default) =>
        OrderedStream.Run(source, options, project ?? Copy, decide ?? (_ => 1), transform ?? Copy,
            commit ?? ((_, _) => 0), false, token);

    private static void Bounds()
    {
        var fractional = new BufferOperation(3, 2, 3, Copy.Invoke);
        Check(Enumerable.Range(0, 7).Select(fractional.Bound).SequenceEqual([3, 4, 5, 5, 6, 7, 7]),
            "Incorrect ceiling or fixed offset");
        var large = new BufferOperation(0, int.MaxValue, int.MaxValue, Copy.Invoke);
        Check(large.Bound(int.MaxValue) == int.MaxValue, "Intermediate overflow in valid bound");
        foreach (var bad in new[]
        {
            Copy with { FixedBytes = -1 }, Copy with { Numerator = -1 }, Copy with { Denominator = 0 },
            Copy with { Denominator = -1 }, Copy with { Invoke = null! }, large with { FixedBytes = 1 }
        }) Throws<InvalidDataException>(() => bad.Bound(int.MaxValue));
        Throws<InvalidDataException>(() => Copy.Bound(-1));
    }

    private static void Admission()
    {
        int pulls = 0;
        IEnumerable<byte[]> Input()
        {
            pulls++;
            yield return new byte[8];
        }

        foreach (var bad in new[]
        {
            Options with { Workers = 0 }, Options with { Window = 0 }, Options with { RawLimit = 0 },
            Options with { ByteLimit = 0 }, Options with { GrainBytes = -1 }, Options with { MaxItemBytes = 0 },
            Options with { MaxItemBytes = (64 << 20) + 1 }, Options with { RawLimit = int.MaxValue }
        }) Throws<ArgumentOutOfRangeException>(() => Execute(Input(), bad));

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Throws<OperationCanceledException>(() => Execute(Input(), Options, token: stop.Token));
        Check(pulls == 0, "Preflight or cancellation requested input");

        byte[] raw = [0, 1, 2, 3, 4, 5, 6, 7];
        var one = Execute([raw], Options, decide: _ => 0);
        long charge = one.PeakReservedBytes;
        // Raw length 8 and a 16-byte bucket for each of two operations.
        Check(charge == 40 && one.Transformed == 0, "Skipped item lost its reservation");
        var tight = Options with { ByteLimit = charge };
        Throws<InvalidDataException>(() => Execute(Input(), tight with { ByteLimit = charge - 1 }));
        Check(pulls == 0, "Insufficient reservation consumed a maximum item");
        int commits = 0;
        IEnumerable<byte[]> Aliases()
        {
            for (int i = 0; i < 4; ++i)
            {
                Check(i == commits, "Read ahead without a full maximum-item reservation");
                yield return raw;
            }
        }

        var exact = Execute(Aliases(), tight, commit: (tag, data) =>
        {
            Check(tag == 1 && data.SequenceEqual(raw), "Lost exact-fit input");
            return ++commits;
        });
        Check(exact is { Count: 4, PeakItems: 1, Windows: 4 } && exact.PeakReservedBytes == charge &&
            commits == 4, "Wrong exact-fit boundary");
        // A residual byte can fit another raw byte but never its maximum charge.
        commits = 0;
        var partial = Execute(Aliases(), tight with { ByteLimit = charge + 1 }, commit: (_, _) => ++commits);
        Check(partial.Windows == 4 && commits == 4, "Advanced into a partial reservation");
        var two = Execute([raw, raw], Options, decide: _ => 0);
        Check(two.PeakReservedBytes == 2 * charge && two.PeakRawBytes == 16 && two.PeakItems == 2,
            "Aliased inputs were charged once");

        int calls = 0;
        var spy = Copy with { Invoke = (_, _) => ++calls };
        Throws<InvalidDataException>(() => Execute([new byte[9]], Options, project: spy));
        Check(calls == 0, "Oversize input reached a kernel");

        var empty = Execute([], Options);
        Check(empty is { Count: 0, Windows: 0, PeakItems: 0, PeakReservedBytes: 0, Queued: 0 },
            "Empty enumeration allocated work");
        var zero = new BufferOperation(0, 0, 1, (_, _) => 0);
        var emptyItems = Execute([[], []], Options, zero, _ => 1, zero, (_, data) =>
        {
            Check(data.IsEmpty, "Empty output grew a tail");
            return 0;
        });
        Check(emptyItems is { Count: 2, Transformed: 2 }, "Empty item treated as end of stream");
    }

    private static void ReuseAfterCommit()
    {
        byte[] buffer = new byte[8];
        int committed = 0;
        IEnumerable<byte[]> Source()
        {
            for (byte id = 1; id <= 8; id++)
            {
                buffer.AsSpan().Fill(id);
                yield return buffer;
                Check(committed == id, "Source resumed before commit");
                buffer.AsSpan().Fill(0xdd);
            }
        }

        var report = Execute(Source(), Options with { Window = 1 },
            decide: data => data[0] % 2, commit: (tag, data) =>
            {
                int id = ++committed;
                Check(tag == id % 2 && data.Length == 8 && data.IndexOfAnyExcept((byte)id) < 0,
                    "Wrong contents after source reuse");
                return id;
            });
        Check(report is { Windows: 8, Transformed: 4 } && buffer[0] == 0xdd,
            "Poisoned source was not fully consumed");
    }

    private static void Length(bool project, bool negative)
    {
        int commits = 0;
        var invalid = Copy with { Invoke = (_, target) => negative ? -1 : target.Length + 1 };
        Throws<InvalidDataException>(() => Execute([[1]], Options, project ? invalid : Copy,
            _ => 1, project ? Copy : invalid, (_, _) => ++commits));
        Check(commits == 0, "Invalid kernel length reached commit");
    }

    private static StreamReport Ordered(bool invert, int workers, int budget, int grain)
    {
        // The same array is intentionally borrowed twice. Two later aliases
        // occupy different windows. IDs 4 and 6 share a projection only.
        byte[] shared = [1, 1, 1];
        byte[][] items = [shared, shared, [2, 2, 2], [3, 3, 3], new byte[8], [4, 4, 4, 4],
            [5, 5, 5, 5, 5, 5, 5, 5], [6, 6, 6, 6, 6], new byte[8], shared];
        var originals = items.Select(data => data.ToArray()).ToArray();
        static byte Key(byte b) => b == 6 ? (byte)4 : b;
        var seen = new HashSet<byte>();
        int[] tags = items.Select(b => seen.Add(Key(b[0])) ? 1 : 0).ToArray();
        int pulled = 0, decided = 0, committed = 0, maps = 0, projects = 0;
        IEnumerable<byte[]> Source()
        {
            // Four items cap the first window. The second crosses 13 raw bytes
            // at 20, and the third reaches 13 exactly. The fourth has one item.
            foreach (int end in new[] { 4, 7, 9, 10 })
            {
                Check(committed == pulled, "Read the next window before the last commit");
                while (pulled < end) yield return items[pulled++];
            }
        }

        var project = new BufferOperation(5, 0, 1, (raw, target) =>
        {
            Interlocked.Increment(ref projects);
            Check(!raw.Overlaps(target), "Projection output aliases input");
            target.Fill(0xfe);
            target[0] = Key(raw[0]);
            target[1] = 0xa1;
            return 2;
        });
        int Decide(ReadOnlySpan<byte> digest)
        {
            int i = decided++;
            Check(digest is [_, 0xa1] && digest[0] == Key(originals[i][0]), "Projection order or length");
            return (tags[i] != 0) ^ invert ? -7 : 0;
        }
        var transform = new BufferOperation(1, 1, 1, (raw, target) =>
        {
            Interlocked.Increment(ref maps);
            Check(!raw.Overlaps(target), "Transform output aliases input");
            target.Fill(0xfd);
            target[0] = 0xb0;
            raw.CopyTo(target[1..]);
            return 1 + raw.Length;
        });
        int Commit(int tag, ReadOnlySpan<byte> data)
        {
            int i = committed++;
            Check(tag == tags[i], "Decision polarity or commit order");
            if (tag == 0) Check(data is [_, 0xa1] && data[0] == Key(originals[i][0]), "Wrong alias payload");
            else Check(data[0] == 0xb0 && data[1..].SequenceEqual(originals[i]), "Wrong packed payload");
            return 1000 + i;
        }

        using var policy = CpuExecution.Limit(budget);
        var options = Options with { Workers = workers, Window = 4, RawLimit = 13, GrainBytes = grain };
        var r = OrderedStream.Run(Source(), options, project, Decide, transform, Commit, invert);
        // The largest reservation is the first window: 12 raw + 4 * (16 + 16).
        Check(r is { Count: 10, PeakItems: 4, PeakRawBytes: 20, Windows: 4 } &&
            r.PeakReservedBytes == 140 && r.Transformed == tags.Sum() &&
            maps == tags.Sum() && projects == 10 && decided == 10 && committed == 10,
            "Window boundary, skip count or work count mismatch");
        Check(r.PeakWorkers <= Math.Min(budget, workers), "Exceeded worker budget");
        if (grain > 0 || workers == 1 || budget == 1) Check(r.Queued == 0, "Queued helper for inline work");
        else Check(r.Queued > 0, "No helper for eligible maps");
        for (int i = 0; i < items.Length; i++)
            Check(items[i].SequenceEqual(originals[i]), "Borrowed source was mutated");
        return r;
    }
}
