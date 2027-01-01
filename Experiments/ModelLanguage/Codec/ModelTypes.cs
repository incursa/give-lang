// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;

namespace Monad.ModelLanguage;

/// <summary>Explicit opt-in. The original reader and constructor still require CheckedEntries.</summary>
public enum ModelProfile : byte { CheckedEntries = 1, OwnedEntries = 2, LinkedEntries = 3, TextEntries = 4, FormatEntries = 5, ViewEntries = 6, LoopEntries = 7, BlockEntries = 8, RecordEntries = 9, PrimitiveEntries = 10, CharacterEntries = 11, RecoveryEntries = 12, ByteEntries = 13, LineEntries = 14, ColumnEntries = 15, RangeEntries = 16, LengthEntries = 17, FoldEntries = 18, StartEntries = 19 }

// Capabilities accumulate in the closed vocabulary. Require an explicit
// membership check before accepting a newly assigned profile.
internal static class ModelProfiles
{
    internal static bool SupportsLibrary(this ModelProfile profile) =>
        profile is ModelProfile.LinkedEntries || profile.SupportsText();
    internal static bool SupportsText(this ModelProfile profile) =>
        profile is ModelProfile.TextEntries or ModelProfile.FormatEntries or ModelProfile.ViewEntries || profile.SupportsLoops();
    internal static bool SupportsLoops(this ModelProfile profile) =>
        profile is ModelProfile.LoopEntries or ModelProfile.BlockEntries or ModelProfile.RecordEntries || profile.SupportsPrimitives();
    internal static bool SupportsPrimitives(this ModelProfile profile) =>
        profile is ModelProfile.PrimitiveEntries or ModelProfile.CharacterEntries or ModelProfile.RecoveryEntries or ModelProfile.ByteEntries or ModelProfile.LineEntries || profile.SupportsColumns();
    internal static bool SupportsColumns(this ModelProfile profile) =>
        profile is ModelProfile.ColumnEntries or ModelProfile.RangeEntries or ModelProfile.LengthEntries or ModelProfile.FoldEntries or ModelProfile.StartEntries;
}

// A record reference is an interned entry port. A descriptor identifies an
// ordered tree of fields. Its owner remains part of every nested identity.
internal sealed class ModelTypes
{
    private static readonly string[] Primitives =
        ["int", "long", "bool", "text", "bytes", "lines", "sbyte", "byte", "short", "ushort", "uint", "ulong", "bit", "char"];
    private static readonly string[] Labels =
        ["i32", "i64", "bool", "text", "bytes", "lines", "i8", "u8", "i16", "u16", "u32", "u64", "bit", "char"];
    internal int PrimitiveCount => Profile.SupportsPrimitives() ? 14 : Owned ? 6 : 3;
    internal sealed record Product(string Owner, RecordLayout Layout)
    {
        internal string Name { get; } = Owner + "." + Layout.Name;
        internal string Port { get; } = Layout.Descriptor + "@unit." + Owner;
        internal string FieldType(RecordLayout.Field field) =>
            field.Child == null ? field.Type : field.Type + "@unit." + Owner;
    }

    private readonly Dictionary<string, int> codes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> ports = new(StringComparer.Ordinal);
    private readonly List<Product> records = [];
    // A linked model can also use unowned transport descriptors, module
    // origins and private scalar state. Do not assign them a local owner.
    internal const int MaxDescriptorLength = int.MaxValue;
    private readonly List<string> descriptors = [];
    internal IReadOnlyList<string> Descriptors => descriptors;
    private long descriptorBytes;
    internal IReadOnlyList<Product> Records => records;
    internal ModelProfile Profile { get; }
    internal bool Owned => Profile != ModelProfile.CheckedEntries;
    internal bool Linked => Profile.SupportsLibrary();

    internal ModelTypes(ModelProfile profile)
    {
        if (!Enum.IsDefined(profile)) throw new InvalidDataException("Unknown checked model profile.");
        Profile = profile;
        for (int i = 0; i < PrimitiveCount; i++)
        {
            codes.Add(Primitives[i], i);
            ports.Add(Labels[i], Primitives[i]);
        }
    }

    internal int Code(string port) => codes.TryGetValue(port, out var code) ? code :
        throw new InvalidDataException($"Unsupported type '{port}' in {Profile}.");
    internal string Port(int code)
    {
        if (code < 0 || code >= codes.Count) throw new InvalidDataException($"Unknown type code {code}.");
        if (code < PrimitiveCount) return Primitives[code];
        int index = code - PrimitiveCount;
        return index < records.Count ? records[index].Port : descriptors[index - records.Count];
    }
    internal string Label(string port)
    {
        int code = Code(port);
        if (code < PrimitiveCount) return Labels[code];
        int index = code - PrimitiveCount;
        return index < records.Count ? records[index].Name : DescriptorName(index - records.Count);
    }
    internal string Parse(string label) => ports.TryGetValue(label, out string? port) ? port :
        throw new InvalidDataException($"Unknown value type '{label}'.");
    private Product Record(string port)
    {
        int index = Code(port) - PrimitiveCount;
        return index >= 0 && index < records.Count ? records[index] :
            throw new InvalidDataException("A local record was expected.");
    }

