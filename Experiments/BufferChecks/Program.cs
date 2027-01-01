// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text.Json;
using Monad.Runtime;

namespace BufferChecks;

internal static class Program
{
    private const int Max = 64 * 1024 * 1024;

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    private static int Bounds()
    {
        const int top = int.MaxValue;
        BufferKernel never = (_, _) => throw new InvalidOperationException("Preflight invoked a kernel.");
        var valid = new BufferOperation(0, 1, 1, never);
        foreach (int negative in new[] { -1, int.MinValue })
        {
            Reject<InvalidDataException>(() => valid.Bound(negative));
            Reject<InvalidDataException>(() => (valid with { FixedBytes = negative }).Bound(0));
            Reject<InvalidDataException>(() => (valid with { Numerator = negative }).Bound(0));
            Reject<InvalidDataException>(() => (valid with { Denominator = negative }).Bound(0));
        }
        Reject<InvalidDataException>(() => (valid with { Denominator = 0 }).Bound(0));
        Reject<InvalidDataException>(() => (valid with { Invoke = null! }).Bound(0));

        int cases = 0;
        foreach (int fixedBytes in new[] { 0, 20, top - 1, top })
        foreach (int length in new[] { 0, 1, 2, 7, 8, 65536, Max, top - 1, top })
        foreach (int numerator in new[] { 0, 1, 3, 65536, top })
        foreach (int denominator in new[] { 1, 2, 7, 65536, top })
        {
            var operation = new BufferOperation(fixedBytes, numerator, denominator, never);
            long product = (long)length * numerator;
            long expected = fixedBytes + product / denominator + (product % denominator == 0 ? 0 : 1);
            if (expected > top) Reject<InvalidDataException>(() => operation.Bound(length));
            else Check(operation.Bound(length) == expected, "Wrong bound.");
            cases++;
        }
        return cases;
    }

    private static void Lease()
    {
        foreach (int bad in new[] { int.MinValue, -1, Max + 1, int.MaxValue })
        {
            Reject<InvalidDataException>(() => BufferLease.Charge(bad));
            Reject<InvalidDataException>(() => BufferLease.Rent(bad).Dispose());
        }
        Check(BufferLease.Charge(0) == 0 && BufferLease.Charge(1) == 16, "Small bucket.");
        for (int bucket = 16; bucket <= Max; bucket *= 2)
        {
            Check(BufferLease.Charge(bucket) == bucket && BufferLease.Charge(bucket - 1) == bucket, "Bucket edge.");
            if (bucket < Max) Check(BufferLease.Charge(bucket + 1) == bucket * 2, "Bucket crossing.");
        }

        // Simulate a different consumer of the shared pool returning dirty storage.
        var dirty = ArrayPool<byte>.Shared.Rent(257);
        dirty.AsSpan().Fill(0xcc);
        ArrayPool<byte>.Shared.Return(dirty);
        foreach (int length in new[] { 257, 0, 1, 15, 16, 17, 8193, 98304, Max })
        {
            var lease = BufferLease.Rent(length);
            int capacity = lease.Capacity;
            using (lease)
            {
                Check(length <= capacity && capacity <= BufferLease.Charge(length), "Unreserved capacity.");
                Check(lease.Span.Length == length && !lease.Span.ContainsAnyExcept((byte)0), "Dirty or padded span.");
                Reject<IndexOutOfRangeException>(() => lease.Span[length] = 1);
                if (length > 0) lease.Span[^1] = 42;
            }
            lease.Dispose();
            Reject<ObjectDisposedException>(() => _ = lease.Span.Length);
            Check(lease.Capacity == capacity, "Lost capacity metadata.");
        }

        var shared = BufferLease.Rent(31);
        Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 2 }, shared.Dispose, shared.Dispose);
        Reject<ObjectDisposedException>(() => _ = shared.Span.Length);
    }

    private static void Borrow()
    {
        byte[] input = [3, 5, 7];
        var operation = new BufferOperation(9, 1, 1, (source, output) =>
        {
            Check(output.Length == 12, "Pooled padding exposed to kernel.");
            source.CopyTo(output);
            return source.Length;
        });
        BufferDecision decide = projection => projection.Length == 3 ? 9 : 0;
        byte[]? retained = null;
        BufferCommit commit = (tag, payload) =>
        {
            retained = payload.ToArray();
            return tag + payload.Length;
        };
        using (var scratch = BufferLease.Rent(operation.Bound(input.Length)))
        {
            int written = operation.Invoke(input, scratch.Span);
            var prefix = scratch.Span[..written];
            int tag = decide(prefix) != 0 ? 1 : 0;
            Check(commit(tag, prefix) == 4, "Invalid callback payload.");
            scratch.Span.Fill(0xff);
        }
        Check(retained is [3, 5, 7] && input is [3, 5, 7], "Borrow changed retained data.");

        var failed = BufferLease.Rent(16);
        var fault = operation with { Invoke = (_, _) => throw new IOException() };
        Reject<IOException>(() => { using (failed) fault.Invoke(input, failed.Span); });
        Reject<ObjectDisposedException>(() => _ = failed.Span.Length);
    }

    // A FIFO pressure fixture, independent of the ordered-stream scheduler.
    private static object Pressure()
    {
        const int budget = 256 * 1024, count = 4096;
        var queue = new Queue<(BufferLease Lease, int Charge, byte Pattern)>();
        int reserved = 0, actual = 0, peakReserved = 0, peakCapacity = 0, peakItems = 0;
        void Release()
        {
            var (lease, charge, pattern) = queue.Dequeue();
            using (lease)
            {
                Check(!lease.Span.ContainsAnyExcept(pattern), "Active leases overlap.");
                reserved -= charge;
                actual -= lease.Capacity;
            }
        }
        try
        {
            for (int i = 0; i < count; i++)
            {
                int length = i * 7919 % 65537;
                int charge = BufferLease.Charge(length);
                while (reserved + charge > budget) Release();
                reserved += charge;
                var lease = BufferLease.Rent(length);
                byte pattern = (byte)(i % 251 + 1);
                queue.Enqueue((lease, charge, pattern));
                Check(!lease.Span.ContainsAnyExcept((byte)0), "Stale payload.");
                lease.Span.Fill(pattern);
                actual += lease.Capacity;
                Check(actual <= reserved && reserved <= budget, "Pressure budget exceeded.");
                peakReserved = Math.Max(peakReserved, reserved);
                peakCapacity = Math.Max(peakCapacity, actual);
                peakItems = Math.Max(peakItems, queue.Count);
            }
            while (queue.Count > 0) Release();
        }
        finally
        {
            while (queue.TryDequeue(out var item)) item.Lease.Dispose();
        }
        Check(reserved == 0 && actual == 0 && peakItems > 1, "Incomplete drain.");
        return new { count, budget, peakReserved, peakCapacity, peakItems, reserved, actual };
    }

    public static void Main()
    {
        int bounds = Bounds();
        Lease();
        Borrow();
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, bounds, maxLeaseBytes = Max, pressure = Pressure() }));
    }
}
