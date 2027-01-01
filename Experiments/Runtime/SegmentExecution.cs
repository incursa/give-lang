// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Runtime;

/// <summary>A synchronous versioned provider. The visitor borrows the slice
/// for one call. Returning false terminates the source without lookahead.</summary>
public sealed record SegmentSource(string Contract,
    Action<int, Func<ReadOnlySpan<byte>, long, bool>, CancellationToken> Visit);

/// <summary>Generated and interpreted rules share one ordered publication driver.
/// Width is exact for fixed frames and the payload maximum for packets. Length
/// -1 selects the entire payload. Limit -1 means no Take.</summary>
public sealed class SegmentRules(string contract, int width, int offset, int length, bool lengths,
    int limit, Func<int, int>? predicate, Func<int, int>[] stages, uint filters)
{
    public long[][] Run(SegmentSource source, CancellationToken token)
    {
        var output = new List<long[]>();
        Visit(source, token, (index, value) => output.Add([index, value]));
        return output.ToArray();
    }

    /// <summary>Publish an ordered prefix. A normal callback return acknowledges
    /// the pair. No retry or rollback. An exception stops subsequent publication.</summary>
    public int Visit(SegmentSource source, CancellationToken token, Action<long, long> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        bool packets = contract == "Give.Segments.Packets.v1";
        if (source?.Visit == null || source.Contract != contract || (!packets && contract != "Give.Segments.Fixed.v1") ||
            width is < 1 or > 1_048_576 || limit < -1 || stages == null || stages.Length > 32 ||
            offset < 0 || length < -1 || (length == -1 ? offset != 0 : (long)offset + length > width) ||
            (lengths && predicate != null) || stages.Any(f => f == null) ||
            (stages.Length < 32 && (filters >> stages.Length) != 0))
            throw new InvalidDataException("Invalid segment binding.");
        token.ThrowIfCancellationRequested();
        if (limit == 0) return 0;
        int emitted = 0;
        long next = 0;
        int Reduce(BorrowedBytes payload)
        {
            var selected = length < 0 ? payload : payload.Slice(offset, length);
            int count = selected.Length;
            if (lengths) return count;
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                byte sample = selected[i];
                total = checked(total + (predicate == null ? sample : predicate(sample) != 0 ? 1 : 0));
            }
            return total;
        }

        Func<BorrowedBytes, int> reduce = Reduce;
        bool Accept(ReadOnlySpan<byte> slice, long index)
        {
            token.ThrowIfCancellationRequested();
            if (index != next || (packets ? slice.Length > width : slice.Length != width) || emitted == limit)
                throw new InvalidDataException("Segment provider violated its contract.");
            next = checked(next + 1);
            if (length >= 0 && length > slice.Length - offset)
                throw new InvalidDataException($"Slice exceeds payload at segment {index}.");
            int value = BorrowedBytes.With(slice, reduce);
            for (int i = 0; i < stages.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                int result = stages[i](value);
                if ((filters & (1u << i)) == 0) value = result;
                else if (result == 0) return true;
            }
            token.ThrowIfCancellationRequested();
            if (emitted == 1_048_576)
                throw new InvalidDataException("Segment result exceeds 1048576 pairs.");
            publish(index, value);
            emitted++;
            token.ThrowIfCancellationRequested();
            return emitted != limit;
        }
        source.Visit(width, Accept, token);
        token.ThrowIfCancellationRequested();
        return emitted;
    }
}

// Preserve the entry point used by previously emitted v1 assemblies.
public static class SegmentExecution
{
    public static long[][] Run(SegmentSource source, CancellationToken token, string contract, int width,
        int limit, Func<int, int>? predicate, Func<int, int>[] stages, uint filters) =>
        new SegmentRules(contract, width, 0, -1, false, limit, predicate, stages, filters).Run(source, token);
}
