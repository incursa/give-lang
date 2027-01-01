// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace BatchPilot;

internal sealed record Row(int Line, string? Id, string? Error, string Sku = "", int Quantity = 0, string Zone = "");

internal static class Intake
{
    internal const int MaxBytes = 1_048_576, MaxRows = 10_000;
    private static readonly string[] Header = ["order_id", "customer", "sku", "quantity", "zone"];

    internal static async Task<List<Row>> ReadAsync(Stream csv, CancellationToken token)
    {
        var bytes = new byte[MaxBytes + 1];
        int count = await csv.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (count > MaxBytes) throw new InvalidDataException("CSV exceeds 1 MiB.");
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes, 0, count); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Expected UTF-8 CSV.", ex); }

        using var reader = new StringReader(text.StartsWith('\uFEFF') ? text[1..] : text);
        if (reader.ReadLine() is not { } header || Fields(header) is not { } names || !names.SequenceEqual(Header))
            throw new InvalidDataException("Expected header order_id,customer,sku,quantity,zone.");

        var rows = new List<Row>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int line = 1;
        while (reader.ReadLine() is { } record)
        {
            token.ThrowIfCancellationRequested();
            line++;
            if (string.IsNullOrWhiteSpace(record)) continue;
            if (rows.Count == MaxRows) throw new InvalidDataException("CSV exceeds 10000 orders.");
            rows.Add(Parse(record, line, ids));
        }
        return rows;
    }

    // One physical line per order keeps a bad quote from consuming later orders.
    private static string[]? Fields(string record)
    {
        if (record.Length > 4096) return null;
        using var parser = new TextFieldParser(new StringReader(record))
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true
        };
        parser.SetDelimiters(",");
        try { return parser.ReadFields(); }
        catch (MalformedLineException) { return null; }
    }

    private static Row Parse(string record, int line, HashSet<string> ids)
    {
        if (Fields(record) is not [var id, var customer, var sku, var quantity, var zone])
            return new(line, null, "invalid_csv");
        if (id.Length is 0 or > 40 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return new(line, null, "invalid_id");
        // Claim IDs before parallel work so the first occurrence wins even on failure.
        if (!ids.Add(id)) return new(line, id, "duplicate_id");
        if (customer.Length is 0 or > 100 || customer.Any(char.IsControl))
            return new(line, id, "invalid_customer");
        if (sku.Length is 0 or > 32 || !sku.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '-'))
            return new(line, id, "invalid_sku");
        if (!int.TryParse(quantity, NumberStyles.None, CultureInfo.InvariantCulture, out int units)
            || units is < 1 or > 999 || units.ToString(CultureInfo.InvariantCulture) != quantity)
            return new(line, id, "invalid_quantity");
        if (zone is not ("pickup" or "local" or "rural")) return new(line, id, "invalid_zone");
        return new(line, id, null, sku, units, zone);
    }
}
