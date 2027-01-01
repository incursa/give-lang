// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Resources reserved by the checked entry scheduler. Counts describe
/// work in the checked model, independent of native code or CLR object sizes.</summary>
public readonly record struct CheckedWork(long Slots, long Iterations, long DataBytes);

/// <summary>A policy refusal is never a Give value failure.</summary>
public sealed class CheckedWorkLimitException(string resource, long limit)
    : InvalidOperationException($"The {resource} limit of {limit} is exhausted.")
{
    public string Resource { get; } = resource;
    public long Limit { get; } = limit;
}

/// <summary>A meter for a sequential group of checked calls. Repeatedly
/// charging a cached result must have the same cost as recomputing it.</summary>
public sealed class CheckedWorkMeter
{
    public CheckedWork Limit { get; }
    public CheckedWork Used { get; private set; }

    /// <summary>Highest data allowance needed since the start of this group.
    /// A checked operation can reserve space and then fail before producing
    /// a value. Its caller may recover without spending the reservation.</summary>
    public long DataPeak { get; private set; }

    /// <summary>Start a measurement at the current debit. This resets no budget.</summary>
    public void ResetDataPeak() => DataPeak = Used.DataBytes;

    public long OutputLimit { get; }
    public long PayloadLimit { get; }
    public long OutputUsed { get; private set; }

    public CheckedWorkMeter(CheckedWork limit, long outputLimit = long.MaxValue,
        long payloadLimit = long.MaxValue)
    {
        if (outputLimit < 0) throw new ArgumentOutOfRangeException(nameof(outputLimit));
        if (payloadLimit < 0) throw new ArgumentOutOfRangeException(nameof(payloadLimit));
        OutputLimit = outputLimit;
        PayloadLimit = payloadLimit;
        Check(limit);
        Limit = limit;
    }

    private static void Check(CheckedWork work)
    {
        if (work.Slots < 0 || work.Iterations < 0 || work.DataBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(work), "Work counts must be nonnegative.");
    }

    public void Charge(CheckedWork cost)
    {
        Check(cost);
        if (cost.Slots > Limit.Slots - Used.Slots)
            throw new CheckedWorkLimitException("slot", Limit.Slots);
        if (cost.Iterations > Limit.Iterations - Used.Iterations)
            throw new CheckedWorkLimitException("iteration", Limit.Iterations);
        EnsureDataSpace(cost.DataBytes);
        Used = new(Used.Slots + cost.Slots, Used.Iterations + cost.Iterations, Used.DataBytes + cost.DataBytes);
    }

    public void Publish(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (bytes > OutputLimit - OutputUsed)
            throw new CheckedWorkLimitException("output byte", OutputLimit);
        OutputUsed += bytes;
    }

    // A sequence has an ordered length per item, even if every item is
    // empty. Charge logical data independently of platform pointer sizes.
    private static long Size(object? value)
    {
        if (value is byte[] data) return data.Length;
        if (value is OwnedColumn.Snapshot column) return column.Length;
        if (value is string text) return System.Text.Encoding.UTF8.GetByteCount(text);
        if (value is not string[] lines) return 0;
        long bytes = 4L * lines.Length;
        foreach (string line in lines) bytes += System.Text.Encoding.UTF8.GetByteCount(line);
        return bytes;
    }

    internal void Output(string type, object? value, ref long payload)
    {
        long size = type switch
        {
            "text" or "bytes" or "lines" => Size(value),
            "bool" or "bit" or "sbyte" or "byte" => 1,
            "short" or "ushort" => 2,
            "long" or "ulong" => 8,
            "int" or "uint" or "char" => 4,
            _ => throw new InvalidDataException($"Unknown output type '{type}'.")
        };
        if (type is "text" or "bytes" or "lines")
        {
            if (size > PayloadLimit - payload)
                throw new CheckedWorkLimitException("result payload byte", PayloadLimit);
            payload += size;
        }
        Publish(size);
    }

    // Charge results as well as linear input scans. Aliases and constant
    // time byte offsets only forward data. Work under a false guard is free.
    internal void Produced(object? value) => ChargeData(Size(value));

    internal void ChargeData(long bytes)
    {
        if (bytes != 0) Charge(new(0, 0, bytes));
    }

    internal void Inspect(string op, object? x, object? y, long? measuredInput = null)
    {
        if (op is "ByteCount" or "ByteAt" or "Slice" or "Copy") return;
        long bytes = (measuredInput ?? Size(x)) + Size(y);
        ChargeData(bytes);
        // Test known output sizes before allocating. Only a successful
        // producer is debited for the result. Scans above count on faults.
        long required = op switch
        {
            "Utf8" or "Concat" or "ConcatBytes" or "AppendLines" or "ReplaceByte" or
                "Reverse" or "Sort" => bytes,
            "Byte" => 1,
            "Retain" when x is ReadOnlyMemory<byte> view => view.Length,
            "DecodeUtf8" when x is byte[] raw => DecodedSize(raw),
            "Unhex" when x is string hex => HexSize(hex),
            "Unbase64" when x is string encoded => Base64Size(encoded),
            "SplitLines" when x is string input => LineSize(input, bytes),
            "JoinLines" when x is string[] lines => bytes - 4L * lines.Length + Math.Max(0, lines.Length - 1),
            "TrimLines" when x is string[] lines => 4L * lines.Length,
            "Hex" => 2 * bytes,
            "Base64" => 4 * ((bytes + 2) / 3),
            _ => 0
        };
        EnsureDataSpace(required);
    }

    // UTF-8 preserves CR and LF as one byte each. CRLF is one boundary.
    // A final separator still contributes an empty item to SplitLines.
    private static long LineSize(string text, long bytes)
    {
        long result = bytes + 4;
        for (int i = 0; i < text.Length; ++i)
        {
            if (text[i] is not ('\n' or '\r')) continue;
            result += 3;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                result--;
                i++;
            }
        }
        return result;
    }

    // A failed decoder returns no payload. Reject malformed encodings
    // without allocating an output or hiding the value fault with a quota.
    public static int Base64Size(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        int padding = text.EndsWith("==", StringComparison.Ordinal) ? 2 : text.EndsWith('=') ? 1 : 0;
        if (text.Length % 4 != 0 || text.AsSpan().ContainsAny(" \r\n\t") ||
            !System.Buffers.Text.Base64.IsValid(text, out int bytes) ||
            padding != 0 && (alphabet.IndexOf(text[^(padding + 1)]) & (padding == 2 ? 15 : 3)) != 0)
            throw new InvalidDataException("Expected canonical padded Base64.");
        return bytes;
    }

    public static int HexSize(string text)
    {
        if ((text.Length & 1) != 0 || text.AsSpan().ContainsAnyExcept("0123456789abcdefABCDEF"))
            throw new InvalidDataException("Expected pairs of hexadecimal digits.");
        return text.Length / 2;
    }

    public static int DecodedSize(ReadOnlySpan<byte> bytes) =>
        System.Text.Unicode.Utf8.IsValid(bytes) ? bytes.Length : throw new InvalidDataException("Invalid UTF-8 bytes.");

    public void EnsureDataSpace(long length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (length > Limit.DataBytes - Used.DataBytes)
            throw new CheckedWorkLimitException("data byte", Limit.DataBytes);
        DataPeak = Math.Max(DataPeak, Used.DataBytes + length);
    }
}
