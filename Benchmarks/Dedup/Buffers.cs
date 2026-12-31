using System.Security.Cryptography;
using Monad.Runtime;

namespace Dedup;

// The stream owns both spans. Each provider writes only its result prefix
// and returns the exact byte count. Neither retains a reference after return.
internal static class Buffers
{
    public static BufferOperation ShaOne { get; } = new(SHA1.HashSizeInBytes, 0, 1, Hash);

    // zlib compress.c (1.2.12): compressBound(n) = 13 + n + (n >> 12) + (n >> 14) + (n >> 25).
    // Up to MaxChunk the last term is zero. Rounding the sum of the two
    // remaining fractions upward gives 13 + ceil(n * (16384 + 4 + 1) / 16384).
    // Codec also checks the installed library's bound before writing.
    public static BufferOperation Deflate { get; } = new(13, 16389, 16384, Pack);

    private static int Hash(ReadOnlySpan<byte> input, Span<byte> destination)
    {
        if (input.Length > Codec.MaxChunk || input.Overlaps(destination) ||
            !SHA1.TryHashData(input, destination, out int written) || written != SHA1.HashSizeInBytes)
            throw new InvalidDataException("Invalid SHA-1 buffers.");
        return written;
    }

    private static int Pack(ReadOnlySpan<byte> input, Span<byte> destination)
    {
        int bound = Deflate.Bound(input.Length);
        if (input.Length > Codec.MaxChunk || destination.Length < bound)
            throw new InvalidDataException("Invalid compression buffers.");
        return Codec.Compress(input, destination[..bound]);
    }
}
