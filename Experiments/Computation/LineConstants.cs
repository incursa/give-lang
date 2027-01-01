// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Monad.Computation;

/// <summary>An ordered snapshot of strings. Each item has a four-byte
/// little-endian UTF-8 length. There is no delimiter or normalization.</summary>
public static class LineConstants
{
    public const int MaxItems = 65_536;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static ByteConstant Encode(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var buffer = new ArrayBufferWriter<byte>();
        int count = 0;
        try
        {
            foreach (string text in values)
            {
                if (++count > MaxItems) throw new InvalidDataException($"A lines constant exceeds {MaxItems} items.");
                if (text == null) throw new InvalidDataException("Expected a string in a lines constant.");
                int remaining = TextConstants.MaxBodyBytes - buffer.WrittenCount - 4;
                int length = text.Length > remaining ? text.Length : Utf8.GetByteCount(text);
                if (length > remaining)
                    throw new InvalidDataException($"A lines constant exceeds {TextConstants.MaxBodyBytes} encoded bytes.");
                var item = buffer.GetSpan(length + 4);
                BinaryPrimitives.WriteInt32LittleEndian(item, length);
                Utf8.GetBytes(text, item[4..]);
                buffer.Advance(length + 4);
            }
        }
        catch (EncoderFallbackException e)
        {
            throw new InvalidDataException($"Invalid Unicode in lines item {count}.", e);
        }
        return new(buffer.WrittenSpan);
    }

    internal static int Validate(ByteConstant payload)
    {
        ReadOnlySpan<byte> remaining = payload.Span;
        int count = 0;
        while (!remaining.IsEmpty)
        {
            if (++count > MaxItems) throw new InvalidDataException($"A lines constant exceeds {MaxItems} items.");
            if (remaining.Length < 4) throw new InvalidDataException($"Incomplete length of lines item {count}.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(remaining);
            remaining = remaining[4..];
            if (length > remaining.Length) throw new InvalidDataException($"Truncated lines item {count}.");
            if (!System.Text.Unicode.Utf8.IsValid(remaining[..(int)length]))
                throw new InvalidDataException($"Invalid UTF-8 in lines item {count}.");
            remaining = remaining[(int)length..];
        }
        return count;
    }

    /// <summary>Return a detached array. Mutating the result cannot change
    /// any other use of the immutable model.</summary>
    public static string[] Decode(ByteConstant payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var items = new string[Validate(payload)];
        var remaining = payload.Span;
        for (int i = 0; i < items.Length; i++)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(remaining);
            items[i] = Utf8.GetString(remaining.Slice(4, length));
            remaining = remaining[(length + 4)..];
        }
        return items;
    }
}
