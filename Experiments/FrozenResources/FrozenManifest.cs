// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace FrozenResources;

/// <summary>Opaque type identity supplied by the schema layer. Neither field is an ordinal.</summary>
public readonly record struct FrozenRef(string Id, string TypeId);

public sealed record Residency(long Bytes = 32L << 20, int Blobs = 1024, int BytesPerBlob = 16 << 20);
public sealed class ResidencyException(string message) : Exception(message);

/// <summary>Canonical descriptor metadata. Use Verify for streaming validation or Load
/// for independently verified residency. Neither path infers the meaning of a type.</summary>
public sealed class FrozenManifest
{
    private static ReadOnlySpan<byte> Magic => "FRZMAN01"u8;
    private static ReadOnlySpan<byte> Domain => "FrozenResources/reference/1\0"u8;
    private const int Header = 16, BlobSize = 40, RefSize = 112;
    private const int MaxBlobs = 4096, MaxRefs = 65536, MaxBlob = 256 << 20;
    private const long MaxStored = 1L << 30, MaxReferenced = 256L << 30;
    public const int MaxEncodedBytes = Header + MaxBlobs * BlobSize + MaxRefs * RefSize;

    private readonly Manifest layout;
    private readonly FrozenRef[] handles;
    private readonly Dictionary<string, int> lookup;
    public string Pin { get; }
    public long StoredBytes { get; }
    public long ReferencedBytes { get; }
    public int BlobCount => layout.Blobs.Length;
    public int ReferenceCount => handles.Length;
    public FrozenRef[] ExportReferences() => (FrozenRef[])handles.Clone();

    private FrozenManifest(Manifest layout, FrozenRef[] handles, string pin, long stored, long referenced)
    {
        this.layout = layout;
        this.handles = handles;
        Pin = pin;
        StoredBytes = stored;
        ReferencedBytes = referenced;
        lookup = new(handles.Length, StringComparer.Ordinal);
        for (int i = 0; i < handles.Length; i++) lookup.Add(handles[i].Id, i);
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private static void CheckId(string value) =>
        Require(value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower), "Expected lowercase SHA-256 identity.");

