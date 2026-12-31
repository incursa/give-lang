using Monad.Runtime;

namespace Dedup;

// PARSEC dedup's rabininit(0) makes the outgoing table the identity.
// The rolling window is still 32 bytes. MinSegment is not used by rabinseg.
internal static class Rabin
{
    private const int Jump = 2 * 1024 * 1024;
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var result = new uint[256];
        for (uint i = 0; i < result.Length; i++)
        {
            uint v = i;
            for (int bit = 0; bit < 32; bit++)
                v = (v << 1) ^ ((v >> 31) * 0x45c2b6a1u);
            result[i] = v;
        }
        return result;
    }

    private static uint Push(uint h, byte next) => ((h << 8) | next) ^ Table[h >> 24];

    /// <summary>
    /// Yields a distinct, nonempty byte array per chunk. Ownership transfers
    /// to the consumer, which may keep the bytes stable through ordered commit.
    /// The iterator never reuses those arrays. Its separate 64 KiB read-ahead
    /// block, growing chunk scratch and coarse history stay with the iterator.
    /// The caller owns the stream and must keep it open during enumeration.
    /// </summary>
    public static IEnumerable<byte[]> Read(Stream source, bool twoLevel, CancellationToken token) =>
        Scan(source, twoLevel, token, static bytes => bytes.ToArray());

    /// <summary>Transfer one pooled copy per chunk. The consumer must dispose
    /// each yielded item after its last use, even on early exit or failure.
    /// Disposing the iterator does not reclaim earlier items or close the stream.</summary>
    public static IEnumerable<StreamInput> ReadOwned(Stream source, bool twoLevel, CancellationToken token) =>
        Scan(source, twoLevel, token, StreamInput.Copy);

    // Return the first position after a cut, or -1 when this read ends
    // inside a segment. The preceding 32 bytes are kept across short reads.
    // Hash state is local in the hot loop, never suspended per byte.
    private static int Find(ReadOnlySpan<byte> block, int start, int end, int preceding, ref uint hash)
    {
        uint h = hash;
        int i = start;
        if (preceding < 32)
        {
            int needed = 32 - preceding;
            int stop = Math.Min(end, i + needed);
            for (; i < stop; i++) h = Push(h, block[i]);
            if (i - start < needed) { hash = h; return -1; }
            if ((h & 4095) == 0) { hash = 0; return i; }
        }
        for (; i < end; i++)
        {
            h = Push(h ^ block[i - 32], block[i]);
            if ((h & 4095) == 0) { hash = 0; return i + 1; }
        }
        hash = h;
        return -1;
    }

    // A stable preloaded input can expose independent ranges before the
    // first digest is needed. Coarse cuts reset both rolling histories.
    // Keep only lengths, and materialize a chunk on downstream demand.
    public static IEnumerable<byte[]> Partitioned(MemoryStream source, int workers, CancellationToken token,
        bool sequential = false)
    {
        if (!source.TryGetBuffer(out var input) || input.Offset != 0 || source.Position != 0 || source.CanWrite)
            throw new ArgumentException("Expected a read-only preloaded input starting at offset zero.");
        if (workers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workers));
        var options = new RangeOptions(sequential ? 1 : workers, Batch: Math.Min(workers, 8));
        foreach (var item in RangeExecution.Split(input.AsMemory(), Reset, Cut, 32, options, token))
        {
            if (item.Length > Codec.MaxChunk)
                throw new InvalidDataException("Chunk exceeds the upstream decoder bound.");
            source.Position = item.Offset + item.Length;
            yield return input.AsSpan(item.Offset, item.Length).ToArray();
        }
    }

    private static int Reset(ReadOnlySpan<byte> bytes, CancellationToken token) =>
        bytes.Length <= Jump ? bytes.Length : Jump + Cut(bytes[Jump..], token);

    private static int Cut(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        uint hash = 0;
        for (int cursor = 0; cursor < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            int end = cursor + Math.Min(bytes.Length - cursor, 65536);
            int cut = Find(bytes, cursor, end, cursor, ref hash);
            if (cut >= 0) return cut;
            cursor = end;
        }
        return bytes.Length;
    }

    private static IEnumerable<T> Scan<T>(Stream source, bool twoLevel, CancellationToken token,
        Func<ReadOnlySpan<byte>, T> materialize)
    {
        const int history = 32;
        byte[] block = new byte[history + 65536], partial = [];
        int size = 0, skip = Jump, coarsePrefix = 0;
        uint fine = 0, coarse = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = source.Read(block.AsSpan(history));
            if (count == 0) break;
            int end = history + count;
            int anchor = -1;
            if (twoLevel)
            {
                // There can be at most one coarse cut per read (Jump > block).
                int offset = Math.Min(count, skip);
                skip -= offset;
                if (offset < count)
                {
                    anchor = Find(block, history + offset, end, coarsePrefix, ref coarse);
                    if (anchor < 0) coarsePrefix = Math.Min(32, coarsePrefix + count - offset);
                    else
                    {
                        coarsePrefix = 0;
                        skip = Jump - (end - anchor);
                    }
                }
            }

            int pos = history;
            while (pos < end)
            {
                int stop = anchor > pos ? anchor : end;
                int cut = Find(block, pos, stop, size, ref fine);
                int next = cut < 0 ? stop : cut;
                bool complete = cut >= 0 || next == anchor;
                int length = next - pos;
                int total = size + length;
                if (total > Codec.MaxChunk)
                    throw new InvalidDataException("Chunk exceeds the upstream decoder bound.");
                // A complete in-block segment needs no intermediate copy.
                if (size != 0 || !complete)
                {
                    if (partial.Length < total)
                        Array.Resize(ref partial, Math.Min(Codec.MaxChunk, Math.Max(total, partial.Length * 2)));
                    block.AsSpan(pos, length).CopyTo(partial.AsSpan(size));
                }
                if (complete)
                {
                    token.ThrowIfCancellationRequested();
                    yield return size == 0 ? materialize(block.AsSpan(pos, length))
                        : materialize(partial.AsSpan(0, total));
                    fine = 0;
                    size = 0;
                }
                else size = total;
                pos = next;
            }
            block.AsSpan(count, history).CopyTo(block);
        }
        token.ThrowIfCancellationRequested();
        if (size > 0) yield return materialize(partial.AsSpan(0, size));
    }
}
