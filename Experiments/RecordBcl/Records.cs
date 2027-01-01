// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Give.Bcl;

/// <summary>Stateless prefix lengths and single-record decoders over borrowed bytes.</summary>
public static class Records
{
    public static int NextLine(ReadOnlySpan<byte> data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int lf = data.IndexOf((byte)'\n');
        return lf < 0 ? data.Length : lf + 1;
    }

    public static int NextBlock(ReadOnlySpan<byte> data, CancellationToken token)
    {
        // The first eligible LF is at offset 32768, not the end of the skipped prefix.
        int skip = Math.Min(32768, data.Length);
        return skip + NextLine(data[skip..], token);
    }

    public static int Status(ReadOnlySpan<byte> record)
    {
        var bytes = Payload(record);
        if (bytes.Length < 3 || bytes[0] is < (byte)'1' or > (byte)'5' ||
            !IsDigit(bytes[1]) || !IsDigit(bytes[2]) ||
            (bytes.Length > 3 && bytes[3] != ' '))
            throw new InvalidDataException("Expected 100..599.");

        return (bytes[0] - '0') * 100 + (bytes[1] - '0') * 10 + (bytes[2] - '0');
    }

    public static int Int32(ReadOnlySpan<byte> record)
    {
        var bytes = Payload(record);
        if (bytes.SequenceEqual("0"u8)) return 0;

        bool negative = bytes.StartsWith("-"u8);
        var digits = negative ? bytes[1..] : bytes;
        if (digits.Length is < 1 or > 10 || digits[0] == '0')
            throw InvalidInteger();

        // Ten decimal digits fit in a long, including the magnitude of int.MinValue.
        long magnitude = 0;
        foreach (byte digit in digits)
        {
            if (!IsDigit(digit)) throw InvalidInteger();
            magnitude = magnitude * 10 + (digit - '0');
        }
        long value = negative ? -magnitude : magnitude;
        if (value is < int.MinValue or > int.MaxValue) throw InvalidInteger();
        return (int)value;
    }

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static InvalidDataException InvalidInteger() =>
        new("Expected a canonical signed 32-bit decimal integer.");

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> record)
    {
        if (record.EndsWith("\n"u8)) record = record[..^1];
        if (record.EndsWith("\r"u8)) record = record[..^1];
        return record;
    }
}
