// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Monad.Computation.Frozen;

public readonly record struct FrozenBlob(long Length, string Sha256);
public readonly record struct FrozenBinding(FrozenBlob Blob, string TypeId, long Offset, long Length);
public readonly record struct FrozenReference(string Id, string TypeId)
{
    public static string RawBytesTypeId { get; } = Convert.ToHexStringLower(
        SHA256.HashData("give.frozen.type.v1\0raw-bytes.v1\0bytes"u8));
}

/// <summary>Local policy for one transfer. Structural validity is independent of these limits.</summary>
public sealed record FrozenTableLimits(int Blobs = 1024, int Bindings = 65536, int BlobBytes = 16 << 20,
    long StoredBytes = 32L << 20, long ReferencedBytes = 256L << 20, long BuildBytes = 64L << 20)
{
    /// <summary>Reject invalid policy and known lower bounds before producing data.
    /// Final admission checks exact counts after deduplicating the payloads.</summary>
    public void CheckCounts(int blobs, int bindings)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blobs);
        ArgumentOutOfRangeException.ThrowIfNegative(bindings);
        if (Blobs < 0 || Bindings < 0 || BlobBytes < 0 || StoredBytes < 0 || ReferencedBytes < 0 || BuildBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(FrozenTableLimits));
        Check(nameof(Blobs), blobs, Blobs);
        Check(nameof(Bindings), bindings, Bindings);
    }

    internal static void Check(string name, long size, long limit)
    {
        if (size > limit) throw new FrozenTableLimitException(name, size, limit);
    }
}

public sealed class FrozenTableLimitException(string resource, long required, long limit)
    : InvalidOperationException($"Frozen table needs {required} {resource}, limit {limit}.")
{
    public string Resource { get; } = resource;
    public long Required { get; } = required;
    public long Limit { get; } = limit;
}

/// <summary>Verified immutable descriptors in program occurrence order.</summary>
public sealed class FrozenIndex
{
    public const int MaxBlobs = 4096, MaxBindings = 65536, MaxBlobBytes = 256 << 20;
    public const long MaxStoredBytes = 1L << 30, MaxReferencedBytes = 256L << 30;
    internal const int Header = 16;
    private const int BlobSize = 40, BindingSize = 112;
    private static ReadOnlySpan<byte> Magic => "GIVETB01"u8;
    private static ReadOnlySpan<byte> Domain => "FrozenResources/reference/1\0"u8;

    private readonly FrozenBlob[] blobs;
    private readonly Slot[] slots;
    internal readonly record struct Slot(FrozenReference Key, int Blob, int Offset, int Count);
    public int BlobCount => blobs.Length;
    public int BindingCount => slots.Length;
    public long StoredBytes { get; }
    public long ReferencedBytes { get; }
    public string Pin { get; }

    internal FrozenBlob BlobAt(int i) => blobs[i];
    internal Slot At(int i) => (uint)i < slots.Length ? slots[i] : throw new ArgumentOutOfRangeException(nameof(i));
    public FrozenReference ReferenceAt(int slot) => At(slot).Key;
    public int LengthAt(int slot) => At(slot).Count;

