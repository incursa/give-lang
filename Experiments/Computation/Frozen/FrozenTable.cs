// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;

namespace Monad.Computation.Frozen;

/// <summary>A private snapshot. Only verified full frames can be made resident.</summary>
public sealed class FrozenTable
{
    public const int ChunkBytes = 65536;
    public FrozenIndex Index { get; }
    private readonly byte[][] data;

    private FrozenTable(FrozenIndex index, byte[][] data) => (Index, this.data) = (index, data);

    public FrozenBytes Resolve(int slot, FrozenReference expected)
    {
        var item = Index.At(slot);
        if (item.Key != expected) throw new InvalidDataException($"Wrong frozen binding at {slot}.");
        return new(data[item.Blob], item.Offset, item.Count);
    }

    /// <summary>Write one frame to a fresh private destination. Dispose each source stream
    /// after checking its exact extent. Discard the destination on failure.</summary>
    public static FrozenIndex Create(Stream destination, ReadOnlySpan<FrozenBinding> bindings,
        Func<FrozenBlob, Stream> open, FrozenTableLimits limits, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(limits);
        if (!destination.CanWrite || destination.CanSeek && (destination.Position != 0 || destination.Length != 0))
            throw new ArgumentException("Expected an empty writable destination.", nameof(destination));
        var directory = FrozenIndex.Encode(bindings, limits, token);
        var index = new FrozenIndex(directory, null, limits, token);
        FrozenTableLimits.Check(nameof(limits.BuildBytes), index.StoredBytes, limits.BuildBytes);
        for (int offset = 0; offset < directory.Length; offset += ChunkBytes)
        {
            token.ThrowIfCancellationRequested();
            destination.Write(directory, offset, Math.Min(ChunkBytes, directory.Length - offset));
        }
        var scratch = new byte[ChunkBytes];
        for (int i = 0; i < index.BlobCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var blob = index.BlobAt(i);
            using var input = open(blob) ?? throw new InvalidDataException("Missing frozen input.");
            if (!input.CanRead || input.CanSeek && Remaining(input) != blob.Length)
                throw new InvalidDataException("Wrong frozen source length.");
            int length = (int)blob.Length;
            var transfer = new byte[Math.Min(ChunkBytes, Math.Max(1, length))];
            Transfer(input, blob, transfer, scratch, null, destination, token);
            End(input, transfer, token);
        }
        token.ThrowIfCancellationRequested();
        if (destination.CanSeek && destination.Length != directory.Length + index.StoredBytes)
            throw new InvalidDataException("Unexpected frozen output length.");
        return index;
    }

    /// <summary>Structural admission with no resident payload allocation.</summary>
    public static FrozenIndex Verify(Stream frame, string approvedPin, CancellationToken token = default) =>
        Read(frame, approvedPin, null, token, out _);

    public static FrozenTable Load(Stream frame, string approvedPin, FrozenTableLimits limits,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var index = Read(frame, approvedPin, limits, token, out var storage);
        return new(index, storage!);
    }

    private static FrozenIndex Read(Stream frame, string pin, FrozenTableLimits? limits,
        CancellationToken token, out byte[][]? storage)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(frame);
        FrozenIndex.CheckId(pin);
        if (!frame.CanRead) throw new InvalidDataException("Unreadable frozen frame.");
        var transfer = new byte[ChunkBytes];
        Span<byte> header = stackalloc byte[FrozenIndex.Header];
        Fill(frame, transfer, header, token);
        int size = FrozenIndex.DirectorySize(header, limits);
        if (frame.CanSeek && Remaining(frame) < size - header.Length)
            throw new InvalidDataException("Truncated frozen directory.");
        var bytes = new byte[size];
        header.CopyTo(bytes);
        Fill(frame, transfer, bytes.AsSpan(header.Length), token);
        var index = new FrozenIndex(bytes, pin, limits, token);
        if (frame.CanSeek && Remaining(frame) != index.StoredBytes)
            throw new InvalidDataException("Wrong frozen payload length.");
        storage = limits == null ? null : new byte[index.BlobCount][];
        var scratch = new byte[ChunkBytes];
        for (int i = 0; i < index.BlobCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var blob = index.BlobAt(i);
            byte[]? owned = null;
            if (storage != null) storage[i] = owned = new byte[(int)blob.Length];
            Transfer(frame, blob, transfer, scratch, owned, null, token);
        }
        End(frame, transfer, token);
        return index;
    }

    private static long Remaining(Stream frame)
    {
        long position = frame.Position, length = frame.Length;
        if (position < 0 || length < position) throw new InvalidDataException("Invalid frozen frame extent.");
        return length - position;
    }

    // Arbitrary streams may retain the supplied array. Only transfer ever
    // crosses that boundary. Hash the private copy, never mutable provider data.
    private static void Fill(Stream stream, byte[] transfer, Span<byte> target, CancellationToken token)
    {
        while (!target.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(transfer.Length, target.Length);
            int read = stream.Read(transfer, 0, count);
            if (read < 1 || read > count) throw new InvalidDataException("Truncated frozen data or invalid read.");
            transfer.AsSpan(0, read).CopyTo(target);
            target = target[read..];
        }
    }

    private static void End(Stream stream, byte[] transfer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (stream.Read(transfer, 0, 1) != 0) throw new InvalidDataException("Trailing frozen data.");
        token.ThrowIfCancellationRequested();
    }

    private static void Transfer(Stream input, FrozenBlob blob, byte[] transfer, byte[] scratch,
        byte[]? owned, Stream? output, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int start = 0; start < blob.Length; start += ChunkBytes)
        {
            int count = Math.Min(ChunkBytes, (int)blob.Length - start);
            var chunk = owned == null ? scratch.AsSpan(0, count) : owned.AsSpan(start, count);
            Fill(input, transfer, chunk, token);
            token.ThrowIfCancellationRequested();
            hash.AppendData(chunk);
            output?.Write(scratch, 0, count);
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != blob.Sha256)
            throw new InvalidDataException("Frozen payload digest mismatch.");
    }
}

/// <summary>A non-widening immutable view. Slices keep the original blob alive.</summary>
public readonly struct FrozenBytes
{
    private readonly byte[] data;
    private readonly int start;
    public int Count { get; }

    internal FrozenBytes(byte[] data, int start, int count) =>
        (this.data, this.start, Count) = (data, start, count);

    public byte this[int index] => (uint)index < Count ? data[start + index] :
        throw new ArgumentOutOfRangeException(nameof(index));

    // ByteAt uses the legacy value failure. Index and range syntax use Bounds.
    public int ByteAt(int index) => (uint)index < Count ? data[start + index] :
        throw new InvalidDataException("Byte index out of range.");

    public FrozenBytes Slice(int offset, int length)
    {
        if ((uint)offset > Count) throw new ArgumentOutOfRangeException(nameof(offset));
        if ((uint)length > Count - offset) throw new ArgumentOutOfRangeException(nameof(length));
        return new(data, start + offset, length);
    }

    // Internal readers may borrow exactly the authenticated range. A long-lived
    // index can detach a proper slice to avoid retaining unrelated payloads.
    internal ReadOnlySpan<byte> Span => data.AsSpan(start, Count);
    internal bool IsWhole => data != null && Count == data.Length;

    public void CopyTo(Span<byte> destination) => data.AsSpan(start, Count).CopyTo(destination);

    public byte[] ToArray()
    {
        if (Count > TextConstants.MaxBodyBytes)
            throw new InvalidDataException($"Value exceeds {TextConstants.MaxBodyBytes} units.");
        return data.AsSpan(start, Count).ToArray();
    }
}
