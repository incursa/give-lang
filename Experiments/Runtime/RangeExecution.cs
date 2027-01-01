// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace Monad.Runtime;

/// <summary>Length of the next nonempty prefix. Borrowed bytes are stable until return.</summary>
public delegate int PrefixLength(ReadOnlySpan<byte> bytes, CancellationToken token);
public readonly record struct ByteSlice(int Offset, int Length);
public sealed record RangeOptions(int Workers, int IndexBytes = 16 << 20, int Batch = 8);

/// <summary>Enumerate record offsets from a stable snapshot. Only reset boundaries
/// permit independent work. The caller owns the input until enumeration ends.
/// Providers must be total and pure. Indexing can discover invalid provider
/// output ahead of demand. Previously yielded records cannot be rolled back.</summary>
public static class RangeExecution
{
    public static IEnumerable<ByteSlice> Split(ReadOnlyMemory<byte> input, PrefixLength reset,
        PrefixLength cut, int minimum, RangeOptions options, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reset);
        ArgumentNullException.ThrowIfNull(cut);
        ArgumentNullException.ThrowIfNull(options);
        if (minimum < 1 || options.Workers is < 1 or > 256 || options.Batch is < 1 or > 256 ||
            options.IndexBytes is < 0 or > (64 << 20))
            throw new ArgumentOutOfRangeException(nameof(options));
        return Enumerate();

        int Check(PrefixLength operation, int offset, int available, int min)
        {
            token.ThrowIfCancellationRequested();
            int length = operation(input.Span.Slice(offset, available), token);
            token.ThrowIfCancellationRequested();
            if (length <= 0 || length > available || (length < min && length != available))
                throw new InvalidDataException("Invalid range boundary or undersized interior record.");
            return length;
        }

        IEnumerable<ByteSlice> Records(ByteSlice region)
        {
            int end = region.Offset + region.Length;
            for (int cursor = region.Offset; cursor < end;)
            {
                int length = Check(cut, cursor, end - cursor, minimum);
                yield return new(cursor, length);
                cursor += length;
            }
        }

        IEnumerable<ByteSlice> Enumerate()
        {
            token.ThrowIfCancellationRequested();
            var trace = TraversalTrace.Current;
            var batch = new List<Segment>(options.Batch);
            int cursor = 0, ordinal = 0;
            ByteSlice pending = default;
            while (cursor < input.Length)
            {
                int reserved = 0;
                long acquired = trace?.Now ?? 0;
                try
                {
                    while (cursor < input.Length && batch.Count < options.Batch)
                    {
                        if (pending.Length == 0)
                            pending = new(cursor, Check(reset, cursor, input.Length - cursor, 1));
                        long bytes = sizeof(int) * (1L + (pending.Length - 1) / minimum);
                        if (bytes > options.IndexBytes || BufferLease.Charge((int)bytes) > options.IndexBytes - reserved)
                            break;
                        var lease = BufferLease.Rent((int)bytes);
                        batch.Add(new(ordinal++, pending, lease));
                        reserved += lease.Capacity;
                        cursor += pending.Length;
                        pending = default;
                    }
                    if (batch.Count == 0)
                    {
                        // An index is optional. Never split a region to fit the budget.
                        long start = trace?.Now ?? 0;
                        int count = 0;
                        foreach (var record in Records(pending)) { count++; yield return record; }
                        trace?.Record("stream", ordinal++, pending.Offset, pending.Length, count, 0, start);
                        cursor += pending.Length;
                        pending = default;
                        continue;
                    }
                    var counts = CollectionExecution.Map(batch, item =>
                    {
                        long start = trace?.Now ?? 0;
                        int n = 0;
                        var index = item.Lengths;
                        foreach (var record in Records(item.Region)) index[n++] = record.Length;
                        trace?.Record("index", item.Ordinal, item.Region.Offset, item.Region.Length,
                            n, item.Buffer.Capacity, start);
                        return n;
                    }, options.Workers, token);
                    for (int i = 0; i < batch.Count; i++)
                    {
                        var item = batch[i];
                        int offset = item.Region.Offset;
                        for (int j = 0; j < counts[i]; j++)
                        {
                            token.ThrowIfCancellationRequested();
                            int length = item.Lengths[j];
                            yield return new(offset, length);
                            offset += length;
                        }
                    }
                }
                finally
                {
                    foreach (var item in batch) item.Buffer.Dispose();
                    if (batch.Count > 0)
                        trace?.Record("lease", batch[0].Ordinal, batch[0].Region.Offset,
                            cursor - batch[0].Region.Offset, batch.Count, reserved, acquired);
                    batch.Clear();
                }
            }
            token.ThrowIfCancellationRequested();
        }
    }

    private sealed record Segment(int Ordinal, ByteSlice Region, BufferLease Buffer)
    {
        public Span<int> Lengths => MemoryMarshal.Cast<byte, int>(Buffer.Span);
    }
}