    public void ValidateBindings(ReadOnlySpan<FrozenReference> expected)
    {
        Require(expected.Length == slots.Length, "Wrong frozen binding count.");
        for (int i = 0; i < slots.Length; i++)
            if (expected[i] != slots[i].Key) throw new InvalidDataException($"Wrong frozen binding at {i}.");
    }

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidDataException(error);
    }

    internal static void CheckId(string digest) =>
        Require(digest is { Length: 64 } && digest.All(char.IsAsciiHexDigitLower), "Expected lowercase SHA-256.");

    private static void CheckBlob(FrozenBlob blob) =>
        Require(blob.Length is >= 0 and <= MaxBlobBytes, "Invalid frozen blob length.");

    private static int Size(int count, int uses, FrozenTableLimits? limits)
    {
        Require(count is >= 0 and <= MaxBlobs && uses is >= 0 and <= MaxBindings && count <= uses && (count == 0) == (uses == 0),
            "Invalid frozen table counts.");
        limits?.CheckCounts(count, uses);
        return Header + count * BlobSize + uses * BindingSize;
    }

    internal static int DirectorySize(ReadOnlySpan<byte> header, FrozenTableLimits? limits)
    {
        Require(header.StartsWith(Magic), "Unknown frozen table version.");
        return Size(BinaryPrimitives.ReadInt32LittleEndian(header[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(header[12..]), limits);
    }

    private static void Identity(ReadOnlySpan<byte> descriptor, Span<byte> output)
    {
        Span<byte> input = stackalloc byte[Domain.Length + 80];
        Domain.CopyTo(input);
        descriptor.CopyTo(input[Domain.Length..]);
        SHA256.HashData(input, output);
    }

    /// <summary>Validate a producer's binding vector before writing any frame.
    /// This descriptor alone does not authenticate payload bytes.</summary>
    public static FrozenIndex Describe(ReadOnlySpan<FrozenBinding> bindings, FrozenTableLimits limits,
        CancellationToken token = default) => new(Encode(bindings, limits, token), null, limits, token);

    internal static byte[] Encode(ReadOnlySpan<FrozenBinding> source, FrozenTableLimits limits,
        CancellationToken token)
    {
        Require(source.Length <= MaxBindings, "Invalid frozen binding count.");
        limits.CheckCounts(0, source.Length);
        var bindings = source.ToArray();
        var blobs = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var item in bindings)
        {
            token.ThrowIfCancellationRequested();
            CheckId(item.Blob.Sha256);
            CheckBlob(item.Blob);
            if (blobs.TryAdd(item.Blob.Sha256, item.Blob.Length))
                Size(blobs.Count, bindings.Length, limits);
            else Require(blobs[item.Blob.Sha256] == item.Blob.Length, "Conflicting frozen blob lengths.");
        }
        byte[] data = new byte[Size(blobs.Count, bindings.Length, limits)];
        Magic.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), blobs.Count);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), bindings.Length);
        var tail = data.AsSpan(Header);
        foreach (var (digest, length) in blobs)
        {
            token.ThrowIfCancellationRequested();
            Convert.FromHexString(digest).CopyTo(tail);
            BinaryPrimitives.WriteInt64LittleEndian(tail[32..], length);
            tail = tail[BlobSize..];
        }
        foreach (var item in bindings)
        {
            token.ThrowIfCancellationRequested();
            CheckId(item.TypeId);
            Convert.FromHexString(item.TypeId).CopyTo(tail[32..]);
            Convert.FromHexString(item.Blob.Sha256).CopyTo(tail[64..]);
            BinaryPrimitives.WriteInt64LittleEndian(tail[96..], item.Offset);
            BinaryPrimitives.WriteInt64LittleEndian(tail[104..], item.Length);
            Identity(tail[32..BindingSize], tail[..32]);
            tail = tail[BindingSize..];
        }
        return data;
    }

    // The producer and both consumers run exactly the same directory checks.
    internal FrozenIndex(ReadOnlySpan<byte> data, string? expected, FrozenTableLimits? limits,
        CancellationToken token)
    {
        Require(data.Length == DirectorySize(data, limits), "Wrong frozen directory size.");
        Pin = Convert.ToHexStringLower(SHA256.HashData(data));
        Require(expected == null || expected == Pin, "Unapproved frozen table.");
        blobs = new FrozenBlob[BinaryPrimitives.ReadInt32LittleEndian(data[8..])];
        slots = new Slot[BinaryPrimitives.ReadInt32LittleEndian(data[12..])];
        var ids = new Dictionary<string, int>(blobs.Length, StringComparer.Ordinal);
        var tail = data[Header..];
        for (int i = 0; i < blobs.Length; i++, tail = tail[BlobSize..])
        {
            token.ThrowIfCancellationRequested();
            string digest = Convert.ToHexStringLower(tail[..32]);
            Require(i == 0 || string.CompareOrdinal(blobs[i - 1].Sha256, digest) < 0,
                "Duplicate or unordered frozen blob.");
            var blob = blobs[i] = new(BinaryPrimitives.ReadInt64LittleEndian(tail[32..]), digest);
            CheckBlob(blob);
            StoredBytes += blob.Length;
            Require(StoredBytes <= MaxStoredBytes, "Frozen storage limit.");
            if (limits != null)
                FrozenTableLimits.Check(nameof(limits.BlobBytes), blob.Length, limits.BlobBytes);
            ids.Add(digest, i);
        }
        var seen = new bool[blobs.Length];
        Span<byte> id = stackalloc byte[32];
        for (int i = 0; i < slots.Length; i++, tail = tail[BindingSize..])
        {
            token.ThrowIfCancellationRequested();
            Identity(tail[32..BindingSize], id);
            Require(id.SequenceEqual(tail[..32]), "Frozen reference identity mismatch.");
            Require(ids.TryGetValue(Convert.ToHexStringLower(tail[64..96]), out int target), "Unknown frozen blob.");
            long start = BinaryPrimitives.ReadInt64LittleEndian(tail[96..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(tail[104..]);
            long available = blobs[target].Length;
            Require(start >= 0 && start <= available && length >= 0 && length <= available - start,
                "Frozen window outside blob.");
            ReferencedBytes += length;
            Require(ReferencedBytes <= MaxReferencedBytes, "Frozen reference limit.");
            seen[target] = true;
            slots[i] = new(new(Convert.ToHexStringLower(id), Convert.ToHexStringLower(tail[32..64])),
                target, (int)start, (int)length);
        }
        Require(!seen.Contains(false), "Unreferenced frozen blob.");
        if (limits != null)
        {
            FrozenTableLimits.Check(nameof(limits.StoredBytes), StoredBytes, limits.StoredBytes);
            FrozenTableLimits.Check(nameof(limits.ReferencedBytes), ReferencedBytes, limits.ReferencedBytes);
        }
    }
}
