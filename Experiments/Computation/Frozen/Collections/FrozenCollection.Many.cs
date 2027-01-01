// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation.Frozen;

/// <summary>One exact-length producer. Reuse this instance to share one enumeration across slots.</summary>
public sealed record FrozenSource(FrozenCollectionSchema Schema, int Count, IEnumerable<FrozenItem> Items);

public sealed partial class FrozenCollection
{
    private sealed class Production(FrozenSource source, int minimum)
    {
        public readonly FrozenSource Source = source;
        public readonly int Minimum = minimum;
        public int Uses;
        public FrozenBinding Binding;
    }

    /// <summary>Write a canonical table in source order to a fresh private destination.
    /// BuildBytes counts each distinct producer, StoredBytes each distinct encoded blob,
    /// and ReferencedBytes every slot. Stream.Null computes the same verified index
    /// without retaining payloads. Discard partial output on transfer failure.</summary>
    public static FrozenIndex CreateMany(Stream destination, IReadOnlyList<FrozenSource> sources,
        FrozenCollectionLimits? limits = null, FrozenTableLimits? tableLimits = null,
        CancellationToken token = default) =>
        Build(destination, sources, limits, tableLimits, token, forQuery:false);

    /// <summary>Like CreateMany, also enforce the limits needed to open a query
    /// over all slots. Each distinct encoded window contributes once. Known lower
    /// bounds are checked before any rows, exact totals before writing the frame.</summary>
    public static FrozenIndex CreateQueryTable(Stream destination, IReadOnlyList<FrozenSource> sources,
        FrozenCollectionLimits? limits = null, FrozenTableLimits? tableLimits = null,
        CancellationToken token = default) =>
        Build(destination, sources, limits, tableLimits, token, forQuery:true);

