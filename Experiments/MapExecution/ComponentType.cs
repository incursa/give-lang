// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>One declared alternative of a public Give union.</summary>
public sealed class ComponentAlternative
{
    public string Name { get; }
    public ImmutableArray<(string Name, ComponentType Type)> Fields { get; }
    internal int Index { get; }
    internal int Offset { get; }
    internal ComponentAlternative(string name, int index, int offset,
        ImmutableArray<(string Name, ComponentType Type)> fields) =>
        (Name, Index, Offset, Fields) = (name, index, offset, fields);
}

/// <summary>A selected alternative with only its own payload. Type is the
/// qualified Give name and Case is the declared alternative name.</summary>
public sealed record PublishedCase(string Type, string Case, IReadOnlyDictionary<string, object> Fields);

// A logical component type comes from the binder, never from a spelling
// such as Array_T or from the bytes in a user-provided field. Check the
// physical port against it once, including each child and its provenance.
public sealed class ComponentType
{
    public string Name { get; }
    internal string Port { get; }
    internal ImmutableArray<string> Leaves { get; }
    internal ImmutableArray<(string Name, ComponentType Type)> Storage { get; }
    public ImmutableArray<(string Name, ComponentType Type)> Fields => IsUnion ? [] : Storage;
    public ImmutableArray<ComponentAlternative> Cases { get; } = [];
    public bool IsUnion => !Cases.IsEmpty;
    private readonly object[]? inactiveFields;
    internal ImmutableArray<string> Validators { get; }
    public ComponentType? Element { get; }
    public bool Scalar => Element == null && Storage.IsEmpty;
    internal bool NeedsChecks { get; }
    internal int Depth { get; }
    internal static InvalidDataException NestingLimit() =>
        new($"Component nesting is too deep. The host allows {RecordLayout.MaxDepth} levels from a parameter or result to a scalar. Each record and each array counts as one level.");
    public int Capacity { get; }
    /// <summary>Value type expected by a source-directed data component.
    /// Fields have their declared host types even inside a named record.</summary>
    public Type DataType => ComponentMapping.HostType(this);

    internal ComponentType(string port, string? name = null,
        ImmutableArray<(string Name, ComponentType Type)> fields = default,
        ImmutableArray<string> validators = default, ComponentType? element = null, int gates = 0,
        ImmutableArray<(string Label, ImmutableArray<string> Names)> alternatives = default)
    {
        Name = name ?? port;
        Port = port;
        Storage = fields.IsDefault ? [] : fields;
        Validators = validators.IsDefault ? [] : validators;
        Element = element;
        if (!alternatives.IsDefaultOrEmpty)
        {
            if (element != null || !Validators.IsEmpty || Storage.IsEmpty || Storage[0].Type.Port != "int" ||
                Storage.Length != 1 + alternatives.Sum(a => a.Names.Length))
                throw new InvalidDataException($"Unexpected alternative layout for '{Name}'.");
            int offset = 1;
            var cases = ImmutableArray.CreateBuilder<ComponentAlternative>(alternatives.Length);
            foreach (var (label, names) in alternatives)
            {
                cases.Add(new(label, cases.Count, offset, [.. names.Select((n, i) => (n, Storage[offset + i].Type))]));
                offset += names.Length;
            }
            Cases = cases.MoveToImmutable();
            // The inactive cells contain only immutable constants and
            // empty columns. Never retain a caller value in this template.
            if (Cases.Length > 1) inactiveFields = [.. Storage.Select(f => f.Type.Inactive())];
        }
        NeedsChecks = !Validators.IsEmpty || Storage.Any(f => f.Type.NeedsChecks) || element?.NeedsChecks == true;
        if (Scalar)
        {
            if (!ScalarPlan.IsScalar(port)) throw new InvalidDataException("Expected an owned scalar.");
            Leaves = [port];
            return;
        }
        Depth = 1 + (element?.Depth ?? Storage.Max(f => f.Type.Depth));
        if (Depth > RecordLayout.MaxDepth) throw NestingLimit();
        var (_, layout, origin) = RecordLayout.Ports(port).First();
        Leaves = layout.Leaves;
        if (element == null)
        {
            if (!origin.StartsWith("@unit.", StringComparison.Ordinal) || Name != origin[6..] + "." + layout.Name ||
                Storage.Length != layout.Fields.Length ||
                Storage.Where((f,i) => f.Name != layout.Fields[i].Name || f.Type.Port != layout.Fields[i].Port).Any())
                throw new InvalidDataException($"Unexpected fields or owner for '{Name}'.");
            return;
        }
        int width = element.Leaves.Length;
        if (element.Element != null || !Fields.IsEmpty || !Validators.IsEmpty ||
            layout.Fields.Length != width + (element.Scalar ? 0 : 1 + gates) ||
            layout.Fields.Take(width).Any(f => f.Port != "bytes") ||
            layout.Fields.Skip(width).Any(f => f.Port != "int") ||
            !element.Scalar && !element.Port.EndsWith(origin, StringComparison.Ordinal))
            throw new InvalidDataException($"Unexpected collection layout for '{Name}'.");
        Capacity = element.Leaves.Min(ColumnOperation.Capacity);
    }

