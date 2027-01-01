// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.Runtime;

/// <summary>Pure operations shared by generated CIL libraries and the graph hosts.
/// Array operands are borrowed read-only. Validate snapshots arrays at both export boundaries.</summary>
public static class Library
{
    public const int MaxUnits = 1_048_576, MaxLines = 65_536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // ECMAScript WhiteSpace and LineTerminator include FEFF and exclude 0085.
    private static readonly char[] TrimChars =
        ("\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007" +
         "\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff").ToCharArray();

    public static int Validate(int value) => value;

    public static string Validate(string text)
    {
        Utf8Length(text);
        return text;
    }

    public static byte[] Validate(byte[] bytes)
    {
        ByteCount(bytes);
        return (byte[])bytes.Clone();
    }

    public static string[] Validate(string[] lines)
    {
        CheckLines(lines);
        // Validate the snapshot, so callers cannot replace a checked element before the copy.
        var snapshot = (string[])lines.Clone();
        MeasureLines(snapshot);
        return snapshot;
    }

    public static int Length(string text) => Validate(text).Length;

    public static int ByteCount(byte[] bytes)
    {
        if (bytes is null) throw new InvalidDataException("Expected bytes.");
        CheckUnits(bytes.Length);
        return bytes.Length;
    }

    public static int Count(string[] lines)
    {
        MeasureLines(lines);
        return lines.Length;
    }

    public static int ParseInt(string text)
    {
        // Round-trip to exclude a leading +, -0, leading zeros and trailing NUL.
        if (!int.TryParse(Validate(text), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
            FormatInt(value) != text)
            throw new InvalidDataException("Expected canonical signed 32-bit integer.");
        return value;
    }

    public static string FormatInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    public static string FormatLong(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static int CheckedDiv(int a, int b) =>
        a == int.MinValue && b == -1 ? throw new OverflowException() : Div(a, b);

    // Widen before division so MIN / -1 wraps and MIN % -1 returns zero.
    public static int Div(int a, int b) => b == 0 ? throw new InvalidDataException("division by zero")
        : unchecked((int)((long)a / b));

    public static int Mod(int a, int b) => b == 0 ? throw new InvalidDataException("division by zero")
        : (int)((long)a % b);

    public static byte[] Utf8(string text)
    {
        int length = Utf8Length(text);
        CheckUnits(length);
        var result = new byte[length];
        StrictUtf8.GetBytes(text, result);
        return result;
    }

    public static string DecodeUtf8(byte[] bytes)
    {
        if (bytes == null) throw new InvalidDataException("Expected bytes.");
        return DecodeUtf8Span(bytes);
    }

    public static string DecodeUtf8Span(ReadOnlySpan<byte> bytes)
    {
        CheckUnits(bytes.Length);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Invalid UTF-8 bytes.", error);
        }
    }

    public static string Hex(byte[] bytes)
    {
        if (bytes == null) throw new InvalidDataException("Expected bytes.");
        return HexSpan(bytes);
    }

    public static string HexSpan(ReadOnlySpan<byte> bytes)
    {
        CheckUnits(bytes.Length);
        CheckUnits(bytes.Length * 2);
        return Convert.ToHexStringLower(bytes);
    }

    public static byte[] Unhex(string text)
    {
        try { return Convert.FromHexString(Validate(text)); }
        catch (FormatException error)
        {
            throw new InvalidDataException("Expected pairs of hexadecimal digits.", error);
        }
    }

    public static string Base64(byte[] bytes)
    {
        if (bytes == null) throw new InvalidDataException("Expected bytes.");
        return Base64Span(bytes);
    }

    public static string Base64Span(ReadOnlySpan<byte> bytes)
    {
        CheckUnits(bytes.Length);
        CheckUnits((bytes.Length + 2) / 3 * 4);
        return Convert.ToBase64String(bytes);
    }

    public static byte[] Unbase64(string text)
    {
        const string message = "Expected canonical padded Base64.";
        try
        {
            byte[] bytes = Convert.FromBase64String(Validate(text));
            // The decoder alone accepts whitespace and nonzero unused bits in the final quantum.
            if (Convert.ToBase64String(bytes) != text) throw new InvalidDataException(message);
            return bytes;
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(message, error);
        }
    }

    public static string[] SplitLines(string text)
    {
        var parts = Validate(text).Split(["\r\n", "\r", "\n"], MaxLines + 1, StringSplitOptions.None);
        CheckLines(parts);
        return parts;
    }

    public static string Trim(string text) => Validate(text).Trim(TrimChars);

    public static string[] TrimLines(string[] lines)
    {
        var result = new string[Count(lines)];
        for (int i = 0; i < result.Length; i++) result[i] = lines[i].Trim(TrimChars);
        return result;
    }

    public static string[] NonEmpty(string[] lines)
    {
        MeasureLines(lines);
        int count = 0;
        foreach (string line in lines)
            if (line.Length != 0) count++;
        var result = new string[count];
        int index = 0;
        foreach (string line in lines)
            if (line.Length != 0) result[index++] = line;
        return result;
    }

    public static string[] Distinct(string[] lines)
    {
        MeasureLines(lines);
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in lines) remaining.Add(line);
        // Fill one exact-size result in first-occurrence order.
        var result = new string[remaining.Count];
        int index = 0;
        foreach (string line in lines)
            if (remaining.Remove(line)) result[index++] = line;
        return result;
    }

    public static string[] Sort(string[] lines)
    {
        var result = Validate(lines);
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }

    public static string[] Reverse(string[] lines)
    {
        var result = Validate(lines);
        Array.Reverse(result);
        return result;
    }

    public static string JoinLines(string[] lines)
    {
        int units = MeasureLines(lines);
        CheckUnits(units + Math.Max(0, lines.Length - 1));
        return string.Join('\n', lines);
    }

    public static string Concat(string left, string right)
    {
        CheckUnits(Length(left) + Length(right));
        return left + right;
    }

    public static byte[] ConcatBytes(byte[] left, byte[] right)
    {
        CheckUnits(ByteCount(left) + ByteCount(right));
        return [.. left, .. right];
    }

    public static string[] AppendLines(string[] left, string[] right)
    {
        CheckUnits(MeasureLines(left) + MeasureLines(right));
        CheckLineCount(left.Length + right.Length);
        return [.. left, .. right];
    }

    private static int Utf8Length(string text)
    {
        if (text is null) throw new InvalidDataException("Expected text.");
        CheckUnits(text.Length);
        try { return StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException("Invalid UTF-16 text.", error);
        }
    }

    private static int MeasureLines(string[] lines)
    {
        CheckLines(lines);
        int units = 0;
        foreach (var line in lines)
        {
            units += Length(line);
            CheckUnits(units);
        }
        return units;
    }

    private static void CheckUnits(int count)
    {
        if (count > MaxUnits)
            throw new InvalidDataException($"Value exceeds {MaxUnits} units.");
    }

    private static void CheckLines(string[] lines)
    {
        if (lines is null) throw new InvalidDataException("Expected lines.");
        CheckLineCount(lines.Length);
    }

    private static void CheckLineCount(int count)
    {
        if (count > MaxLines)
            throw new InvalidDataException($"Value exceeds {MaxLines} lines.");
    }
}
