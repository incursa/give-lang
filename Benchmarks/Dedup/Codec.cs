using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Dedup;

// Same system zlib as the LP64 reference. PARSEC calls this codec "gzip"
// but each literal is a separate RFC 1950 zlib stream.
internal static class Codec
{
    public const int MaxChunk = 10_000_000;
    public const int MaxKeys = 1_000_000;
    private static ReadOnlySpan<byte> Header => [0x40, 0xe2, 1, 0, 0];

    [DllImport("libz")] private static extern nuint compressBound(nuint n);
    // Blittable byrefs pin the first bytes of the borrowed slices for the call.
    // The native lengths are uLong on LP64. No managed array marshalling here.
    [DllImport("libz", EntryPoint = "compress")]
    private static extern int CompressBorrowed(ref byte dest, ref nuint size, in byte source, nuint count);

    [DllImport("libz")] private static extern int uncompress2(
        [Out] byte[] dest, ref nuint size, byte[] source, ref nuint count);
    [DllImport("libz")] private static extern IntPtr zlibVersion();
    public static string Version => Marshal.PtrToStringAnsi(zlibVersion())!;

    public static int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (!Environment.Is64BitProcess || OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The zlib binding requires LP64.");
        nuint count = (nuint)source.Length;
        nuint size = compressBound(count);
        if (size == 0 || size > (nuint)destination.Length || source.Overlaps(destination))
            throw new InvalidDataException("Insufficient or overlapping zlib buffers.");
        // A zero count permits a null source pointer. Both spans stay borrowed
        // only until this synchronous call returns, even for nonzero offsets.
        int status = CompressBorrowed(ref destination[0], ref size, in MemoryMarshal.GetReference(source), count);
        if (status != 0 || size == 0 || size > (nuint)destination.Length)
            throw new InvalidDataException("zlib compress failed.");
        return (int)size;
    }

    public static void Start(Stream sink) => sink.Write(Header);

    public static void Write(Stream sink, int tag, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[9];
        header[0] = (byte)tag;
        BinaryPrimitives.WriteUInt64LittleEndian(header[1..], (ulong)payload.Length);
        sink.Write(header);
        sink.Write(payload);
    }

    // Use a seekable reconstruction file as the dictionary backing store.
    // Retain only offsets and lengths, never a second copy of every literal.
    public static Stats Decode(Stream input, Stream output, CancellationToken token, Stream? trace = null)
    {
        Span<byte> header = stackalloc byte[9];
        input.ReadExactly(header[..5]);
        if (!header[..5].SequenceEqual(Header)) throw new InvalidDataException("Invalid PARSEC zlib header.");
        var index = new Dictionary<Key, (long Offset, int Size)>();
        using var decisions = new Decisions(trace);
        byte[] raw = new byte[65536], packed = new byte[65536];
        var maxPacked = (ulong)compressBound(MaxChunk);
        int tag;
        while ((tag = input.ReadByte()) != -1)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(header[..8]);
            ulong length = BinaryPrimitives.ReadUInt64LittleEndian(header);
            if (length == 0 || length > maxPacked || tag > 1 || (tag == 0 && length != 20))
                throw new InvalidDataException("Invalid record tag or length.");
            if (packed.Length < (int)length) packed = new byte[(int)length];
            input.ReadExactly(packed.AsSpan(0, (int)length));
            byte[] digest;
            int size;
            if (tag == 0)
            {
                digest = packed[..20];
                if (!index.TryGetValue(new Key(digest), out var prior))
                    throw new InvalidDataException("Reference before literal.");
                long end = output.Position;
                output.Position = prior.Offset;
                size = prior.Size;
                output.ReadExactly(raw.AsSpan(0, size));
                output.Position = end;
            }
            else
            {
                while (true)
                {
                    nuint used = (nuint)length, written = (nuint)raw.Length;
                    int code = uncompress2(raw, ref written, packed, ref used);
                    if (code == -5 && raw.Length < MaxChunk)
                    {
                        raw = new byte[Math.Min(raw.Length * 2, MaxChunk)];
                        continue;
                    }
                    if (code != 0 || used != (nuint)length || written == 0)
                        throw new InvalidDataException("Invalid or oversized zlib record.");
                    size = (int)written;
                    break;
                }
                digest = SHA1.HashData(raw.AsSpan(0, size));
                if (index.Count == MaxKeys || !index.TryAdd(new Key(digest), (output.Position, size)))
                    throw new InvalidDataException("Too many or repeated literals.");
            }
            output.Write(raw.AsSpan(0, size));
            decisions.Add(size, tag, digest);
        }
        token.ThrowIfCancellationRequested();
        return decisions.Finish();
    }
}

internal readonly record struct Key(ulong A, ulong B, uint C)
{
    public Key(ReadOnlySpan<byte> h) : this(BinaryPrimitives.ReadUInt64LittleEndian(h),
        BinaryPrimitives.ReadUInt64LittleEndian(h[8..]), BinaryPrimitives.ReadUInt32LittleEndian(h[16..])) { }
}

internal sealed record Stats(long Bytes, long Chunks, long Unique, string Hash);

internal sealed class Decisions(Stream? trace) : IDisposable
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long bytes, chunks, unique;

    public void Add(int size, int tag, ReadOnlySpan<byte> digest)
    {
        if (digest.Length != SHA1.HashSizeInBytes)
            throw new InvalidDataException("Expected a complete SHA-1 fingerprint.");
        Span<byte> record = stackalloc byte[29];
        BinaryPrimitives.WriteUInt64LittleEndian(record, (ulong)size);
        record[8] = (byte)tag;
        digest.CopyTo(record[9..]);
        trace?.Write(record);
        hash.AppendData(record);
        bytes += size;
        chunks++;
        unique += tag;
    }

    public Stats Finish() => new(bytes, chunks, unique, Convert.ToHexStringLower(hash.GetHashAndReset()));
    public void Dispose() => hash.Dispose();
}
