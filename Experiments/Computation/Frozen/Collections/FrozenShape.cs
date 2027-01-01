// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;

namespace Monad.Computation.Frozen;

/// <summary>External data contract. Neither a layout nor a hash proves a user predicate.</summary>
public sealed class FrozenShape
{
    public string Port { get; }
    internal string? ProducerPin { get; }
    public string TypeId { get; }
    private readonly (string Name, FrozenShape Type)[] fields;
    internal ReadOnlySpan<(string Name, FrozenShape Type)> Fields => fields;

    private FrozenShape(string port, string scope, RecordLayout? layout)
    {
        Port = port;
        ProducerPin = layout == null ? null : scope["package.".Length..];
        TypeId = Digest($"owned-tree-le.v1\0{scope}\0{port}");
        if (layout?.HasUnitOverrides == true)
            throw new InvalidDataException("A frozen result cannot expose private fields from another unit.");
        fields = layout == null ? [] : [.. layout.Fields.Select(f => (f.Name, f.Child == null
            ? Scalar(f.Type) : new FrozenShape(f.Port, scope, f.Child)))];
    }

    internal static string Digest(string descriptor) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes("give.frozen.type.v1\0" + descriptor)));

    public static FrozenShape Scalar(string port) => ScalarPlan.IsScalar(port)
        ? new(port, "scalar", null) : throw new InvalidDataException("Expected an owned scalar.");

    public static FrozenShape Record(EntryPackage package, string entry)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!package.RecordResults.TryGetValue(entry, out var result))
            throw new InvalidDataException("Expected a checked record result.");
        var (port, layout, _) = RecordLayout.Ports(result.Output).First();
        string scope = "package." + Convert.ToHexStringLower(SHA256.HashData(package.Write()));
        return new(port, scope, layout);
    }

    // Reconstitute data layout only. A producer pin is an identity component,
    // never evidence of a predicate or authority to invoke the producer.
    internal static FrozenShape Restore(string port, string? producerPin)
    {
        if (producerPin == null) return Scalar(port);
        FrozenIndex.CheckId(producerPin);
        int split = port.IndexOf('@');
        if (split is < 0 or > 65536 || port.Length - split > 206 || !port.AsSpan(split).StartsWith("@unit.", StringComparison.Ordinal) ||
            !ScalarComposition.Qualified(port[(split + 6)..]))
            throw new InvalidDataException("Expected a qualified local record result.");
        var (_, layout, _) = RecordLayout.Ports(port).First();
        return new(port, "package." + producerPin, layout);
    }

    public FrozenShape Field(string name)
    {
        foreach (var field in fields)
            if (field.Name == name) return field.Type;
        throw new ArgumentException("Unknown frozen field.", nameof(name));
    }

    /// <summary>Snapshot all fields in declared order, including dormant fields.</summary>
    public FrozenRow Row(params ReadOnlySpan<object> values)
    {
        if (fields.Length == 0 || fields.Length != values.Length)
            throw new InvalidDataException("Wrong record shape or arity.");
        using var output = new MemoryStream();
        for (int i = 0; i < values.Length; i++)
            ValueCodec.Write(output, fields[i].Type, values[i], ValueCodec.MaxValue);
        return new(this, output.ToArray());
    }
}

/// <summary>Owned positional data, never a checked producer or validator certificate.</summary>
public sealed class FrozenRow
{
    private readonly byte[] data;
    internal ReadOnlySpan<byte> Data => data;
    public FrozenShape Shape { get; }
    internal FrozenRow(FrozenShape shape, byte[] owned) => (Shape, data) = (shape, owned);

    public object this[string name]
    {
        get
        {
            int at = 0;
            foreach (var field in Shape.Fields)
            {
                if (field.Name == name) return ValueCodec.Read(data.AsSpan(at), field.Type);
                ValueCodec.Scan(data, ref at, field.Type);
            }
            throw new ArgumentException("Unknown frozen field.", nameof(name));
        }
    }
}

public enum FrozenKind { Array, Set, Map }

public sealed class FrozenCollectionSchema
{
    public FrozenKind Kind { get; }
    public FrozenShape ElementOrKey { get; }
    public FrozenShape? MapValue { get; }
    public string TypeId { get; }

    private FrozenCollectionSchema(FrozenKind kind, FrozenShape item, FrozenShape? value)
    {
        Kind = kind;
        ElementOrKey = item ?? throw new ArgumentNullException(nameof(item));
        MapValue = value;
        TypeId = FrozenShape.Digest($"collection-le.v1\0{kind}\0{item.TypeId}\0{value?.TypeId}");
    }

    public static FrozenCollectionSchema Array(FrozenShape element) => new(FrozenKind.Array, element, null);
    public static FrozenCollectionSchema Set(FrozenShape key) => new(FrozenKind.Set, key, null);
    public static FrozenCollectionSchema Map(FrozenShape key, FrozenShape value) =>
        new(FrozenKind.Map, key, value ?? throw new ArgumentNullException(nameof(value)));
}
