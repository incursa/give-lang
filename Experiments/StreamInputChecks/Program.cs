// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dedup;
using Monad.Runtime;

internal static class Program
{
    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private static void Reject<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Lifetime()
    {
        foreach (int size in new[] { 0, 1, 16, 17, 65537 })
        {
            var source = new byte[size];
            source.AsSpan().Fill(37);
            var copy = StreamInput.Copy(source);
            int capacity = copy.Capacity;
            Require(copy.Length == size && size <= capacity && capacity <= BufferLease.Charge(size), "Copy charge.");
            source.AsSpan().Clear();
            Require(copy.Span.Length == size && !copy.Span.ContainsAnyExcept((byte)37), "Copy aliases caller.");
            copy.Dispose();
            copy.Dispose();
            Reject<ObjectDisposedException>(() => _ = copy.Span.Length);
            Require(copy.Length == size && copy.Capacity == capacity, "Copy metadata lost.");

            source.AsSpan().Fill(99);
            var borrowed = StreamInput.Borrow(source);
            Require(borrowed.Span.SequenceEqual(source) && (size == 0 || borrowed.Span.Overlaps(source)), "Expected alias.");
            borrowed.Dispose();
            borrowed.Dispose();
            Reject<ObjectDisposedException>(() => _ = borrowed.Span.Length);
            Require(borrowed.Length == size && borrowed.Capacity == size && !source.AsSpan().ContainsAnyExcept((byte)99),
                "Borrowed data or metadata changed.");
        }

        Reject<ArgumentNullException>(() => StreamInput.Borrow(null!));
        const int max = 64 << 20;
        var large = new byte[max + 1];
        Reject<InvalidDataException>(() => StreamInput.Borrow(large).Dispose());
        Reject<InvalidDataException>(() => StreamInput.Copy(large).Dispose());
        using var limit = StreamInput.Copy(large.AsSpan(1));
        Require(limit.Span.Length == max && limit.Capacity == max, "64 MiB should fit.");
    }

