// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Give.Bcl;

/// <summary>Visit complete fixed-width byte segments in input order. The visitor
/// borrows each segment only for the call. Returning false stops before any
/// further read or tail validation. Indices and byte offsets start at zero.</summary>
public static class Segments
{
    public const string Contract = "Give.Segments.Fixed.v1";

    /// <summary>Borrow slices directly from the stable caller-owned input.</summary>
    public static void Visit(ReadOnlySpan<byte> input, int width,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token = default)
    {
        Validate(width, visitor, token);
        long index = 0;
        while (!input.IsEmpty)
        {
            if (input.Length < width) throw Incomplete(index, width);
            if (!VisitOne(input[..width], index, visitor, token)) return;
            input = input[width..];
            index = checked(index + 1);
        }
    }

    /// <summary>Read forward from the current position using one reusable segment.
    /// The caller retains the stream. Cancellation is observed around synchronous
    /// reads and visits and cannot interrupt a blocked read.</summary>
    public static void Visit(Stream input, int width,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        Validate(width, visitor, token);
        var buffer = new byte[width];
        long index = 0;
        while (true)
        {
            int filled = 0;
            while (filled < width)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer.AsSpan(filled));
                token.ThrowIfCancellationRequested();
                if (count == 0)
                {
                    if (filled == 0) return;
                    throw Incomplete(index, width);
                }
                if (count < 0 || count > width - filled)
                    throw new InvalidDataException("Stream returned an invalid byte count.");
                filled += count;
            }

            if (!VisitOne(buffer, index, visitor, token)) return;
            index = checked(index + 1);
        }
    }

    private static bool VisitOne(ReadOnlySpan<byte> segment, long index,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool more = visitor(segment, index);
        token.ThrowIfCancellationRequested();
        return more;
    }

    private static void Validate(int width, Func<ReadOnlySpan<byte>, long, bool> visitor,
        CancellationToken token)
    {
        if (width is < 1 or > 1_048_576) throw new ArgumentOutOfRangeException(nameof(width));
        ArgumentNullException.ThrowIfNull(visitor);
        token.ThrowIfCancellationRequested();
    }

    private static InvalidDataException Incomplete(long index, int width) =>
        new(FormattableString.Invariant($"Incomplete segment at byte offset {checked(index * width)}."));
}
