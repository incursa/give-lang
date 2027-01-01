// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Computation;

/// <summary>Bounded nominal record tree. Leaf slots are depth-first in field order.
/// A transport describes representation, never proof that a predicate holds.</summary>
public sealed class RecordLayout
{
    // Leaf offsets are signed integers. Each nested input consumes two
    // JSON containers at the process boundary.
    public const int OriginalLeaves = 64, OriginalDepth = 16;
    public const int MaxLeaves = int.MaxValue, MaxDepth = 32;
    public bool Extended => Leaves.Length > OriginalLeaves || Depth > OriginalDepth;
    public int Depth => 1 + Fields.Max(f => f.Child?.Depth ?? 0);

    public sealed record Field(string Name, string Type, int Offset, RecordLayout? Child)
    {
        /// <summary>The exact field type when projected from its containing port.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string Port => Child?.Port ?? Type;
    }

    private readonly string origin;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Port => Descriptor + origin;
    /// <summary>True if any nested field has a different defining unit from its parent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUnitOverrides => Descriptor.Contains(':');

    public string Name { get; }
    public string Descriptor { get; }
    public ImmutableArray<Field> Fields { get; }
    public ImmutableArray<string> Leaves { get; }
    public bool Nested => Fields.Any(f => f.Child != null);
    // A lazy record has a construction gate of its own, including when
    // its first child starts at the same leaf offset. Count both.
    internal int DemandWidth { get; }

