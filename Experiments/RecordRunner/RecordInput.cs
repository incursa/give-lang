// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static class RecordInput
{
    // The process boundary accepts one value. Collection streams keep their own
    // framing rules. A nullary entry never opens or waits for stdin.
    public static object? Read(string? kind, string path)
    {
        if (kind == null) return null;
        using var stream = path == "-" ? Console.OpenStandardInput() : File.OpenRead(path);
        return Read(kind, stream);
    }

    internal static object Read(string kind, Stream stream)
    {
        var buffer = new byte[Library.MaxUnits + 1];
        int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length == buffer.Length) throw new InvalidDataException("Scalar input exceeds 1 MiB.");
        if (kind == "bytes") return buffer[..length];
        if (kind.StartsWith("record.", StringComparison.Ordinal))
        {
            var value = JsonElement.Parse(buffer.AsSpan(0, length), new JsonDocumentOptions
            {
                AllowDuplicateProperties = false, MaxDepth = 2 * RecordLayout.MaxDepth + 1
            });
            return ScalarJson.ReadRecord(value, RecordLayout.Parse(kind));
        }
        var text = new System.Text.UTF8Encoding(false, true).GetString(buffer, 0, length);
        var digits = text.AsSpan().Trim(" \r\n\t");
        if (kind is "int" or "long" && digits.Contains('\0'))
            throw new InvalidDataException("Invalid decimal input.");
        return kind switch
        {
            "bool" when digits.SequenceEqual("true") => true,
            "bool" when digits.SequenceEqual("false") => false,
            "bool" => throw new InvalidDataException("Expected true or false."),
            "text" => text,
            "lines" => Library.SplitLines(text),
            _ when Integral.Extended(kind) => Integral.Read(kind, kind == "char" ? text : digits.ToString()),
            "int" when int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i) => i,
            "long" when long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l) => l,
            _ => throw new InvalidDataException($"Expected a signed decimal {kind}.")
        };
    }
}