    internal ComponentAlternative Selected(ComponentRow value)
    {
        if (value.Fields[0] is not int index || (uint)index >= Cases.Length)
            throw new InvalidDataException($"Unexpected alternative of '{Name}'.");
        return Cases[index];
    }

    // Mirror the compiler's unobservable, inactive payload cells. They
    // have the same representation as a real product but no contract
    // obligations. Only Selected can make a field visible to a caller.
    internal object[] NewFields() => inactiveFields == null ? new object[Storage.Length] : (object[])inactiveFields.Clone();

    private object Inactive()
    {
        if (Element != null) return Finish(Columns(), 0);
        if (!Scalar) return new ComponentRow([.. Storage.Select(f => f.Type.Inactive())]);
        return Port switch
        {
            "bool" => false, "text" => "", "bytes" => Array.Empty<byte>(), "lines" => Array.Empty<string>(),
            _ => Integral.FromNumber(Port, 0)
        };
    }

    internal IEnumerable<ComponentType> Types()
    {
        var seen = new HashSet<ComponentType>();
        var stack = new Stack<ComponentType>();
        stack.Push(this);
        while (stack.TryPop(out var type))
        {
            if (!seen.Add(type)) continue;
            yield return type;
            if (type.Element != null) stack.Push(type.Element);
            else foreach (var field in type.Storage) stack.Push(field.Type);
        }
    }

    // Flatten exactly one row. A nested collection contributes its typed
    // handles and count. Its contents stay in their own immutable pages.
    private void Put(object value, OwnedColumn.Snapshot.Builder[] columns, ref int at)
    {
        if (Scalar) columns[at++].Add(value);
        else
        {
            var data = ((ComponentRow)value).Fields;
            if (Element != null)
                foreach (var cell in data) columns[at++].Add(cell);
            else
                for (int i = 0; i < Storage.Length; i++) Storage[i].Type.Put(data[i], columns, ref at);
        }
    }

    private OwnedColumn.Snapshot.Builder[] Columns() =>
        [.. Element!.Leaves.Select(p => new OwnedColumn.Snapshot.Builder(p))];

    // The verified reduction already supplies every integer leaf in
    // storage order. Reuse publication's immutable columns and completion
    // fields without constructing an intermediate object tree per row.
    internal ComponentRow BuildIntegers(int count, int[] cells, CancellationToken token)
    {
        var item = Element!;
        int width = item.Leaves.Length;
        if ((uint)count > Capacity || item.NeedsChecks || item.Leaves.Any(p => p != "int") ||
            cells.Length != checked(count * width))
            throw new InvalidDataException($"Expected a complete integer table for '{Name}'.");
        var columns = Columns();
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var column in columns) column.Add(cells[at++]);
        }
        return Finish(columns, count);
    }

    internal ComponentRow Build(int count, Func<int, object> read, CancellationToken token)
    {
        if ((uint)count > Capacity) throw new InvalidDataException($"Too many elements for '{Name}'.");
        var element = Element!;
        var columns = Columns();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int at = 0;
            element.Put(read(i), columns, ref at);
        }
        return Finish(columns, count);
    }

    private ComponentRow Finish(OwnedColumn.Snapshot.Builder[] columns, int count)
    {
        var data = new object[Leaves.Length];
        for (int i = 0; i < columns.Length; i++) data[i] = columns[i].Finish();
        if (!Element!.Scalar)
        {
            data[columns.Length] = count;
            // Mirrors an empty array or a completed RecordReady for every
            // nested record. Validators run before the method can see it.
            Array.Fill<object>(data, count == 0 ? 0 : 1, columns.Length + 1, data.Length - columns.Length - 1);
        }
        return new(data);
    }

    private object Get(OwnedColumn.Snapshot[] columns, int index, ref int at)
    {
        if (Scalar) return columns[at++].Apply(Port, "ColumnGet", index, null, null);
        var data = new object[Element == null ? Storage.Length : Leaves.Length];
        for (int i = 0; i < data.Length; i++)
            data[i] = Element == null ? Storage[i].Type.Get(columns, index, ref at) :
                columns[at++].Apply(Leaves[i], "ColumnGet", index, null, null);
        return new ComponentRow(data);
    }

    internal sealed class Rows
    {
        private readonly ComponentType element;
        internal OwnedColumn.Snapshot[] Columns { get; }
        internal int Count { get; }

        internal Rows(ComponentType type, ComponentRow row, IterationSession session)
        {
            element = type.Element!;
            Columns = new OwnedColumn.Snapshot[element.Leaves.Length];
            for (int i = 0; i < Columns.Length; i++)
            {
                session.Check();
                Columns[i] = OwnedColumn.Snapshot.Open(element.Leaves[i], row.Fields[i], session.ColumnCharge);
            }
            Count = element.Scalar ? Columns[0].Count : (int)row.Fields[Columns.Length];
            if (Columns.Any(c => c.Count != Count))
                throw new InvalidDataException("Inconsistent typed collection lengths.");
        }

        internal object At(int index)
        {
            int at = 0;
            return element.Get(Columns, index, ref at);
        }
    }
}
