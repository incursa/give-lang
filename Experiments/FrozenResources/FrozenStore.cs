// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace FrozenResources;

// Advisory, process-local types. These do not extend any Give profile.
public sealed record Limits(long StoredBytes = 32L << 20, long ReferencedBytes = 256L << 20,
    int Resources = 1024, int References = 65536, int ResourceBytes = 16 << 20,
    long BuilderInputBytes = 64L << 20)
{
    internal void Validate()
    {
        if (StoredBytes < 0 || ReferencedBytes < 0 || Resources < 0 || References < 0 ||
            ResourceBytes < 0 || ResourceBytes > Array.MaxLength || BuilderInputBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(Limits));
    }
}

public readonly record struct Blob(long Length, string Sha256);
public readonly record struct Window(int Resource, long Offset, long Length);
public sealed record Manifest(ImmutableArray<Blob> Blobs, ImmutableArray<Window> Windows);

public sealed class FrozenStore
{
    private const int Chunk = 65536;
    private readonly byte[][] bytes;
    private readonly Manifest index;
    internal int WindowCount => index.Windows.Length;
    internal int BlobCount => index.Blobs.Length;
    public Manifest ExportIndex() => new([.. index.Blobs.AsSpan()], [.. index.Windows.AsSpan()]);
    public string Pin { get; }
    public long StoredBytes { get; }
    public long ReferencedBytes { get; }

    private FrozenStore(byte[][] bytes, Manifest index, string pin, long stored, long referenced) =>
        (this.bytes, this.index, Pin, StoredBytes, ReferencedBytes) = (bytes, index, pin, stored, referenced);

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    private static long Charge(long used, long amount, long max, string resource)
    {
        if (amount < 0 || amount > max - used)
            throw new InvalidDataException($"{resource} limit {max}, used {used}, requested {amount}.");
        return used + amount;
    }

    private static bool Within(long size, long start, long count) =>
        start >= 0 && start <= size && count >= 0 && count <= size - start;

    private static void Counts(int resources, int references, Limits limits)
    {
        limits.Validate();
        Charge(0, resources, limits.Resources, nameof(limits.Resources));
        Charge(0, references, limits.References, nameof(limits.References));
    }

    private static long CheckWindows(ReadOnlySpan<Window> windows, ReadOnlySpan<Blob> blobs,
        Limits limits, CancellationToken token)
    {
        var used = new bool[blobs.Length];
        long total = 0;
        foreach (var w in windows)
        {
            token.ThrowIfCancellationRequested();
            Require((uint)w.Resource < blobs.Length, "Unknown frozen resource.");
            Require(Within(blobs[w.Resource].Length, w.Offset, w.Length), "Window outside frozen resource.");
            total = Charge(total, w.Length, limits.ReferencedBytes, nameof(limits.ReferencedBytes));
            used[w.Resource] = true;
        }
        Require(!used.Contains(false), "Unreferenced frozen resource.");
        return total;
    }