    internal RecordLayout Layout(string port)
    {
        if (Linked && port.StartsWith("record.", StringComparison.Ordinal) &&
            !port.Contains("@unit.", StringComparison.Ordinal))
            return RecordLayout.Ports(port).First().Layout;
        return Record(port).Layout;
    }

    internal static string DescriptorName(int index) => FormattableString.Invariant($"t{index}");

    internal void Descriptor(string label, string port)
    {
        if (!Linked ||
            port.Length is 0 or > MaxDescriptorLength || (descriptorBytes += port.Length) > CheckedModel.MaxBytes ||
            !port.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '(' or ')' or '@') ||
            label.Length is 0 or > 200 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
            char.IsAsciiDigit(label[0]) || !ports.TryAdd(label, port) || !codes.TryAdd(port, codes.Count))
            throw new InvalidDataException("Invalid, duplicate or excessive linked type declaration.");
        descriptors.Add(port);
    }

    // Every nested record precedes its parent in the canonical table. Sort
    // independent types by their qualified names, regardless of declaration order.
    internal void Collect(EntryPackage package)
    {
        if (!Owned) return;
        var unique = new Dictionary<string, Product>(StringComparer.Ordinal);
        foreach (var (_, plan) in package.Definitions)
        foreach (var step in plan.Steps)
        {
            string type = step.Activity.Type;
            if (!type.StartsWith("record.", StringComparison.Ordinal) || unique.ContainsKey(type)) continue;
            if (Linked && !type.Contains("@unit.", StringComparison.Ordinal)) continue;
            foreach (var (port, layout, origin) in RecordLayout.Ports(type))
            {
                if (!origin.StartsWith("@unit.", StringComparison.Ordinal))
                    throw new InvalidDataException("Expected a local record origin.");
                unique.TryAdd(port, new(origin[6..], layout));
            }
        }
        static int Depth(RecordLayout layout) => 1 + layout.Fields.Max(f => f.Child == null ? 0 : Depth(f.Child));
        foreach (var product in unique.Values.OrderBy(p => Depth(p.Layout)).ThenBy(p => p.Name, StringComparer.Ordinal))
            Register(product);
        if (!Linked) return;
        var other = CheckedModel.Bodies(package).SelectMany(body => body.Plan.Steps)
            .Select(s => s.Activity.Type).Where(t => !codes.ContainsKey(t))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (string type in other) Descriptor(DescriptorName(descriptors.Count), type);
    }

    private void Register(Product product)
    {
        if (!Owned || (descriptorBytes += product.Port.Length) > CheckedModel.MaxBytes)
            throw new InvalidDataException("Unsupported or excessive record declarations.");
        if (!codes.TryAdd(product.Port, codes.Count) || !ports.TryAdd(product.Name, product.Port))
            throw new InvalidDataException($"Duplicate record '{product.Name}'.");
        records.Add(product);
    }

    // Resolve references only to previous declarations. Limit expansion before
    // concatenating child descriptors. The computation model verifies the result.
    internal void Declare(string owner, string name, ImmutableArray<(string Key, string Type)> fields)
    {
        static bool Identifier(string s) => s.Length is > 0 and <= 200 && !char.IsAsciiDigit(s[0]) &&
            s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        if (owner.Length > 200 || !owner.Split('.').All(Identifier) || !Identifier(name) ||
            fields.IsDefaultOrEmpty)
            throw new InvalidDataException("Expected a qualified record with at least one field.");
        var descriptor = new StringBuilder("record.").Append(name);
        foreach (var (key, type) in fields)
        {
            if (!Identifier(key)) throw new InvalidDataException("Expected a single field name.");
            string value = type;
            if (Code(type) >= PrimitiveCount)
            {
                var child = Record(type);
                if (child.Owner != owner) throw new InvalidDataException("Nested record changed owner.");
                value = "(" + child.Layout.Descriptor[7..] + ")";
            }
            if ((long)descriptor.Length + key.Length + value.Length + 2 > Array.MaxLength)
                throw new InvalidDataException("Record descriptor exceeds host capacity.");
            descriptor.Append('.').Append(key).Append('.').Append(value);
        }
        Register(new(owner, RecordLayout.Parse(descriptor.ToString())));
    }
}