    private static FrozenIndex Build(Stream destination, IReadOnlyList<FrozenSource> sources,
        FrozenCollectionLimits? limits, FrozenTableLimits? tableLimits, CancellationToken token, bool forQuery)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(sources);
        if (!destination.CanWrite || destination.CanSeek && (destination.Position != 0 || destination.Length != 0))
            throw new ArgumentException("Expected an empty writable destination.", nameof(destination));
        limits ??= new();
        tableLimits ??= new();
        int count = sources.Count;
        if (count is < 0 or > FrozenIndex.MaxBindings) throw new InvalidDataException("Invalid frozen binding count.");
        tableLimits.CheckCounts(0, count);
        limits.Check(0, 0);
        var slots = new Production[count];
        var producers = new Dictionary<FrozenSource, Production>(ReferenceEqualityComparer.Instance);
        // A zero maximum marks a header group still awaiting its first payload.
        var largest = new Dictionary<(string Type, int Count), long>();
        int pending = 0;
        var blobs = new Dictionary<FrozenBlob, byte[]>();
        long build = 0, stored = 0, referenced = 0, rows = 0;
        // Snapshot the vector once. Distinct (schema, count) headers cannot
        // deduplicate. Equal headers may still have different payloads.
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = sources[i];
            if (source?.Schema == null || source.Items == null) throw new InvalidDataException($"Missing frozen source at {i}.");
            if (!producers.TryGetValue(source, out var job))
            {
                var schema = source.Schema;
                int size = CheckMinimum(source, limits, tableLimits);
                job = new(source, size);
                producers.Add(source, job);
                build += size;
                if (largest.TryAdd((schema.TypeId, source.Count), 0))
                {
                    pending++;
                    rows += source.Count;
                    stored += size;
                }
            }
            referenced += job.Minimum;
            job.Uses++;
            slots[i] = job;
        }
        CheckTotals();

        bool describe = ReferenceEquals(destination, Stream.Null);
        var bindings = new FrozenBinding[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var job = slots[i];
            if (job.Binding.Length == 0)
            {
                var source = job.Source;
                var schema = source.Schema;
                // Keep the minimum space owed to later producers and aliases.
                long extra = Math.Min(tableLimits.BuildBytes - build,
                    (Math.Min(tableLimits.ReferencedBytes, FrozenIndex.MaxReferencedBytes) - referenced) / job.Uses);
                var group = (schema.TypeId, source.Count);
                long previous = largest[group];
                if (previous == 0)
                {
                    pending--;
                    rows -= source.Count;
                    stored -= job.Minimum;
                }
                // A duplicate can fit even when there is no room for a new blob.
                long free = Math.Min(tableLimits.StoredBytes, FrozenIndex.MaxStoredBytes) - stored;
                long storage = Math.Max(previous, free);
                int budget = (int)Math.Min(Math.Min(FrozenCollectionLimits.MaxBytes, limits.Bytes),
                    Math.Min(Math.Min(tableLimits.BlobBytes, storage), job.Minimum + extra));
                var (blob, data) = Encode(schema, source.Items, limits, budget, source.Count, job.Minimum, token, describe);
                build += blob.Length - job.Minimum;
                referenced += (blob.Length - job.Minimum) * job.Uses;
                largest[group] = Math.Max(previous, blob.Length);
                if (blobs.TryAdd(blob, describe ? [] : data))
                {
                    stored += blob.Length;
                    rows += source.Count;
                }
                CheckTotals();
                job.Binding = new(blob, schema.TypeId, 0, blob.Length);
            }
            bindings[i] = job.Binding;
        }
        token.ThrowIfCancellationRequested();
        return describe ? FrozenIndex.Describe(bindings, tableLimits, token) :
            FrozenTable.Create(destination, bindings, b => new MemoryStream(blobs[b], 0, (int)b.Length, false), tableLimits, token);

        void CheckTotals()
        {
            int unique = pending + blobs.Count;
            if (unique > FrozenIndex.MaxBlobs || stored > FrozenIndex.MaxStoredBytes || referenced > FrozenIndex.MaxReferencedBytes)
                throw new InvalidDataException("Frozen table exceeds format bounds.");
            tableLimits.CheckCounts(unique, count);
            FrozenTableLimits.Check(nameof(tableLimits.BuildBytes), build, tableLimits.BuildBytes);
            FrozenTableLimits.Check(nameof(tableLimits.StoredBytes), stored, tableLimits.StoredBytes);
            FrozenTableLimits.Check(nameof(tableLimits.ReferencedBytes), referenced, tableLimits.ReferencedBytes);
            // Every binding here spans one complete blob. Its encoded header
            // identifies both the schema and row count, so equal blobs alias.
            if (forQuery) limits.CheckTotals(rows, stored);
        }
    }

    /// <summary>Validate one declaration's minimum encoded size before requesting
    /// a row. Variable-width payloads and totals still require CreateMany.</summary>
    public static int CheckMinimum(FrozenSource source, FrozenCollectionLimits limits, FrozenTableLimits tableLimits)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(tableLimits);
        ArgumentNullException.ThrowIfNull(source.Schema);
        limits.Check(source.Count, Header);
        var schema = source.Schema;
        int width = MinimumWidth(schema.ElementOrKey) + (schema.MapValue == null ? 0 : MinimumWidth(schema.MapValue));
        long size = Header + (long)source.Count * width;
        if (size > FrozenCollectionLimits.MaxBytes) throw new InvalidDataException("Collection exceeds format bounds.");
        limits.Check(source.Count, (int)size);
        FrozenTableLimits.Check(nameof(tableLimits.BlobBytes), size, tableLimits.BlobBytes);
        return (int)size;
    }

    private static int MinimumWidth(FrozenShape shape)
    {
        if (shape.Fields.IsEmpty) return shape.Port switch
        {
            "bool" or "bit" => 1,
            "char" or "text" or "bytes" or "lines" => 4,
            _ => Integral.Width(shape.Port) / 8
        };
        int width = 0;
        foreach (var field in shape.Fields) width += MinimumWidth(field.Type);
        return width;
    }
}
