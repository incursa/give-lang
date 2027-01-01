// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Monad.Computation.Frozen;

/// <summary>Arrays and sets take an item. Maps take a key followed by a non-null value.</summary>
public readonly record struct FrozenItem(object Item, object? Value = null);

public sealed record FrozenCollectionLimits(int Count = 1 << 20, int Bytes = 16 << 20)
{
    /// <summary>Maximum rows across distinct query windows. Aliases count once.</summary>
    public long TotalCount { get; init; } = 2 << 20;
    /// <summary>Maximum bytes across distinct query windows, including headers.</summary>
    public long TotalBytes { get; init; } = 32 << 20;

    internal const int MaxCount = 1 << 20, MaxBytes = 64 << 20;
    internal static void CheckFormat(int count, int bytes)
    {
        if (count is < 0 or > MaxCount || bytes is < 0 or > MaxBytes)
            throw new InvalidDataException("Collection exceeds format bounds.");
    }

    internal void CheckTotals(long count, long bytes)
    {
        FrozenTableLimits.Check(nameof(TotalCount), count, TotalCount);
        FrozenTableLimits.Check(nameof(TotalBytes), bytes, TotalBytes);
    }

    internal void Check(int count, int bytes)
    {
        if (Count < 0 || Bytes < 0 || TotalCount < 0 || TotalBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(FrozenCollectionLimits));
        CheckFormat(count, bytes);
        FrozenTableLimits.Check(nameof(Count), count, Count);
        FrozenTableLimits.Check(nameof(Bytes), bytes, Bytes);
    }
}

/// <summary>One validated and privately owned GIVETB01 window. All rows, including
/// unrequested values, pass structural checks before any lookup succeeds.</summary>
public sealed partial class FrozenCollection
{
    internal static ReadOnlySpan<byte> Magic => "GIVECOL1"u8;
    internal const int Header = 44;
    private readonly record struct Row(int Start, int EndOfKey);
    private readonly Row[]? rows;
    private readonly FrozenBytes data;
    private readonly int keyWidth, stride;
    public FrozenCollectionSchema Schema { get; }
    public int Count { get; }

    private FrozenCollection(Window window, Row[]? rows, FrozenBytes data)
    {
        Schema = window.Schema;
        Count = window.Count;
        this.rows = rows;
        this.data = data;
        if (rows == null)
        {
            keyWidth = MinimumWidth(Schema.ElementOrKey);
            stride = keyWidth + (Schema.MapValue == null ? 0 : MinimumWidth(Schema.MapValue));
        }
    }

    /// <summary>Write a one-slot table to a fresh private destination. Discard partial output on failure.</summary>
    public static FrozenIndex Create(Stream destination, FrozenCollectionSchema schema,
        IEnumerable<FrozenItem> items, FrozenCollectionLimits? limits = null,
        FrozenTableLimits? tableLimits = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(items);
        limits ??= new();
        tableLimits ??= new();
        tableLimits.CheckCounts(1, 1);
        limits.Check(0, Header);
        int budget = (int)Math.Min(Math.Min(FrozenCollectionLimits.MaxBytes, limits.Bytes),
            Math.Min(Math.Min(tableLimits.BuildBytes, tableLimits.ReferencedBytes),
                Math.Min(tableLimits.BlobBytes, tableLimits.StoredBytes)));
        FrozenTableLimits.Check("collection header", Header, budget);
        var (blob, bytes) = Encode(schema, items, limits, budget, null, Header, token);
        var binding = new FrozenBinding(blob, schema.TypeId, 0, blob.Length);
        if (ReferenceEquals(destination, Stream.Null)) return FrozenIndex.Describe([binding], tableLimits, token);
        return FrozenTable.Create(destination, [binding],
            _ => new MemoryStream(bytes, 0, (int)blob.Length, false), tableLimits, token);
    }