    private sealed class Fragments(byte[] source, int limit = 97) : MemoryStream(source)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, limit)]);
    }

    private static void IndexChecks(byte[] data)
    {
        static MemoryStream Open(byte[] bytes) => new(bytes, 0, bytes.Length, false, true);
        static void Verify(byte[] bytes)
        {
            using var reference = Open(bytes);
            var expected = Rabin.Read(reference, true, default).ToArray();
            foreach (int workers in new[] { 1, 2, 8 })
            foreach (bool sequential in new[] { false, true })
            {
                using var source = Open(bytes);
                int index = 0;
                foreach (var item in Rabin.Partitioned(source, workers, default, sequential))
                    Require(item.AsSpan().SequenceEqual(expected[index++]), "Index changed chunk.");
                Require(index == expected.Length && source.Position == bytes.Length, "Incomplete index.");
            }
        }

        Verify([]);
        Verify(data);
        byte[] small = data[..65537];
        using var original = Open(small);
        var baseline = Rabin.Read(original, true, default).ToArray();
        foreach (int limit in new[] { 1, 7, 31, 32, 33, 65535 })
        {
            using var fragmented = new Fragments(small, limit);
            Require(Rabin.Read(fragmented, true, default).SequenceEqual(baseline,
                EqualityComparer<byte[]>.Create((a, b) => a.AsSpan().SequenceEqual(b))), "Short read.");
        }

        // Prevent coarse anchors beyond the 2 MiB jump for more than the
        // index limit. An artificial split at 8 MiB would change fine cuts.
        byte[] longRange = new byte[(8 << 20) + 113];
        new Random(221).NextBytes(longRange);
        uint[] table = new uint[256];
        for (uint x = 0; x < table.Length; ++x)
        {
            ulong v = (ulong)x << 32;
            for (int bit = 39; bit >= 32; --bit)
                if ((v >> bit) != 0) v ^= 0x145c2b6a1UL << (bit - 32);
            table[x] = (uint)v;
        }
        uint h = 0;
        const int jump = 2 << 20;
        for (int i = jump; i < longRange.Length; i++)
        {
            if (i >= jump + 32) h ^= longRange[i - 32];
            h = (h << 8) ^ longRange[i] ^ table[h >> 24];
            if ((h & 4095) == 0) { h ^= 1; longRange[i] ^= 1; }
        }
        Verify(longRange);

        using var hidden = new MemoryStream(data, false);
        Reject<ArgumentException>(() => Rabin.Partitioned(hidden, 1, default).First());
        using var stream = Open(data);
        Reject<ArgumentOutOfRangeException>(() => Rabin.Partitioned(stream, 0, default).First());
        Reject<OperationCanceledException>(() => Rabin.Partitioned(stream, 2, new(true)).First());
        using var stop = new CancellationTokenSource();
        using var items = Rabin.Partitioned(stream, 2, stop.Token).GetEnumerator();
        Require(items.MoveNext(), "Missing indexed item.");
        long position = stream.Position;
        stop.Cancel();
        Reject<OperationCanceledException>(() => items.MoveNext());
        Require(stream.Position == position, "Advanced after cancellation.");
    }

    private static void Transfer()
    {
        using var stop = new CancellationTokenSource();
        using var source = new MemoryStream(new byte[1024]);
        using var reader = Rabin.ReadOwned(source, false, stop.Token).GetEnumerator();
        Require(reader.MoveNext(), "Missing first item.");
        using var first = reader.Current;
        stop.Cancel();
        Reject<OperationCanceledException>(() => reader.MoveNext());
        reader.Dispose();
        Require(source.CanRead && first.Span.Length == 32, "Iterator reclaimed consumer data.");
        source.Position = 0;
        using var canceled = Rabin.ReadOwned(source, true, stop.Token).GetEnumerator();
        Reject<OperationCanceledException>(() => canceled.MoveNext());
        Require(source.Position == 0, "Read despite pre-cancellation.");

        // Yield transfers lifetime even if the consumer stops without advancing.
        using var early = Rabin.ReadOwned(source, false, default).GetEnumerator();
        Require(early.MoveNext(), "Expected an early item.");
        using var retained = early.Current;
        early.Dispose();
        Require(retained.Span.Length == 32 && source.CanRead, "Early disposal invalidated a yielded item.");
    }

    // SHA-256 of little-endian Int32 chunk lengths from the pre-change fc35588 scanner.
    private static int Compare(byte[] source, bool twoLevel, string? expected = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var full = new MemoryStream(source);
        using var legacy = Rabin.Read(full, twoLevel, default).GetEnumerator();
        using var stream = new Fragments(source);
        using var items = Rabin.ReadOwned(stream, twoLevel, default).GetEnumerator();
        Span<byte> size = stackalloc byte[4];
        int offset = 0, count = 0;
        var held = new Queue<(StreamInput Item, int Offset)>();
        void Release()
        {
            var (item, at) = held.Dequeue();
            using (item) Require(item.Span.SequenceEqual(source.AsSpan(at, item.Length)), "Retained chunk changed.");
        }
        try
        {
            while (items.MoveNext())
            {
                var item = items.Current;
                held.Enqueue((item, offset));
                Require(item.Length > 0 && legacy.MoveNext() && item.Span.SequenceEqual(legacy.Current), "Reader mismatch.");
                BinaryPrimitives.WriteInt32LittleEndian(size, item.Length);
                hash.AppendData(size);
                offset += item.Length;
                count++;
                if (held.Count == 64) Release();
            }
            Require(!legacy.MoveNext() && offset == source.Length, "Reader length mismatch.");
            while (held.Count != 0) Release();
        }
        finally
        {
            while (held.TryDequeue(out var row)) row.Item.Dispose();
        }
        if (expected != null) Require(Convert.ToHexString(hash.GetHashAndReset()) == expected, "Old boundaries changed.");
        return count;
    }

    private static byte[] Fixture()
    {
        var result = new byte[5 * 1024 * 1024 + 17];
        uint x = 123456789;
        for (int i = 0; i < result.Length; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            result[i] = unchecked((byte)x);
        }
        return result;
    }

    private static object Allocation(byte[] source)
    {
        // One live chunk. Report bucket capacity summed across items, not peak RSS.
        (int Count, long Total, long Capacity) Scan(bool pooled)
        {
            using var stream = new MemoryStream(source);
            int count = 0;
            long total = 0, capacity = 0;
            if (pooled)
            {
                foreach (var item in Rabin.ReadOwned(stream, false, default))
                    using (item) { count++; total += item.Span.Length; capacity += item.Capacity; }
            }
            else
            {
                foreach (var item in Rabin.Read(stream, false, default))
                    { count++; total += item.Length; capacity += item.Length; }
            }
            return (count, total, capacity);
        }
        var baseline = Scan(false);
        Scan(true);
        var samples = new List<object>();
        for (int i = 0; i < 10; i++)
        {
            bool pooled = i % 4 is 0 or 3;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var result = Scan(pooled);
            long ticks = Stopwatch.GetTimestamp() - start;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Require(result.Count == baseline.Count && result.Total == source.Length, "Incomplete measurement.");
            samples.Add(new { pooled, allocated, ticks, capacity = result.Capacity });
        }
        return new { bytes = source.Length, chunks = baseline.Count, samples };
    }

    public static void Main()
    {
        Lifetime();
        Transfer();
        var data = Fixture();
        IndexChecks(data);
        var zeros = new byte[65536];
        foreach (bool twoLevel in new[] { false, true })
        {
            foreach (int length in new[] { 0, 1, 31, 32, 33, 65535, 65536, 65537, 2097185 })
                Compare(data[..length], twoLevel);
            Require(Compare(zeros, twoLevel) == 2048, "Wrong zero boundaries.");
        }
        int fine = Compare(data, false, "EEBC0271E6067EF30E26D17756B1818CC1A9C45DA2B0A4D16E4033271FB2E184");
        int coarse = Compare(data, true, "8F28D53AA4CB7DB80F770F210C9532F3CAC6D727667A5A84B458854986BA97DC");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, fine, coarse, runtime = Environment.Version.ToString(), hz = Stopwatch.Frequency,
            generated = Allocation(data), zeros = Allocation(zeros)
        }));
    }
}