    private static string Digest(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static long Charge(long current, long amount, long max)
    {
        Require(amount >= 0 && amount <= max - current, "Aggregate frozen model limit.");
        return current + amount;
    }

    private static int Size(int blobs, int refs)
    {
        Require((uint)blobs <= MaxBlobs && (uint)refs <= MaxRefs, "Frozen manifest count limit.");
        return Header + blobs * BlobSize + refs * RefSize;
    }

    // The 80 bytes following the ID on wire are exactly the hash preimage after the domain.
    private static void Describe(Span<byte> target, string type, string blob, Window range)
    {
        Convert.FromHexString(type).CopyTo(target);
        Convert.FromHexString(blob).CopyTo(target[32..]);
        BinaryPrimitives.WriteInt64LittleEndian(target[64..], range.Offset);
        BinaryPrimitives.WriteInt64LittleEndian(target[72..], range.Length);
    }

    private static string Identity(ReadOnlySpan<byte> descriptor)
    {
        Span<byte> input = stackalloc byte[Domain.Length + 80];
        Domain.CopyTo(input);
        descriptor.CopyTo(input[Domain.Length..]);
        return Digest(input);
    }

    // The returned use list is in source occurrence order. The manifest and payload
    // are independent of that order. Repeated uses retain independent plan sites.
    public static (FrozenManifest Model, FrozenRef[] Uses) Build(FrozenStore store,
        ReadOnlySpan<string> types, Stream payload, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Require(types.Length == store.WindowCount, "Expected one type per occurrence.");
        Size(store.BlobCount, types.Length);
        var result = Index(store.ExportIndex(), types, token, out var order);
        store.WriteOrdered(payload, order, token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    // A trusted producer can commit to one blob before the host opens it.
    // The descriptor alone never authorizes or supplies a resident value.
    public static (FrozenManifest Model, FrozenRef Use) DescribeBlob(Blob blob, string type,
        long offset, long length)
    {
        CheckId(blob.Sha256);
        Require(blob.Length is >= 0 and <= MaxBlob, "Frozen blob length limit.");
        Require(offset >= 0 && offset <= blob.Length && length >= 0 && length <= blob.Length - offset,
            "Frozen reference outside blob.");
        var result = Index(new([blob], [new(0, offset, length)]), [type], default, out _);
        return (result.Model, result.Uses[0]);
    }

    internal (Blob Blob, int Start, int Count) Locate(FrozenRef reference)
    {
        var w = layout.Windows[Find(reference)];
        return (layout.Blobs[w.Resource], checked((int)w.Offset), checked((int)w.Length));
    }

    private static (FrozenManifest Model, FrozenRef[] Uses) Index(Manifest original,
        ReadOnlySpan<string> types, CancellationToken token, out int[] order)
    {
        order = Enumerable.Range(0, original.Blobs.Length)
            .OrderBy(i => original.Blobs[i].Sha256, StringComparer.Ordinal).ToArray();
        var inverse = new int[order.Length];
        var blobs = ImmutableArray.CreateBuilder<Blob>(order.Length);
        long stored = 0;
        foreach (int i in order)
        {
            var b = original.Blobs[i];
            Require(b.Length <= MaxBlob, "Frozen blob length limit.");
            stored = Charge(stored, b.Length, MaxStored);
            inverse[i] = blobs.Count;
            blobs.Add(b);
        }

        var uses = new FrozenRef[types.Length];
        var unique = new SortedDictionary<string, (string Type, Window Range)>(StringComparer.Ordinal);
        Span<byte> descriptor = stackalloc byte[80];
        long referenced = 0;
        for (int i = 0; i < uses.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string type = types[i];
            CheckId(type);
            var w = original.Windows[i];
            var range = w with { Resource = inverse[w.Resource] };
            Describe(descriptor, type, blobs[range.Resource].Sha256, range);
            string id = Identity(descriptor);
            uses[i] = new(id, type);
            if (unique.TryGetValue(id, out var old))
                Require(old == (type, range), "Conflicting reference identity.");
            else
            {
                referenced = Charge(referenced, range.Length, MaxReferenced);
                unique.Add(id, (type, range));
            }
        }
        var layout = new Manifest(blobs.MoveToImmutable(), [.. unique.Values.Select(v => v.Range)]);
        FrozenRef[] handles = [.. unique.Select(e => new FrozenRef(e.Key, e.Value.Type))];
        string pin = Digest(Encode(layout, handles));
        var model = new FrozenManifest(layout, handles, pin, stored, referenced);
        return (model, uses);
    }

    public byte[] Encode() => Encode(layout, handles);

    private static byte[] Encode(Manifest layout, FrozenRef[] refs)
    {
        byte[] result = new byte[Size(layout.Blobs.Length, refs.Length)];
        Magic.CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), layout.Blobs.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), refs.Length);
        var next = result.AsSpan(Header);
        foreach (var b in layout.Blobs)
        {
            Convert.FromHexString(b.Sha256).CopyTo(next);
            BinaryPrimitives.WriteInt64LittleEndian(next[32..], b.Length);
            next = next[BlobSize..];
        }
        for (int i = 0; i < refs.Length; i++)
        {
            var w = layout.Windows[i];
            Convert.FromHexString(refs[i].Id).CopyTo(next);
            Describe(next[32..], refs[i].TypeId, layout.Blobs[w.Resource].Sha256, w);
            next = next[RefSize..];
        }
        return result;
    }

    private static void Fill(Stream input, Span<byte> target, CancellationToken token)
    {
        while (!target.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int n = input.Read(target[..Math.Min(target.Length, 65536)]);
            Require(n > 0 && n <= Math.Min(target.Length, 65536), "Truncated manifest or invalid read.");
            target = target[n..];
        }
    }

