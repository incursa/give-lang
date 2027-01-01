// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using FrozenResources;

namespace FrozenReads;

/// <summary>Per-transition limits. Overlap includes the entire previous generation.</summary>
public sealed record PoolBudget(int Plans = 256, int Bindings = 4096, int Blobs = 1024,
    long Referenced = 1L << 30, int PerBlob = 16 << 20, long Stored = 32L << 20,
    long BuildBytes = 32L << 20, long Overlap = 64L << 20, long RetiredBytes = 32L << 20,
    int Invalidations = 256);

public readonly record struct PoolCost(int Plans, int Bindings, int Blobs, long Referenced,
    long Stored, long BuildBytes, long Overlap, long RetiredBytes, int Invalidations);

/// <summary>An immutable, ordered set of approved readers. No global cache or file handles.</summary>
public sealed class SharedPool
{
    public const int MaxPlans = 4096, MaxBindings = 65536, MaxBlobs = 4096;
    public const long MaxStored = 1L << 30, MaxReferenced = 256L << 30;
    private readonly Dictionary<Blob, byte[]> storage;
    private readonly Dictionary<FrozenRef, PublishedByteHandle> handles;
    private readonly ExternalBytes.Linked[] plans;
    private readonly string[] pins;
    public string Pin { get; }
    public PoolCost Cost { get; }

    private SharedPool(string pin, PoolCost cost, Dictionary<Blob, byte[]> storage,
        Dictionary<FrozenRef, PublishedByteHandle> handles, ExternalBytes.Linked[] plans, string[] pins) =>
        (Pin, Cost, this.storage, this.handles, this.plans, this.pins) = (pin, cost, storage, handles, plans, pins);

    public ExternalBytes.Linked this[int slot] => (uint)slot < plans.Length ? plans[slot] :
        throw new ArgumentOutOfRangeException(nameof(slot));

    // For the trusted producer. Fixed-size plan digests commit to the checked
    // scalar code, typed windows and order. Never take approval from the stream.
    public static string Commitment(ReadOnlySpan<ExternalBytes> readers)
    {
        if (readers.Length is < 1 or > MaxPlans) throw new InvalidDataException("Invalid pool size.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("FrozenReads/shared-pool/1\0"u8);
        foreach (var reader in readers)
        {
            ArgumentNullException.ThrowIfNull(reader);
            hash.AppendData(Convert.FromHexString(reader.Pin));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Limit(long count, long allowed, string name)
    {
        if (allowed < 0) throw new ArgumentOutOfRangeException(name);
        if (count > allowed) throw new ResidencyException($"Pool {name} needs {count}, allowed {allowed}.");
    }

    /// <summary>Reads a fresh exact-length stream per new digest. Takes ownership of each
    /// opened stream. Only the returned generation publishes the verified data.</summary>
    public static SharedPool Build(ReadOnlySpan<ExternalBytes> readers, string approvedPin,
        Func<Blob, Stream> open, PoolBudget budget, SharedPool? previous = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(open);
        Limit(readers.Length, budget.Plans, nameof(budget.Plans));
        if (readers.Length is < 1 or > MaxPlans) throw new InvalidDataException("Invalid pool size.");
        var input = readers.ToArray();
        if (Commitment(input) != approvedPin) throw new InvalidDataException("Unapproved pool.");
        var blobs = new Dictionary<string, Blob>(StringComparer.Ordinal);
        var locations = new Dictionary<FrozenRef, (Blob Blob, int Start, int Count)>();
        var pins = new string[input.Length];
        int invalid = Math.Max(0, (previous?.plans.Length ?? 0) - input.Length), bindings = 0;
        long stored = 0, referenced = 0, build = 0;
        for (int i = 0; i < input.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var reader = input[i];
            pins[i] = reader.Pin;
            if (previous != null && i < previous.pins.Length && previous.pins[i] != reader.Pin) invalid++;
            bindings += reader.BindingCount;
            referenced += reader.ReferencedBytes;
            if (bindings > MaxBindings || referenced > MaxReferenced)
                throw new InvalidDataException("Pool reference limit.");
            Limit(bindings, budget.Bindings, nameof(budget.Bindings));
            Limit(referenced, budget.Referenced, nameof(budget.Referenced));
            foreach (var key in reader.Uses)
            {
                var location = reader.Tables.Locate(key);
                if (!locations.TryAdd(key, location) && locations[key] != location)
                    throw new InvalidDataException("Conflicting pool reference.");
                var blob = location.Blob;
                if (!blobs.TryAdd(blob.Sha256, blob))
                {
                    if (blobs[blob.Sha256] != blob) throw new InvalidDataException("Conflicting blob length.");
                    continue;
                }
                stored += blob.Length;
                if (blobs.Count > MaxBlobs || stored > MaxStored)
                    throw new InvalidDataException("Pool storage limit.");
                Limit(blob.Length, budget.PerBlob, nameof(budget.PerBlob));
                Limit(blobs.Count, budget.Blobs, nameof(budget.Blobs));
                if (previous?.storage.ContainsKey(blob) != true) build += blob.Length;
            }
        }
        long overlap = (previous?.Cost.Stored ?? 0) + build;
        long retired = overlap - stored;
        Limit(stored, budget.Stored, nameof(budget.Stored));
        Limit(build, budget.BuildBytes, nameof(budget.BuildBytes));
        Limit(overlap, budget.Overlap, nameof(budget.Overlap));
        Limit(retired, budget.RetiredBytes, nameof(budget.RetiredBytes));
        Limit(invalid, budget.Invalidations, nameof(budget.Invalidations));
        var cost = new PoolCost(input.Length, bindings, blobs.Count, referenced, stored, build,
            overlap, retired, invalid);

        var storage = new Dictionary<Blob, byte[]>(blobs.Count);
        foreach (var blob in blobs.Values)
        {
            token.ThrowIfCancellationRequested();
            if (previous != null && previous.storage.TryGetValue(blob, out var existing))
            {
                storage.Add(blob, existing);
                continue;
            }
            using var stream = open(blob) ?? throw new InvalidDataException("Missing frozen input.");
            if (stream.CanSeek && stream.Length - stream.Position != blob.Length)
                throw new InvalidDataException("Wrong frozen input length.");
            // Never give a provider the final buffer or another provider's scratch.
            var bytes = FrozenStore.ReadBlob(stream, blob, new byte[Math.Min(65536,(int)blob.Length)], token);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Trailing frozen input.");
            storage.Add(blob, bytes);
        }

        var handles = new Dictionary<FrozenRef, PublishedByteHandle>(locations.Count);
        foreach (var (key, range) in locations)
        {
            token.ThrowIfCancellationRequested();
            handles.Add(key, previous != null && previous.handles.TryGetValue(key, out var handle)
                ? handle : new(key, storage[range.Blob].AsMemory(range.Start, range.Count)));
        }
        var plans = new ExternalBytes.Linked[input.Length];
        for (int i = 0; i < plans.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            plans[i] = previous != null && i < previous.pins.Length && previous.pins[i] == pins[i]
                ? previous.plans[i] : new(input[i], key => handles[key]);
        }
        token.ThrowIfCancellationRequested();
        return new(approvedPin, cost, storage, handles, plans, pins);
    }
}