    private static (FrozenBlob Blob, byte[] Bytes) Encode(FrozenCollectionSchema schema,
        IEnumerable<FrozenItem> items, FrozenCollectionLimits limits, int budget, int? expected,
        int minimum, CancellationToken token, bool describe = false)
    {
        token.ThrowIfCancellationRequested();
        // Only declared arrays have both a known header and final row order.
        // Index-only builds can hash complete prefixes and reuse their space.
        bool incremental = describe && expected.HasValue && schema.Kind == FrozenKind.Array;
        int flushed = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var output = new MemoryStream(incremental ? Math.Min(minimum, FrozenTable.ChunkBytes) : minimum);
        output.Write(Magic);
        output.Write(Convert.FromHexString(schema.TypeId));
        Span<byte> declared = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(declared, expected.GetValueOrDefault());
        output.Write(declared);
        int count = 0;
        List<(Row Key, int End)>? order = schema.Kind == FrozenKind.Array ? null : [];
        int width = expected is > 0 ? (minimum - Header) / expected.Value : 0;
        using (var producer = items.GetEnumerator())
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!producer.MoveNext()) break;
                token.ThrowIfCancellationRequested();
                if (count == expected) throw new InvalidDataException("More frozen items than declared.");
                limits.Check(++count, flushed + (int)output.Length);
                if (incremental && output.Length + width > FrozenTable.ChunkBytes)
                {
                    AppendHash(output.GetBuffer(), (int)output.Length);
                    flushed += (int)output.Length;
                    output.SetLength(0);
                }
                var item = producer.Current;
                int start = (int)output.Length;
                int available = expected.HasValue ? budget - width * (expected.Value - count) : budget;
                ValueCodec.Write(output, schema.ElementOrKey, item.Item, available, flushed);
                var key = new Row(start, (int)output.Length);
                if (schema.MapValue != null)
                    ValueCodec.Write(output, schema.MapValue, item.Value ?? throw new InvalidDataException("Missing value."), available);
                else if (item.Value != null) throw new InvalidDataException("Unexpected map value.");
                order?.Add((key, (int)output.Length));
            }
        }
        token.ThrowIfCancellationRequested();
        if (expected.HasValue && count != expected.Value) throw new InvalidDataException("Fewer frozen items than declared.");
        int length = (int)output.Length;
        var bytes = output.GetBuffer();
        if (!expected.HasValue) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), count);
        if (order != null)
        {
            try
            {
                order.Sort((x, y) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Key(bytes, x.Key).SequenceCompareTo(Key(bytes, y.Key));
                });
            }
            catch (InvalidOperationException e) when (e.InnerException is OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                throw;
            }
            // Already canonical input needs no second payload buffer.
            byte[]? sorted = null;
            int at = Header;
            for (int i = 0; i < order.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (key, end) = order[i];
                if (i > 0 && Key(bytes, order[i - 1].Key).SequenceEqual(Key(bytes, key)))
                    throw new InvalidDataException("Duplicate frozen key.");
                if (sorted == null && key.Start != at)
                {
                    sorted = new byte[length];
                    bytes.AsSpan(0, at).CopyTo(sorted);
                }
                if (sorted != null) bytes.AsSpan(key.Start, end - key.Start).CopyTo(sorted.AsSpan(at));
                at += end - key.Start;
            }
            if (sorted != null) bytes = sorted;
        }
        AppendHash(bytes, length);
        return (new(flushed + length, Convert.ToHexStringLower(hash.GetHashAndReset())), incremental ? [] : bytes);

        void AppendHash(byte[] buffer, int size)
        {
            for (int i = 0; i < size; i += FrozenTable.ChunkBytes)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, i, Math.Min(size - i, FrozenTable.ChunkBytes));
            }
        }
    }

    /// <summary>Supply the slot reference and schema independently of the untrusted frame.</summary>
    public static FrozenCollection Open(FrozenTable table, int slot, FrozenReference expected,
        FrozenCollectionSchema schema, FrozenCollectionLimits? limits = null, CancellationToken token = default)
    {
        var window = Preflight(table, slot, expected, schema, token);
        (limits ?? new()).Check(window.Count, window.View.Count);
        return Materialize(window, token);
    }

    internal readonly record struct Window(FrozenBytes View, FrozenCollectionSchema Schema, int Count);

    // Resolve a bounded immutable view. Only its fixed header is read here.
    internal static Window Preflight(FrozenTable table, int slot, FrozenReference expected,
        FrozenCollectionSchema schema, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(schema);
        if (schema.TypeId != expected.TypeId) throw new InvalidDataException("Wrong collection schema.");
        var view = table.Resolve(slot, expected);
        if (view.Count < Header) throw new InvalidDataException("Incomplete collection header.");
        Span<byte> header = stackalloc byte[Header];
        view.Slice(0, Header).CopyTo(header);
        if (!header[..8].SequenceEqual(Magic) || !header[8..40].SequenceEqual(Convert.FromHexString(schema.TypeId)))
            throw new InvalidDataException("Wrong frozen collection format or type.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[40..]);
        FrozenCollectionLimits.CheckFormat(count, view.Count);
        int width = MinimumWidth(schema.ElementOrKey) + (schema.MapValue == null ? 0 : MinimumWidth(schema.MapValue));
        if (count > (view.Count - Header) / width) throw new InvalidDataException("Impossible collection count.");
        return new(view, schema, count);
    }

    private static bool FixedWidth(FrozenShape shape)
    {
        if (shape.Port is "text" or "bytes" or "lines") return false;
        foreach (var field in shape.Fields)
            if (!FixedWidth(field.Type)) return false;
        return true;
    }

    internal static FrozenCollection Materialize(Window window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (view, schema, count) = window;
        bool fixedRows = FixedWidth(schema.ElementOrKey) && (schema.MapValue == null || FixedWidth(schema.MapValue));
        var rows = fixedRows ? null : new Row[count];
        Scan(window, rows, token);
        if (!view.IsWhole)
        {
            // Charge and retain just this window, even inside a much larger blob.
            var bytes = new byte[view.Count];
            for (int i = 0; i < bytes.Length; i += FrozenTable.ChunkBytes)
            {
                token.ThrowIfCancellationRequested();
                view.Slice(i, Math.Min(bytes.Length - i, FrozenTable.ChunkBytes)).CopyTo(bytes.AsSpan(i));
            }
            view = new FrozenBytes(bytes, 0, bytes.Length);
        }
        token.ThrowIfCancellationRequested();
        return new(window, rows, view);
    }

    // Structural verification borrows even proper slices. No payload or index escapes.
    internal static void Validate(Window window) => Scan(window, null, default);

    private static void Scan(Window window, Row[]? rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (view, schema, count) = window;
        var bytes = view.Span;
        Row previous = default;
        int at = Header;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int start = at;
            ScanItem(schema.ElementOrKey);
            var row = new Row(start, at);
            if (i > 0 && schema.Kind != FrozenKind.Array && Key(bytes, previous).SequenceCompareTo(Key(bytes, row)) >= 0)
                throw new InvalidDataException("Expected strictly increasing frozen keys.");
            if (rows != null) rows[i] = row;
            previous = row;
            if (schema.MapValue != null) ScanItem(schema.MapValue);
        }
        if (at != bytes.Length) throw new InvalidDataException("Trailing collection data.");
        token.ThrowIfCancellationRequested();

        void ScanItem(FrozenShape shape)
        {
            // Bound the entire tree before visiting leaves. Each field
            // advances one shared cursor within this item's window.
            var item = view.Span.Slice(at, Math.Min(ValueCodec.MaxValue, view.Count - at));
            int consumed = 0;
            ValueCodec.Scan(item, ref consumed, shape, token);
            at += consumed;
        }
    }

    private static ReadOnlySpan<byte> Key(ReadOnlySpan<byte> data, Row row) => data[row.Start..row.EndOfKey];

    private Row Index(int index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (rows != null) return rows[index];
        // The complete scan established Count * stride == data.Count - Header.
        int start = Header + index * stride;
        return new Row(start, start + keyWidth);
    }

    /// <summary>Array element, canonical set member or map value at position.</summary>
    public object At(int index)
    {
        var row = Index(index);
        return Schema.MapValue == null ? ValueCodec.Read(Key(data.Span, row), Schema.ElementOrKey)
            : ValueCodec.Read(data.Span[row.EndOfKey..], Schema.MapValue);
    }

    public object KeyAt(int index) => Schema.Kind != FrozenKind.Array
        ? ValueCodec.Read(Key(data.Span, Index(index)), Schema.ElementOrKey)
        : throw new InvalidOperationException("An array has no keys.");

    public bool Contains(object key) => Find(key) >= 0;

    public bool TryGet(object key, [NotNullWhen(true)] out object? value)
    {
        int index = Find(key);
        value = index < 0 ? null : At(index);
        return index >= 0;
    }

    private int Find(object key)
    {
        if (Schema.Kind == FrozenKind.Array) throw new InvalidOperationException("An array has no keys.");
        if (ValueCodec.OutsideKeyEncoding(Schema.ElementOrKey, key)) return -1;
        using var buffer = new MemoryStream();
        ValueCodec.Write(buffer, Schema.ElementOrKey, key, ValueCodec.MaxValue);
        var needle = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        int low = 0, high = Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            int order = Key(data.Span, Index(middle)).SequenceCompareTo(needle);
            if (order == 0) return middle;
            if (order < 0) low = middle + 1;
            else high = middle - 1;
        }
        return -1;
    }
}
