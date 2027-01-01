using System.Buffers.Binary;

namespace Streaming;

// Pull just one size before acquiring credit. Only Fill writes payload bytes.
internal interface ISource
{
    int? NextLength();
    void Fill(Span<byte> destination);
}

internal sealed class Generated(int count, uint seed = 0x5EED) : ISource
{
    private int next;
    private uint key;

    public int? NextLength()
    {
        if (next == count) return null;
        int id = next++;
        // Every fourth chunk is a repeat of an earlier one in its group.
        key = seed + (uint)(id % 4 == 3 ? id - 3 : id);
        return 512 + (int)(Mix(key) % 15873);
    }

    public void Fill(Span<byte> destination)
    {
        uint x = key;
        for (int i = 0; i < destination.Length; i++)
        {
            x = Mix(x);
            destination[i] = (byte)(x & ((key & 1) == 0 ? 255u : 7u));
        }
    }

    private static uint Mix(uint x)
    {
        x ^= x << 13;
        x ^= x >> 17;
        return x ^ (x << 5);
    }
}

// Only the first 8 bytes of each record drive execution. The caller independently
// checks the complete trace digest after processing every byte of the input.
internal sealed class Replay(Stream raw, Stream trace) : ISource
{
    public int? NextLength()
    {
        Span<byte> row = stackalloc byte[29];
        int first = trace.ReadByte();
        if (first < 0)
        {
            if (raw.ReadByte() != -1) throw new InvalidDataException("Trailing raw bytes.");
            return null;
        }
        row[0] = (byte)first;
        trace.ReadExactly(row[1..]);
        return checked((int)BinaryPrimitives.ReadUInt64LittleEndian(row));
    }

    public void Fill(Span<byte> destination) => raw.ReadExactly(destination);
}
