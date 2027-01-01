// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Monad.Computation.Frozen;

/// <summary>A checked reader bound to an ordered vector of table slots.
/// Contents do not approve themselves. Validate against an independent pin before use.</summary>
public sealed class FrozenQuery
{
    public const string Version = "give.collections.v1";
    public const int MaxBytes = 48 << 20;
    private readonly byte[] program;
    private readonly FrozenCollectionSchema[] schemas;
    private readonly FrozenReference[] references;
    private readonly string[] inputs;
    private readonly string tablePin;

    public string Pin { get; }
    public string Entry { get; }
    public EntryPackage Package => EntryPackage.Read(program);
    public ImmutableArray<FrozenCollectionSchema> Schemas => [.. schemas];
    public ImmutableArray<FrozenReference> References => [.. references];
    public ImmutableArray<string> Inputs => [.. inputs];

    private FrozenQuery(byte[] owned, FrozenCollectionSchema[] types, FrozenIndex index)
    {
        program = owned;
        schemas = types;
        tablePin = index.Pin;
        references = CheckSlots(index, types);
        var package = EntryPackage.Read(owned);
        if (!owned.AsSpan().SequenceEqual(package.Write()) || package.Library != null || package.Exports.Length != 1)
            throw new InvalidDataException("Expected a canonical single-entry reader without a library.");
        Entry = package.Exports[0];
        var summary = package.Analyze(Entry);
        if (!summary.Inputs.All(ScalarPlan.IsScalar) ||
            !ScalarPlan.IsScalar(summary.Output) && !package.RecordResults.ContainsKey(Entry))
            throw new InvalidDataException("Expected owned scalar inputs and a scalar or declared record result.");
        inputs = summary.Inputs.ToArray();
        foreach (var body in package.Definitions)
        foreach (var step in body.Plan.Steps)
        {
            var a = step.Activity;
            if (a.Effect != Effect.Pure || a.Resource != null || !a.Groups.IsDefault)
                throw new InvalidDataException("A collection reader cannot claim effects or resources.");
            if (a.Name.StartsWith("host.", StringComparison.Ordinal)) CheckLookup(a, body.Plan);
        }
        Pin = Convert.ToHexStringLower(SHA256.HashData(Write()));
    }

