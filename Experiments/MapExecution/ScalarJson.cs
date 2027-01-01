// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Owned scalar values at JSON boundaries. Integers and bits use
/// decimal strings. Characters use one Unicode scalar. The plan supplies the record type and field order.</summary>
public static class ScalarJson
{
    // Two objects per level plus a possible outcome wrapper and lines array.
    public const int MaxDepth = 2 * RecordLayout.MaxDepth + 2;

    public static object? Publish(object? item) => item switch
    {
        PublishedRecord record => new { type = record.Type,
            fields = record.Fields.ToDictionary(pair => pair.Key, pair => Publish(pair.Value)) },
        PublishedResult r => new { ok = r.Ok, error = r.Error, value = Publish(r.Value) },
        PublishedOption o => new { hasValue = o.HasValue, value = Publish(o.Value) },
        int i => (object)i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        _ when item != null && Integral.ExtendedType(item) != null => Integral.Format(item),
        _ => item
    };

    public static PublishedRecord ReadRecord(JsonElement document, RecordLayout layout)
    {
        if (document.ValueKind != JsonValueKind.Object || document.EnumerateObject().Count() != 2 ||
            !document.TryGetProperty("type", out var name) || name.GetString() != layout.Name ||
            !document.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object ||
            fields.EnumerateObject().Count() != layout.Fields.Length)
            throw new InvalidDataException("Expected the declared record type and exact field set.");
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in layout.Fields)
        {
            if (!fields.TryGetProperty(field.Name, out var value))
                throw new InvalidDataException("Expected the declared record type and exact field set.");
            result.Add(field.Name, field.Child != null ? ReadRecord(value, field.Child) : ReadValue(value, field.Type));
        }
        return new(layout.Name, result);
    }

    public static object ReadValue(JsonElement value, string type)
    {
        static string Text(JsonElement e) => e.GetString() ?? throw new InvalidDataException("Null record field.");
        string Number()
        {
            string text = Text(value);
            if (text.Contains('\0')) throw new InvalidDataException("Invalid record number.");
            return text;
        }
        return type switch
        {
            "bool" => value.GetBoolean(),
            "int" => (object)int.Parse(Number(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            "long" => long.Parse(Number(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            "bytes" => value.GetBytesFromBase64(),
            "text" => Text(value),
            "lines" => value.EnumerateArray().Select(Text).ToArray(),
            _ when Integral.Extended(type) => Integral.Read(type, Text(value)),
            _ => throw new InvalidDataException("Unknown scalar field type.")
        };
    }
}
