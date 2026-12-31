using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Streaming;

// SHA-1 is a compatibility key for the generated Dedup traces only.
internal readonly record struct Key(ulong First, ulong Second, uint Last)
{
    public static Key From(ReadOnlySpan<byte> hash) => new(BinaryPrimitives.ReadUInt64LittleEndian(hash),
        BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]), BinaryPrimitives.ReadUInt32LittleEndian(hash[16..]));
}

internal static class Kernel
{
    public const int HashSize = 20;
    public const int MaxLength = 8 * 1024 * 1024;

    // A hard output cap. An overrun is a fault, never an expanding allocation.
    public static int Charge(int n) => n is >= 1 and <= MaxLength
        ? checked(n + HashSize + n + n / 8 + 128)
        : throw new InvalidDataException("Chunk length out of range.");

    public static void Hash(byte[] arena, int start, int n) =>
        SHA1.HashData(arena.AsSpan(start, n), arena.AsSpan(start + n, HashSize));

    public static int Compress(byte[] arena, int start, int n)
    {
        int offset = n + HashSize;
        using var sink = new MemoryStream(arena, start + offset, Charge(n) - offset, writable: true);
        sink.SetLength(0);
        using (var zlib = new ZLibStream(sink, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(arena, start, n);
        return checked((int)sink.Length);
    }
}

internal sealed class Index(int limit)
{
    private readonly Dictionary<Key, int> positions = new();
    public int Claim(ReadOnlySpan<byte> hash, int ordinal)
    {
        var key = Key.From(hash);
        if (positions.TryGetValue(key, out int first)) return first;
        if (positions.Count >= limit) throw new InvalidDataException("Key budget exhausted.");
        positions.Add(key, ordinal);
        return ordinal;
    }
}

// A borrowed view valid only until Commit returns.
internal readonly ref struct Record(byte[] arena, int start, int n, int size, int ordinal, int owner)
{
    public int Ordinal => ordinal;
    public int Owner => owner;
    public ReadOnlySpan<byte> Raw => arena.AsSpan(start, n);
    public ReadOnlySpan<byte> Hash => arena.AsSpan(start + n, Kernel.HashSize);
    public ReadOnlySpan<byte> Packed => arena.AsSpan(start + n + Kernel.HashSize, size);
}

internal interface ISink
{
    void Commit(Record record);
}

internal sealed class DigestSink : ISink, IDisposable
{
    private readonly IncrementalHash decisions = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash payload = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private int next;

    public void Commit(Record record)
    {
        if (record.Ordinal != next++ || (record.Owner == record.Ordinal) == record.Packed.IsEmpty)
            throw new InvalidDataException("Invalid ordinal or payload.");
        Span<byte> row = stackalloc byte[29];
        BinaryPrimitives.WriteInt64LittleEndian(row, record.Raw.Length);
        row[8] = record.Owner == record.Ordinal ? (byte)1 : (byte)0;
        record.Hash.CopyTo(row[9..]);
        decisions.AppendData(row);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, record.Packed.Length);
        payload.AppendData(size);
        payload.AppendData(record.Packed);
    }

    public Digests Finish() => new(Convert.ToHexStringLower(decisions.GetHashAndReset()),
        Convert.ToHexStringLower(payload.GetHashAndReset()));

    public void Dispose()
    {
        decisions.Dispose();
        payload.Dispose();
    }
}

internal sealed record Digests(string Decisions, string Payload);