    public static FrozenQuery Create(EntryPackage package, ImmutableArray<FrozenCollectionSchema> schemas,
        FrozenIndex index)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(index);
        if (schemas.IsDefaultOrEmpty || schemas.Length != index.BindingCount)
            throw new InvalidDataException("Expected one schema per table slot.");
        return new(package.Write(), schemas.ToArray(), index);
    }

    private static FrozenReference[] CheckSlots(FrozenIndex index, FrozenCollectionSchema[] types)
    {
        if (types.Length == 0 || types.Length != index.BindingCount)
            throw new InvalidDataException("Expected one schema per table slot.");
        var references = new FrozenReference[types.Length];
        var checkedShapes = new HashSet<string>(StringComparer.Ordinal);
        var producers = new Dictionary<string, Dictionary<(string Owner, string Name), string>>(StringComparer.Ordinal);
        for (int i = 0; i < types.Length; i++)
        {
            var type = types[i];
            var slot = index.At(i);
            if (type == null || slot.Key.TypeId != type.TypeId || slot.Count is < 44 or > FrozenCollectionLimits.MaxBytes ||
                type.Kind != FrozenKind.Array && !ScalarPlan.IsScalar(type.ElementOrKey.Port))
                throw new InvalidDataException($"Invalid collection type or extent at slot {i}.");
            references[i] = slot.Key;

            // A producer cannot assign two layouts to one nominal name,
            // including when one occurrence is nested in another slot.
            var shape = type.MapValue ?? type.ElementOrKey;
            if (shape.ProducerPin is not { } pin || !checkedShapes.Add(shape.TypeId)) continue;
            if (!producers.TryGetValue(pin, out var names)) producers.Add(pin, names = new());
            foreach (var (port, layout, owner) in RecordLayout.Ports(shape.Port))
            {
                var key = (owner, layout.Name);
                if (!names.TryAdd(key, port) && names[key] != port || names.Count > 1024)
                    throw new InvalidDataException($"Conflicting or excessive producer layouts at slot {i}.");
            }
        }
        FrozenIndex.Slot? previous = null;
        foreach (var slot in Enumerable.Range(0, types.Length).Select(index.At).OrderBy(s => s.Blob).ThenBy(s => s.Offset))
        {
            if (previous is { } p && p.Blob == slot.Blob && slot.Offset < p.Offset + p.Count && p != slot)
                throw new InvalidDataException("Overlapping collection slots.");
            previous = slot;
        }
        return references;
    }

    private void CheckLookup(Activity op, Plan plan)
    {
        var parts = op.Name.Split('.');
        InvalidDataException Bad() => new($"Invalid frozen collection lookup '{op.Name}'.");
        if (parts.Length < 4 || parts[1] != "Tables" || !parts[2].StartsWith('C') ||
            !int.TryParse(parts[2].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int slot) ||
            slot < 0 || slot >= schemas.Length || parts[2] != "C" + slot.ToString(CultureInfo.InvariantCulture))
            throw Bad();
        var schema = schemas[slot];
        if (parts is [_, _, _, "Count"] && op.Inputs.IsEmpty && op.Type == "int") return;
        if (op.Inputs.Length != 1) throw Bad();
        string input = plan.Steps[op.Inputs[0] - 1].Activity.Type;
        if (parts is [_, _, _, "Contains"] && schema.Kind != FrozenKind.Array &&
            input == schema.ElementOrKey.Port && op.Type == "bool") return;
        if (parts[3] != "Get" || schema.Kind == FrozenKind.Set ||
            input != (schema.Kind == FrozenKind.Array ? "int" : schema.ElementOrKey.Port)) throw Bad();
        var value = schema.MapValue ?? schema.ElementOrKey;
        for (int i = 4; i < parts.Length; i++)
        {
            FrozenShape? child = null;
            foreach (var field in value.Fields)
                if (field.Name == parts[i]) { child = field.Type; break; }
            value = child ?? throw Bad();
        }
        if (!ScalarPlan.IsScalar(value.Port) || op.Type != value.Port) throw Bad();
    }

    /// <summary>Check all structure and payloads against the approved identity,
    /// independently of any particular host's admission limits.</summary>
    public void Validate(FrozenTable table, string approvedPin)
    {
        foreach (var window in Preflight(table, approvedPin, default).Values)
            FrozenCollection.Validate(window);
    }

    private Dictionary<FrozenReference, FrozenCollection.Window> Preflight(
        FrozenTable table, string approvedPin, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(table);
        if (approvedPin != Pin || table.Index.Pin != tablePin)
            throw new InvalidDataException("Unapproved query or table.");
        table.Index.ValidateBindings(references);
        var windows = new Dictionary<FrozenReference, FrozenCollection.Window>();
        for (int i = 0; i < references.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = references[i];
            if (!windows.ContainsKey(key))
                windows.Add(key, FrozenCollection.Preflight(table, i, key, schemas[i], cancellation));
        }
        return windows;
    }

    public ImmutableArray<FrozenCollection> Open(FrozenTable table, string approvedPin,
        FrozenCollectionLimits? limits = null, CancellationToken cancellation = default)
    {
        // All headers must be sound before policy admission. No payload copy or
        // row index is allowed until the entire distinct mapping fits.
        var windows = Preflight(table, approvedPin, cancellation);
        limits ??= new();
        long count = 0, bytes = 0;
        foreach (var window in windows.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            limits.Check(window.Count, window.View.Count);
            count += window.Count;
            bytes += window.View.Count;
        }
        limits.CheckTotals(count, bytes);

        var seen = new Dictionary<FrozenReference, FrozenCollection>(windows.Count);
        var result = ImmutableArray.CreateBuilder<FrozenCollection>(schemas.Length);
        foreach (var reference in references)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!seen.TryGetValue(reference, out var collection))
            {
                collection = FrozenCollection.Materialize(windows[reference], cancellation);
                seen.Add(reference, collection);
            }
            result.Add(collection);
        }
        cancellation.ThrowIfCancellationRequested();
        return result.MoveToImmutable();
    }

    public byte[] Write()
    {
        using var output = new MemoryStream();
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        writer.WriteString("schema", Version);
        writer.WriteString("table", tablePin);
        writer.WriteStartArray("slots");
        for (int i = 0; i < schemas.Length; i++)
        {
            var schema = schemas[i];
            writer.WriteStartObject();
            writer.WriteString("id", references[i].Id);
            writer.WriteString("typeId", references[i].TypeId);
            writer.WriteString("kind", schema.Kind.ToString());
            Shape("item", schema.ElementOrKey);
            if (schema.MapValue != null) Shape("value", schema.MapValue);
            writer.WriteEndObject();
            if (writer.BytesCommitted + writer.BytesPending + program.Length > MaxBytes)
                throw new InvalidDataException("Oversized frozen query.");
        }
        writer.WriteEndArray();
        writer.WritePropertyName("package");
        writer.WriteRawValue(program);
        writer.WriteEndObject();
        writer.Flush();
        if (output.Length > MaxBytes) throw new InvalidDataException("Oversized frozen query.");
        return output.ToArray();

        void Shape(string name, FrozenShape shape)
        {
            writer.WriteStartObject(name);
            writer.WriteString("port", shape.Port);
            if (shape.ProducerPin != null) writer.WriteString("producer", shape.ProducerPin);
            writer.WriteEndObject();
        }
    }

    public static FrozenQuery Read(byte[] canonical, FrozenIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (canonical is not { Length: > 0 and <= MaxBytes })
            throw new InvalidDataException("Missing or oversized frozen query.");
        var snapshot = canonical.ToArray();
        try
        {
            PlanDocument.CheckEncoding(snapshot);
            using var doc = JsonDocument.Parse(snapshot, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            var slots = root.GetProperty("slots");
            if (root.GetProperty("schema").GetString() != Version || root.GetProperty("table").GetString() != index.Pin ||
                slots.GetArrayLength() != index.BindingCount)
                throw new InvalidDataException("Wrong query schema, table or slot count.");
            var types = new FrozenCollectionSchema[index.BindingCount];
            var shapes = new Dictionary<(string, string?), FrozenShape>();
            int i = 0;
            foreach (var slot in slots.EnumerateArray())
            {
                var reference = index.ReferenceAt(i);
                if (slot.GetProperty("id").GetString() != reference.Id ||
                    slot.GetProperty("typeId").GetString() != reference.TypeId)
                    throw new InvalidDataException($"Stale reference at slot {i}.");
                var item = Shape(slot.GetProperty("item"));
                types[i] = slot.GetProperty("kind").GetString() switch
                {
                    "Array" => FrozenCollectionSchema.Array(item),
                    "Set" => FrozenCollectionSchema.Set(item),
                    "Map" => FrozenCollectionSchema.Map(item, Shape(slot.GetProperty("value"))),
                    _ => throw new InvalidDataException("Unknown collection kind.")
                };
                if (types[i].TypeId != reference.TypeId)
                    throw new InvalidDataException($"Wrong schema at slot {i}.");
                i++;
            }
            var query = new FrozenQuery(Encoding.UTF8.GetBytes(root.GetProperty("package").GetRawText()), types, index);
            if (!snapshot.AsSpan().SequenceEqual(query.Write())) throw new InvalidDataException("Noncanonical frozen query.");
            return query;

            FrozenShape Shape(JsonElement node)
            {
                string port = node.GetProperty("port").GetString() ?? throw new InvalidDataException("Expected a port.");
                string? pin = node.TryGetProperty("producer", out var producer) ? producer.GetString() : null;
                if (!shapes.TryGetValue((port, pin), out var shape))
                    shapes.Add((port, pin), shape = FrozenShape.Restore(port, pin));
                return shape;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or
            ArgumentException or OverflowException or FormatException)
        {
            throw new InvalidDataException("Malformed frozen query.", e);
        }
    }
}
