// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

namespace FrozenModel;

/// <summary>Study only. The host selects the checked producer and independently
/// pins the expected digest. A snapshot cannot declare its own layout.</summary>
public sealed class FrozenRecord
{
    public const int MaxBytes = TextConstants.MaxPackageBytes;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = ScalarJson.MaxDepth };
    private readonly byte[] bytes;
    private readonly Contract contract;
    private readonly byte[] digest;
    public string Port => contract.Port;
    public byte[] Digest => (byte[])digest.Clone();
    public byte[] TypeId => (byte[])contract.TypeId.Clone();
    public byte[] Write() => (byte[])bytes.Clone();

    private sealed record Contract(string Port, string Scope, RecordLayout Layout)
    {
        // Both components are NUL-free, using only model-checked identifiers.
        public byte[] TypeId { get; } = SHA256.HashData(Encoding.UTF8.GetBytes(
            "give.frozen.type.v1\0owned-record-json.v1\0" + Scope + "\0" + Port));

        public static Contract For(EntryPackage package, string entry)
        {
            if (!package.RecordResults.TryGetValue(entry, out var result))
                throw new InvalidDataException("Expected an exported package record.");
            // @unit names are local. Two packages can use the same unit name.
            return new(result.Output, "package." + Convert.ToHexString(SHA256.HashData(package.Write())),
                RecordLayout.Ports(result.Output).First().Layout);
        }

        public static Contract For(ScalarComposition composition, string entry)
        {
            string port = composition.OutputPort(entry);
            if (!port.StartsWith("record.", StringComparison.Ordinal) || !port.Contains('@'))
                throw new InvalidDataException("Expected a module-pinned record result.");
            // The composition checks pin syntax and linkage. Authentication belongs to the loader.
            return new(port, "module", RecordLayout.Ports(port).First().Layout);
        }
    }

    public static FrozenRecord Capture(EntryPackage package, string entry, params object[] args)
    {
        var contract = Contract.For(package, entry);
        var linked = package.Link([entry], [])[entry];
        var runner = new EntryRunner(linked, (_, _) => throw new InvalidDataException("No host callbacks."));
        return new(contract, runner.RunChecked(args));
    }

    public static FrozenRecord Capture(ScalarComposition composition, string entry, object? input = null)
    {
        if (input is PublishedRecord)
            throw new InvalidDataException("A bare published record lacks a trusted origin.");
        return new(Contract.For(composition, entry), CompositionRunner.RunChecked(composition, entry, input));
    }

    private FrozenRecord(Contract contract, object value)
    {
        this.contract = contract;
        bytes = Encode(contract, value);
        digest = SHA256.HashData(bytes);
    }

    public static FrozenRecord Read(EntryPackage package, string entry,
        ReadOnlySpan<byte> data, ReadOnlySpan<byte> typeId, ReadOnlySpan<byte> digest)
        => Read(Contract.For(package, entry), data, typeId, digest);

    public static FrozenRecord Read(ScalarComposition composition, string entry,
        ReadOnlySpan<byte> data, ReadOnlySpan<byte> typeId, ReadOnlySpan<byte> digest)
        => Read(Contract.For(composition, entry), data, typeId, digest);

    private static FrozenRecord Read(Contract expected,
        ReadOnlySpan<byte> data, ReadOnlySpan<byte> typeId, ReadOnlySpan<byte> digest)
    {
        if (!typeId.SequenceEqual(expected.TypeId)) throw new InvalidDataException("Frozen type mismatch.");
        if (data.Length is 0 or > MaxBytes) throw new InvalidDataException("Invalid frozen record size.");
        byte[] copy = data.ToArray();
        if (!digest.SequenceEqual(SHA256.HashData(copy)))
            throw new InvalidDataException("Frozen record digest mismatch.");
        // Check every leaf, even when the consumer will project only one field.
        var record = new FrozenRecord(expected, Decode(expected, copy));
        if (!copy.AsSpan().SequenceEqual(record.bytes))
            throw new InvalidDataException("Noncanonical frozen record.");
        return record;
    }

    // Each call decodes into independent containers. The unqualified host
    // PublishedRecord is data only. Keep the origin check on direct handoffs.
    public PublishedRecord Materialize() => Decode(contract, bytes);

    public object RunChecked(ScalarComposition consumer, string entry)
    {
        if (consumer.InputPort(entry) != Port) throw new InvalidDataException("Frozen input port mismatch.");
        return CompositionRunner.RunChecked(consumer, entry, Materialize());
    }

    private static PublishedRecord Decode(Contract expected, byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data, new JsonDocumentOptions
            {
                MaxDepth = ScalarJson.MaxDepth, AllowDuplicateProperties = false
            });
            return ScalarJson.ReadRecord(doc.RootElement, expected.Layout);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException
            or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Malformed frozen record.", ex);
        }
    }

    private static byte[] Encode(Contract contract, object value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        WriteRecord(contract.Layout, value);
        writer.Flush();
        CheckSize();
        return buffer.WrittenSpan.ToArray();

        void CheckSize()
        {
            if (writer.BytesPending + writer.BytesCommitted > MaxBytes)
                throw new InvalidDataException("Frozen record exceeds the encoded size limit.");
        }

        void WriteRecord(RecordLayout layout, object item)
        {
            if (item is not PublishedRecord record || record.Type != layout.Name ||
                record.Fields.Count != layout.Fields.Length)
                throw new InvalidDataException($"Expected an owned {layout.Name}.");
            writer.WriteStartObject();
            writer.WriteString("type", layout.Name);
            writer.WriteStartObject("fields");
            foreach (var field in layout.Fields)
            {
                if (!record.Fields.TryGetValue(field.Name, out object? fieldValue) || fieldValue == null)
                    throw new InvalidDataException($"Missing {layout.Name}.{field.Name}.");
                writer.WritePropertyName(field.Name);
                if (field.Child != null) WriteRecord(field.Child, fieldValue);
                else JsonSerializer.Serialize(writer, ScalarJson.Publish(CheckedLeaf(field.Type, fieldValue)), Json);
                CheckSize();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
    }

    // Deserializing JSON alone does not enforce the Give runtime's text,
    // line and byte budgets. Match exact domains without numeric coercion.
    private static object CheckedLeaf(string type, object value) => (type, value) switch
    {
        ("bool", bool) or ("int", int) or ("long", long) => value,
        ("bytes", byte[] bytes) => Library.Validate(bytes),
        ("text", string text) => Library.Validate(text),
        ("lines", string[] lines) => Library.Validate(lines),
        _ when Integral.ExtendedType(value) == type => value,
        _ => throw new InvalidDataException($"Expected owned {type}.")
    };
}
