// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace Give.Bcl;

/// <summary>Visit borrowed payloads in order. Each packet starts with an unsigned
/// little-endian 32-bit byte count from zero through width, inclusive. Returning
/// false stops before the next header. Indices and offsets start at zero.</summary>
public static class Packets
{
    public const string Contract = "Give.Segments.Packets.v1";
    private const int HeaderSize = sizeof(uint);

    /// <summary>Borrow the caller's stable storage for the duration of each visit.</summary>
    public static void Visit(ReadOnlySpan<byte> input, int width,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token = default)
    {
        Validate(width, visitor, token);
        long index = 0;
        int offset = 0;
        while (offset < input.Length)
        {
            var header = input.Slice(offset, Math.Min(HeaderSize, input.Length - offset));
            int length = PayloadLength(header, width, offset);
            offset = checked(offset + HeaderSize);
            if (length > input.Length - offset)
                throw Incomplete("payload", offset, input.Length - offset);
            if (!VisitOne(input.Slice(offset, length), index, visitor, token)) return;
            offset = checked(offset + length);
            index = checked(index + 1);
        }
    }

    /// <summary>Read forward from the current position without seeking or closing
    /// the stream. Reuse one bounded buffer. A synchronous read must return before
    /// cancellation can be observed.</summary>
    public static void Visit(Stream input, int width,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        Validate(width, visitor, token);
        Span<byte> header = stackalloc byte[HeaderSize];
        byte[] buffer = [];
        long index = 0, offset = 0;
        while (true)
        {
            int count = Fill(input, header, token);
            if (count == 0) return;
            int length = PayloadLength(header[..count], width, offset);
            offset = checked(offset + HeaderSize);
            if (length > buffer.Length) buffer = new byte[width];
            var payload = buffer.AsSpan(0, length);
            count = Fill(input, payload, token);
            if (count != length) throw Incomplete("payload", offset, count);
            if (!VisitOne(payload, index, visitor, token)) return;
            offset = checked(offset + length);
            index = checked(index + 1);
        }
    }

    private static int Fill(Stream input, Span<byte> field, CancellationToken token)
    {
        int filled = 0;
        while (filled < field.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = input.Read(field[filled..]);
            token.ThrowIfCancellationRequested();
            if (count == 0) break;
            if (count < 0 || count > field.Length - filled)
                throw new InvalidDataException("Stream returned an invalid byte count.");
            filled += count;
        }
        return filled;
    }

    private static int PayloadLength(ReadOnlySpan<byte> header, int width, long offset)
    {
        if (header.Length != HeaderSize) throw Incomplete("header", offset, header.Length);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > width)
            throw new InvalidDataException(FormattableString.Invariant(
                $"Packet length {length} exceeds maximum {width} at byte offset {offset}."));
        return checked((int)length);
    }

    private static bool VisitOne(ReadOnlySpan<byte> payload, long index,
        Func<ReadOnlySpan<byte>, long, bool> visitor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool more = visitor(payload, index);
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

    private static InvalidDataException Incomplete(string field, long offset, int count) =>
        new(FormattableString.Invariant(
            $"Incomplete packet {field} at byte offset {offset}. EOF at byte offset {checked(offset + count)}."));
}