    // The count bounds precede allocation. Decode uses a private snapshot, so a
    // stream cannot subsequently modify the bytes validated against trustedPin.
    public static FrozenManifest Read(Stream input, string trustedPin, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        CheckId(trustedPin);
        Span<byte> header = stackalloc byte[Header];
        Fill(input, header, token);
        Require(header[..8].SequenceEqual(Magic), "Unknown frozen manifest.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        int refs = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        int size = Size(count, refs);
        if (input.CanSeek) Require(input.Length - input.Position == size - Header, "Wrong manifest length.");
        byte[] bytes = new byte[size];
        header.CopyTo(bytes);
        Fill(input, bytes.AsSpan(Header), token);
        Require(input.ReadByte() < 0, "Trailing manifest data.");
        Require(Digest(bytes) == trustedPin, "Frozen manifest pin mismatch.");
        var next = bytes.AsSpan(Header);
        var blobs = ImmutableArray.CreateBuilder<Blob>(count);
        var ids = new Dictionary<string, int>(count, StringComparer.Ordinal);
        long stored = 0, referenced = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            string digest = Convert.ToHexStringLower(next[..32]);
            Require(i == 0 || string.CompareOrdinal(blobs[i-1].Sha256, digest) < 0,
                "Duplicate or unordered frozen blob.");
            long length = BinaryPrimitives.ReadInt64LittleEndian(next[32..]);
            Require(length is >= 0 and <= MaxBlob, "Frozen blob length limit.");
            stored = Charge(stored, length, MaxStored);
            ids.Add(digest, i);
            blobs.Add(new(length, digest));
            next = next[BlobSize..];
        }

        var handles = new FrozenRef[refs];
        var windows = ImmutableArray.CreateBuilder<Window>(refs);
        var used = new bool[count];
        for (int i = 0; i < refs; i++)
        {
            token.ThrowIfCancellationRequested();
            string id = Convert.ToHexStringLower(next[..32]);
            Require(id == Identity(next[32..RefSize]), "Frozen reference identity mismatch.");
            Require(i == 0 || string.CompareOrdinal(handles[i-1].Id, id) < 0,
                "Duplicate or unordered frozen reference.");
            string type = Convert.ToHexStringLower(next[32..64]);
            Require(ids.TryGetValue(Convert.ToHexStringLower(next[64..96]), out int resource),
                "Unknown frozen blob.");
            long offset = BinaryPrimitives.ReadInt64LittleEndian(next[96..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(next[104..]);
            long available = blobs[resource].Length;
            Require(offset >= 0 && offset <= available && length >= 0 && length <= available - offset,
                "Frozen reference outside blob.");
            referenced = Charge(referenced, length, MaxReferenced);
            used[resource] = true;
            handles[i] = new(id, type);
            windows.Add(new(resource, offset, length));
            next = next[RefSize..];
        }
        Require(!used.Contains(false), "Unreferenced frozen blob.");
        token.ThrowIfCancellationRequested();
        return new(new(blobs.MoveToImmutable(), windows.MoveToImmutable()), handles, trustedPin, stored, referenced);
    }

    private int Find(FrozenRef reference)
    {
        if (reference.Id is not { Length: 64 } || !lookup.TryGetValue(reference.Id, out int i) ||
            handles[i].TypeId != reference.TypeId)
            throw new InvalidDataException("Unknown or mistyped frozen reference.");
        return i;
    }

    public long Length(FrozenRef reference) => layout.Windows[Find(reference)].Length;

    // Stream every payload for integrity. The schema owner checks the typed values.
    public void Verify(Stream payload, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (payload.CanSeek) Require(payload.Length - payload.Position == StoredBytes, "Wrong frozen payload length.");
        var scratch = new byte[65536];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var b in layout.Blobs)
        {
            token.ThrowIfCancellationRequested();
            for (long left = b.Length; left > 0;)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(left, scratch.Length);
                int read = payload.Read(scratch, 0, n);
                Require(read > 0 && read <= n, "Truncated frozen payload or invalid read.");
                hash.AppendData(scratch, 0, read);
                left -= read;
            }
            Require(Convert.ToHexStringLower(hash.GetHashAndReset()) == b.Sha256, "Frozen payload digest mismatch.");
        }
        Require(payload.ReadByte() < 0, "Trailing frozen payload.");
        token.ThrowIfCancellationRequested();
    }

    // Load always verifies its own source even if a previous stream passed Verify.
    public Resident Load(Stream payload, Residency host, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (host.Bytes < 0 || host.Blobs < 0 || host.BytesPerBlob < 0)
            throw new ArgumentOutOfRangeException(nameof(host));
        int largest = layout.Blobs.IsEmpty ? 0 : (int)layout.Blobs.Max(b => b.Length);
        if (StoredBytes > host.Bytes || BlobCount > host.Blobs || largest > host.BytesPerBlob)
            throw new ResidencyException($"Need {StoredBytes} bytes, {BlobCount} blobs, largest {largest} bytes. " +
                $"Host permits {host.Bytes} bytes, {host.Blobs} blobs, largest {host.BytesPerBlob} bytes.");
        var store = FrozenStore.Load(layout, FrozenStore.Commit(layout), payload,
            new(MaxStored, MaxReferenced, MaxBlobs, MaxRefs, MaxBlob), token);
        return new(this, store);
    }

    public sealed class Resident
    {
        private readonly FrozenManifest model;
        private readonly FrozenStore store;
        internal Resident(FrozenManifest model, FrozenStore store) => (this.model, this.store) = (model, store);
        public FrozenStore.View Resolve(FrozenRef reference) => store.Resolve(model.Find(reference));
    }
}