    /// <summary>The declared path of a scalar leaf in depth-first order.</summary>
    public string LeafPath(int offset)
    {
        if ((uint)offset >= Leaves.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        var field = Fields.Last(f => f.Offset <= offset);
        return field.Child == null ? field.Name : field.Name + "." + field.Child.LeafPath(offset - field.Offset);
    }

    // Field.N addresses a flattened leaf offset, while a lazy product
    // stores one cell per immediate field, including whole child records.
    internal int FieldAtOffset(int offset)
    {
        for (int i = 0; i < Fields.Length; i++)
            if (Fields[i].Offset == offset) return i;
        throw new InvalidDataException("Expected the start of a declared record field.");
    }

    private RecordLayout(string name, string descriptor, ImmutableArray<Field> fields,
        ImmutableArray<string> leaves, string origin)
    {
        (Name, Descriptor, Fields, Leaves, this.origin) = (name, descriptor, fields, leaves, origin);
        DemandWidth = 1 + fields.Sum(field => field.Child?.DemandWidth ?? 1);
    }

    /// <summary>Project the declared provenance onto every nested port.
    /// A child retains the owning module even if its layout matches another.</summary>
    public static IEnumerable<(string Port, RecordLayout Layout, string Origin)> Ports(string port)
    {
        var (descriptor, origin) = SplitPort(port);
        var pending = new Stack<RecordLayout>();
        pending.Push(Parse(descriptor, origin));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out var layout))
        {
            string key = layout.Port;
            if (!seen.Add(key)) continue;
            yield return (key, layout, layout.origin);
            foreach (var field in layout.Fields)
                if (field.Child != null) pending.Push(field.Child);
        }
    }

    // Both the declared public result and a reviewed effect signature must
    // describe a tree owned throughout by the exporting unit.
    internal static bool PublicResult(string port, string entry)
    {
        if (!port.StartsWith("record.", StringComparison.Ordinal)) return false;
        var (_, layout, owner) = Ports(port).First();
        return !layout.HasUnitOverrides && owner == "@unit." + entry[..entry.LastIndexOf('.')];
    }

    public static RecordLayout Parse(string descriptor) => Parse(descriptor, "");

    private static bool Unit(string? origin) => origin?.StartsWith("@unit.", StringComparison.Ordinal) == true &&
        ScalarComposition.Qualified(origin[6..]);

    // Validate provenance before yielding the root or eliding a matching
    // parent suffix. An absent owner is distinct from an empty owner.
    private static (string Descriptor, string Origin) SplitPort(string port)
    {
        if (port == null) throw new InvalidDataException("Missing record port.");
        int at = port.IndexOf('@');
        if (at < 0) return (port, "");
        string origin = port[at..];
        if (!Unit(origin) && !ScalarComposition.ModulePin(origin.AsSpan(1)))
            throw new InvalidDataException("Expected a qualified unit or a module pin on the record port.");
        return (port[..at], origin);
    }

    // A qualifier belongs to the edge, not to the projected descriptor.
    // Rebuilding a parent after specialization must preserve that distinction.
    public static string NestedField(string port, string parentOrigin)
    {
        var (descriptor, childOrigin) = SplitPort(port);
        if (!descriptor.StartsWith("record.", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a nested record port.");
        if (childOrigin == parentOrigin) return "(" + descriptor[7..] + ")";
        if (!Unit(childOrigin) || !Unit(parentOrigin))
            throw new InvalidDataException("Only a private retained product can contain another unit's field.");
        return "(" + descriptor[7..] + ":" + childOrigin[6..] + ")";
    }

    private static RecordLayout Parse(string descriptor, string origin)
    {
        if (descriptor is null || !descriptor.StartsWith("record.", StringComparison.Ordinal))
            throw new InvalidDataException("Expected an owned record descriptor.");
        int position = 7;
        bool qualified = descriptor.Contains(':');
        if (qualified && !Unit(origin))
            throw new InvalidDataException("A nested unit requires a qualified private record port.");
        var definitions = new Dictionary<(string Owner, string Name), string>();
        var result = Product(1);
        if (position != descriptor.Length) throw new InvalidDataException("Trailing record descriptor data.");
        return qualified ? Bind(result, origin) : result;

        RecordLayout Check(RecordLayout item)
        {
            var key = (item.origin, item.Name);
            if (!definitions.TryAdd(key, item.Descriptor) && definitions[key] != item.Descriptor)
                throw new InvalidDataException($"Inconsistent layouts for record '{item.Name}'.");
            return item;
        }

        // Owners are written after a child's fields. Resolve inheritance
        // outside-in before exposing even the first port to a reader.
        RecordLayout Bind(RecordLayout item, string parent)
        {
            if (item.origin == parent)
                throw new InvalidDataException("Omit a redundant nested unit.");
            string effective = item.origin.Length == 0 ? parent : item.origin;
            var fields = item.Fields.ToBuilder();
            for (int i = 0; i < fields.Count; i++)
                if (fields[i].Child is { } child)
                    fields[i] = fields[i] with { Child = Bind(child, effective) };
            return Check(new(item.Name, item.Descriptor, fields.MoveToImmutable(), item.Leaves, effective));
        }

        bool Eat(char token)
        {
            if (position == descriptor.Length || descriptor[position] != token) return false;
            position++;
            return true;
        }

        string Label()
        {
            int start = position;
            while (position < descriptor.Length &&
                (descriptor[position] == '_' || char.IsAsciiLetterOrDigit(descriptor[position]))) position++;
            if (position - start is < 1 or > 200 || char.IsAsciiDigit(descriptor[start]))
                throw new InvalidDataException("Invalid record label.");
            return descriptor[start..position];
        }

        RecordLayout Product(int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException($"Record nesting exceeds {MaxDepth} levels.");
            int start = position;
            string name = Label();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var fields = ImmutableArray.CreateBuilder<Field>();
            var leaves = ImmutableArray.CreateBuilder<string>();
            while (Eat('.'))
            {
                string key = Label();
                if (!keys.Add(key) || !Eat('.')) throw new InvalidDataException("Expected distinct typed record fields.");
                if (Eat('('))
                {
                    var child = Product(depth + 1);
                    if (!Eat(')')) throw new InvalidDataException("Unclosed nested record.");
                    fields.Add(new(key, child.Descriptor, leaves.Count, child));
                    leaves.AddRange(child.Leaves);
                }
                else
                {
                    string type = Label();
                    if (!ScalarPlan.IsScalar(type))
                        throw new InvalidDataException("Expected an owned scalar leaf.");
                    fields.Add(new(key, type, leaves.Count, null));
                    leaves.Add(type);
                }
            }
            if (fields.Count == 0) throw new InvalidDataException("An owned record must have fields.");
            string layout = depth == 1 ? descriptor : "record." + descriptor[start..position];
            string unit = qualified ? "" : origin;
            if (qualified && depth > 1 && Eat(':'))
            {
                int end = descriptor.IndexOf(')', position);
                if (end < position || end - position > 200 ||
                    !ScalarComposition.Qualified(descriptor[position..end]))
                    throw new InvalidDataException("Expected a qualified unit on a nested record.");
                unit = "@unit." + descriptor[position..end];
                position = end;
            }
            var item = new RecordLayout(name, layout, fields.DrainToImmutable(), leaves.DrainToImmutable(), unit);
            return qualified ? item : Check(item);
        }
    }
}
