// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Bcl = Monad.Runtime.Library;

namespace Monad.Library;

// JSON belongs only at the command boundary. A record has the qualified
// name of its declaration. Its children follow that declaration recursively.
// Neither an application nor a test can supply a private column encoding.
internal static class ComponentValues
{
    internal const int MaxBytes = 16 << 20;
    private const int Depth = ScalarJson.MaxDepth + 4;

    internal static JsonElement Load(string path, bool stdin = false)
    {
        using var stream = stdin && path == "-" ? Console.OpenStandardInput() : File.OpenRead(path);
        using var data = new MemoryStream();
        byte[] chunk = new byte[16384];
        int size;
        while ((size = stream.Read(chunk)) != 0)
        {
            if (size > MaxBytes - data.Length) throw new InvalidDataException("Component input exceeds 16 MiB.");
            data.Write(chunk, 0, size);
        }
        return Parse(data.GetBuffer().AsSpan(0, (int)data.Length));
    }

    internal static JsonElement Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Component input exceeds 16 MiB.");
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        // The document reader can postpone string decoding until a field
        // comparison or duplicate-name check. Reject invalid text here,
        // before it can escape as a runtime error in a later saved case.
        if (!System.Text.Unicode.Utf8.IsValid(bytes))
            throw new InvalidDataException("Invalid UTF-8 in component input.");
        try
        {
            if (bytes.IndexOf("\\ud"u8) >= 0 || bytes.IndexOf("\\uD"u8) >= 0)
            {
                var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Depth });
                while (reader.Read())
                    if (reader.ValueIsEscaped && reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String)
                        _ = reader.GetString();
            }
            return JsonElement.Parse(bytes, new JsonDocumentOptions { MaxDepth = Depth, AllowDuplicateProperties = false });
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException("Invalid Unicode in component input.", error);
        }
    }

    internal static object Read(ComponentType type, JsonElement json, string path)
    {
        if (type.Element is { } element)
        {
            if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() > type.Capacity)
                throw new InvalidDataException($"{path} requires an array of at most {type.Capacity} {element.Name} values.");
            var values = Array.CreateInstance(element.DataType, json.GetArrayLength());
            int i = 0;
            foreach (var cell in json.EnumerateArray())
            {
                values.SetValue(Read(element, cell, $"{path}[{i}]"), i);
                i++;
            }
            return values;
        }
        if (!type.Scalar)
        {
            if (json.ValueKind != JsonValueKind.Object || json.GetPropertyCount() != (type.IsUnion ? 3 : 2) ||
                !json.TryGetProperty("type", out var name) || name.ValueKind != JsonValueKind.String ||
                !name.ValueEquals(type.Name) || !json.TryGetProperty("fields", out var fields) ||
                fields.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{path} requires a '{type.Name}' value with exactly its declared fields.");
            ComponentAlternative? selected = null;
            if (type.IsUnion)
            {
                if (!json.TryGetProperty("case", out var label) || label.ValueKind != JsonValueKind.String ||
                    type.Cases.FirstOrDefault(c => label.ValueEquals(c.Name)) is not { } found)
                    throw new InvalidDataException($"{path} requires a declared alternative of '{type.Name}'.");
                selected = found;
            }
            var visible = selected?.Fields ?? type.Fields;
            if (fields.GetPropertyCount() != visible.Length)
                throw new InvalidDataException($"{path} requires exactly the declared fields of '{type.Name}'.");
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (label, part) in visible)
            {
                if (!fields.TryGetProperty(label, out var field))
                    throw new InvalidDataException($"{path} is missing field '{label}' of '{type.Name}'.");
                values.Add(label, Read(part, field, $"{path}.{label}"));
            }
            return selected == null ? new PublishedRecord(type.Name, values) :
                new PublishedCase(type.Name, selected.Name, values);
        }
        try
        {
            if (type.Name == "lines" && json.ValueKind == JsonValueKind.Array && json.GetArrayLength() > Bcl.MaxLines)
                throw new InvalidDataException("Too many lines.");
            var value = ScalarJson.ReadValue(json, type.Name);
            switch (value)
            {
                case string s: return Bcl.Validate(s);
                case string[] lines: return Bcl.Validate(lines);
                case bool b: return b;
                case byte[] bytes:
                    if (!json.ValueEquals(Convert.ToBase64String(bytes)))
                        throw new InvalidDataException("Use canonical base64.");
                    return Bcl.Validate(bytes);
                default:
                    if (!json.ValueEquals(Integral.Format(value)))
                        throw new InvalidDataException("Use canonical decimal strings.");
                    return value;
            }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException
                                  or InvalidDataException or ArgumentException)
        {
            throw new InvalidDataException($"{path} requires a valid '{type.Name}' value. " + e.Message, e);
        }
    }

    // Emit in declaration order so field order on input has no bearing on
    // equality. Finish the whole document before writing the first byte.
    internal static byte[] Write(ComponentType type, object value)
    {
        using var data = new MemoryStream();
        using var writer = new Utf8JsonWriter(data, new() { MaxDepth = Depth });
        Emit(type, value);
        writer.Flush();
        return data.ToArray();

        void Emit(ComponentType part, object item)
        {
            if (part.Element is { } element)
            {
                writer.WriteStartArray();
                foreach (var child in (Array)item) Emit(element, child!);
                writer.WriteEndArray();
            }
            else if (!part.Scalar)
            {
                writer.WriteStartObject();
                writer.WriteString("type", part.Name);
                var visible = part.Fields;
                IReadOnlyDictionary<string, object> fields;
                if (item is PublishedCase selected)
                {
                    writer.WriteString("case", selected.Case);
                    visible = part.Cases.Single(c => c.Name == selected.Case).Fields;
                    fields = selected.Fields;
                }
                else fields = ((PublishedRecord)item).Fields;
                writer.WriteStartObject("fields");
                foreach (var (label, field) in visible)
                {
                    writer.WritePropertyName(label);
                    Emit(field, fields[label]);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            else switch (item)
            {
                case string s: writer.WriteStringValue(s); break;
                case byte[] bytes: writer.WriteBase64StringValue(bytes); break;
                case bool flag: writer.WriteBooleanValue(flag); break;
                case string[] lines:
                    writer.WriteStartArray();
                    foreach (var line in lines) writer.WriteStringValue(line);
                    writer.WriteEndArray();
                    break;
                default: writer.WriteStringValue(Integral.Format(item)); break;
            }
            if (writer.BytesCommitted + writer.BytesPending > MaxBytes)
                throw new InvalidDataException("Component output exceeds 16 MiB.");
        }
    }

    internal static string Inspect(GiveComponent<object, object> component)
    {
        var types = new Dictionary<string, object>(StringComparer.Ordinal);
        Visit(component.Input);
        Visit(component.Output);
        return JsonSerializer.Serialize(new { entry = component.Name, input = component.Input.Name,
            output = component.Output.Name, types }, new JsonSerializerOptions { WriteIndented = true });

        void Visit(ComponentType type)
        {
            if (type.Scalar || types.ContainsKey(type.Name)) return;
            if (type.Element is { } element)
            {
                types.Add(type.Name, new { element = element.Name, capacity = type.Capacity });
                Visit(element);
            }
            else if (type.IsUnion)
            {
                types.Add(type.Name, new { cases = type.Cases.ToDictionary(c => c.Name,
                    c => c.Fields.ToDictionary(f => f.Name, f => f.Type.Name)) });
                foreach (var option in type.Cases)
                    foreach (var field in option.Fields) Visit(field.Type);
            }
            else
            {
                types.Add(type.Name, new { fields = type.Fields.ToDictionary(f => f.Name, f => f.Type.Name) });
                foreach (var field in type.Fields) Visit(field.Type);
            }
        }
    }
}
