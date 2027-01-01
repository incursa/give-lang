using System.Security.Cryptography;

namespace MemoryBench;

// The host owns the input stream and output order. The generated method decides
// whether to fetch a digest. A skipped block contributes a single zero byte.
internal static class Manifest
{
    public const int Block = 96 * 1024;
    public const int Length = 32 * Block + 173;
    public const int Chunks = (Length + Block - 1) / Block;
    public const int Included = 25;
    public const int IncludedBytes = 24 * Block + 173;
    private static readonly byte[] Marker = [0];
    private static readonly Func<byte[], byte[]> Hash = SHA256.HashData;

    public static bool Include(int index) => index % 4 != 1;

    // This capability is private to one sequential stream. Each block gets
    // a distinct index and the resolver is valid only during its synchronous call.
    internal sealed class Window(int capacity)
    {
        private readonly byte[] buffer = new byte[capacity];
        private int length, next;
        private int active = -1;

        public byte[] Resolve(int index)
        {
            if (index < 0 || index != active) throw new InvalidOperationException("Expired block index.");
            return SHA256.HashData(buffer.AsSpan(0, length));
        }

        public bool Read(Stream input)
        {
            if (length != 0) throw new InvalidOperationException("Unconsumed block.");
            length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return length != 0;
        }

        public byte[] Emit(Func<int, byte[]> resolve)
        {
            if (active >= 0 || length == 0) throw new InvalidOperationException("No ready block.");
            active = checked(next++);
            try { return Rules.DigestAt(Include(active) ? 1 : 0, active, Marker, resolve); }
            finally { active = -1; length = 0; }
        }
    }

    public enum Strategy { Direct, Materialized, Streaming, Indexed }

    public static byte[] Build(byte[] source, Strategy mode)
    {
        using var input = new MemoryStream(source, writable: false);
        using var output = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (mode == Strategy.Indexed)
        {
            var owner = new Window(Block);
            Func<int, byte[]> resolve = owner.Resolve;
            while (owner.Read(input)) output.AppendData(owner.Emit(resolve));
        }
        else if (mode == Strategy.Materialized)
        {
            var blocks = new List<byte[]>();
            while (input.Position < input.Length)
            {
                var data = new byte[Math.Min(Block, input.Length - input.Position)];
                input.ReadExactly(data);
                blocks.Add(data);
            }
            for (int i = 0; i < blocks.Count; i++)
                output.AppendData(Rules.Digest(Include(i) ? 1 : 0, blocks[i], Marker, Hash));
        }
        else
        {
            var buffer = new byte[Block];
            int index = 0, size;
            while ((size = input.ReadAtLeast(buffer, Block, throwOnEndOfStream: false)) != 0)
            {
                bool enabled = Include(index++);
                if (mode == Strategy.Direct)
                    output.AppendData(enabled ? SHA256.HashData(buffer.AsSpan(0, size)) : Marker);
                else
                    output.AppendData(Rules.Digest(enabled ? 1 : 0, size == Block ? buffer : buffer[..size], Marker, Hash));
            }
        }
        return output.GetHashAndReset();
    }

    // Independently concatenate the chosen records before hashing, without
    // a streaming reader or reusing the benchmark's inclusion predicate.
    public static byte[] Expected(byte[] source)
    {
        using var records = new MemoryStream();
        for (int i = 0; i < source.Length; i += Block)
        {
            if ((i / Block & 3) == 1) records.WriteByte(0);
            else records.Write(SHA256.HashData(source.AsSpan(i, Math.Min(Block, source.Length - i))));
        }
        return SHA256.HashData(records.ToArray());
    }
}