    // A future checked program would bind this commitment to the types and
    // occurrences using it. An input stream can supply neither trust nor types.
    internal static string Commit(Manifest index)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("FrozenResources/experiment/1"u8);
        void Number(long value)
        {
            Span<byte> data = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(data, value);
            hash.AppendData(data);
        }
        Number(index.Blobs.Length);
        foreach (var b in index.Blobs)
        {
            Number(b.Length);
            hash.AppendData(Convert.FromHexString(b.Sha256));
        }
        Number(index.Windows.Length);
        foreach (var w in index.Windows)
        {
            Number(w.Resource);
            Number(w.Offset);
            Number(w.Length);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string Digest(ReadOnlySpan<byte> data, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (!data.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(Chunk, data.Length);
            hash.AppendData(data[..n]);
            data = data[n..];
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // The evaluator supplies fully forced, validated values. Inputs are borrowed
    // for this call only. Equal payloads can share storage even for distinct uses.
    public static FrozenStore Freeze(ReadOnlySpan<ReadOnlyMemory<byte>> values, ReadOnlySpan<Window> references,
        Limits limits, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Counts(values.Length, references.Length, limits);
        var descriptors = new Blob[values.Length];
        long input = 0;
        for (int i = 0; i < values.Length; i++)
        {
            int length = values[i].Length;
            Charge(0, length, limits.ResourceBytes, nameof(limits.ResourceBytes));
            input = Charge(input, length, limits.BuilderInputBytes, nameof(limits.BuilderInputBytes));
            descriptors[i] = new(length, "");
        }
        var windows = references.ToArray();
        long referenced = CheckWindows(windows, descriptors, limits, token);
        var pool = new List<byte[]>();
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var blobs = ImmutableArray.CreateBuilder<Blob>();
        var ids = new int[values.Length];
        long stored = 0;
        for (int i = 0; i < values.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = values[i].Span;
            Require(source.Length == descriptors[i].Length, "Builder input changed size.");
            string digest = Digest(source, token);
            if (map.TryGetValue(digest, out int id))
            {
                Require(source.SequenceEqual(pool[id]), "Conflicting frozen payloads.");
                ids[i] = id;
                continue;
            }
            stored = Charge(stored, source.Length, limits.StoredBytes, nameof(limits.StoredBytes));
            byte[] owned = source.ToArray();
            Require(Digest(owned, token) == digest, "Builder input changed while freezing.");
            map.Add(digest, ids[i] = pool.Count);
            pool.Add(owned);
            blobs.Add(new(owned.Length, digest));
        }
        for (int i = 0; i < windows.Length; i++)
            windows[i] = windows[i] with { Resource = ids[windows[i].Resource] };
        var index = new Manifest(blobs.ToImmutable(), [.. windows]);
        string pin = Commit(index);
        token.ThrowIfCancellationRequested();
        return new([.. pool], index, pin, stored, referenced);
    }

    // Only the concatenated payloads are staged here. No new model encoding.
    // Untrusted streams may retain a supplied array, so isolate all stream I/O.
    public void WritePayload(Stream destination, CancellationToken token = default) =>
        WriteOrdered(destination, default, token);

    internal void WriteOrdered(Stream destination, ReadOnlySpan<int> order, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scratch = new byte[Chunk];
        for (int i = 0; i < bytes.Length; i++)
        {
            var blob = bytes[order.IsEmpty ? i : order[i]];
            int pos = 0;
            while (pos < blob.Length)
            {
                token.ThrowIfCancellationRequested();
                int n = Math.Min(scratch.Length, blob.Length - pos);
                blob.AsSpan(pos, n).CopyTo(scratch);
                destination.Write(scratch, 0, n);
                pos += n;
            }
        }
    }

    public static FrozenStore Load(Manifest proposal, string trustedPin, Stream payload, Limits limits,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Require(!proposal.Blobs.IsDefault && !proposal.Windows.IsDefault, "Missing frozen index.");
        Counts(proposal.Blobs.Length, proposal.Windows.Length, limits);
        // Take our own metadata snapshot before validating the supplied tables.
        var index = new Manifest([.. proposal.Blobs.AsSpan()], [.. proposal.Windows.AsSpan()]);
        long stored = 0;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in index.Blobs)
        {
            token.ThrowIfCancellationRequested();
            Charge(0, b.Length, limits.ResourceBytes, nameof(limits.ResourceBytes));
            stored = Charge(stored, b.Length, limits.StoredBytes, nameof(limits.StoredBytes));
            Require(b.Sha256 is { Length: 64 } && b.Sha256.All(char.IsAsciiHexDigitLower) &&
                hashes.Add(b.Sha256), "Invalid or duplicate resource digest.");
        }
        long referenced = CheckWindows(index.Windows.AsSpan(), index.Blobs.AsSpan(), limits, token);
        Require(Commit(index) == trustedPin, "Unapproved frozen index.");
        if (payload.CanSeek) Require(payload.Length - payload.Position == stored, "Wrong frozen payload length.");
        var scratch = new byte[Chunk];
        var data = new byte[index.Blobs.Length][];
        for (int i = 0; i < data.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var b = index.Blobs[i];
            data[i] = ReadBlob(payload, b, scratch, token);
        }
        Require(payload.ReadByte() < 0, "Trailing frozen payload.");
        token.ThrowIfCancellationRequested();
        return new(data, index, trustedPin, stored, referenced);
    }

    internal static byte[] ReadBlob(Stream payload, Blob b, byte[] scratch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] owned = new byte[checked((int)b.Length)];
        int pos = 0;
        while (pos < owned.Length)
        {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(owned.Length - pos, scratch.Length);
            int read = payload.Read(scratch, 0, n);
            Require(read > 0 && read <= n, "Truncated frozen payload or invalid read.");
            scratch.AsSpan(0, read).CopyTo(owned.AsSpan(pos, read));
            pos += read;
        }
        Require(Digest(owned, token) == b.Sha256, "Frozen resource digest mismatch.");
        return owned;
    }

    public View Resolve(int occurrence)
    {
        if ((uint)occurrence >= index.Windows.Length) throw new ArgumentOutOfRangeException(nameof(occurrence));
        var w = index.Windows[occurrence];
        return new(bytes[w.Resource], (int)w.Offset, (int)w.Length);
    }

    // Fixed-size, immutable handle. No backing array, Memory or ref escapes.
    public readonly struct View
    {
        private readonly byte[] data;
        private readonly int start;
        public int Length { get; }

        internal View(byte[] data, int start, int length) =>
            (this.data, this.start, Length) = (data, start, length);

#if FROZEN_READ_CANDIDATE
        // Trusted evaluator only. Never expose this to an API caller or host callback.
        internal ReadOnlyMemory<byte> BorrowForEvaluation() => data.AsMemory(start, Length);
#endif

        internal bool SharesStorage(View other) => ReferenceEquals(data, other.data);

        private int At(long offset, long width)
        {
            if (!Within(Length, offset, width)) throw new ArgumentOutOfRangeException(nameof(offset));
            return start + (int)offset;
        }

        public View Slice(long offset, long count) => new(data, At(offset, count), checked((int)count));
        public byte Byte(long offset) => data[At(offset, 1)];
        public int Int32LE(long offset) =>
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(At(offset, 4), 4));

        public View Element(long index, int stride)
        {
            if (stride <= 0 || Length % stride != 0) throw new ArgumentOutOfRangeException(nameof(stride));
            if (index < 0 || index >= Length / stride) throw new ArgumentOutOfRangeException(nameof(index));
            return Slice(index * stride, stride);
        }

        public void CopyTo(long offset, Span<byte> target) =>
            data.AsSpan(At(offset, target.Length), target.Length).CopyTo(target);
    }
}
