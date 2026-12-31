using static System.Buffers.Binary.BinaryPrimitives;

namespace StreamPilot;

internal static class Samples
{
    public static byte[] Packet(ushort service, uint sequence, params ushort[] values)
    {
        var raw = new byte[6 + 2 * values.Length];
        WriteUInt16LittleEndian(raw, service);
        WriteUInt32LittleEndian(raw.AsSpan(2), sequence);
        for (int i = 0; i < values.Length; i++)
            WriteUInt16LittleEndian(raw.AsSpan(6 + 2 * i), values[i]);
        return raw;
    }

    public static IEnumerable<byte[]> Demo()
    {
        yield return Packet(7, 1, 20, 250);
        yield return Packet(9, 1, 380);
        yield return Packet(7, 2, 320, 80, 410);
        yield return Packet(9, 2, 249);
        yield return Packet(7, 3, 12, 20);
        yield return Packet(9, 3, 270);
        yield return Packet(9, 4, 80, 300);
    }

    public static IEnumerable<byte[]> Many(int count) => Enumerable.Range(0, count).Select(i =>
    {
        var values = new ushort[1 + (i * 31 % 513)];
        for (int j = 0; j < values.Length; j++)
            values[j] = (ushort)((i + j) % 230 + (i % 5 < 3 ? 250 : 0));
        return Packet((ushort)(1 + i % 7), (uint)(1 + i / 7), values);
    });

    public static int Display(int tag, ReadOnlySpan<byte> body)
    {
        ushort service = ReadUInt16LittleEndian(body);
        uint sequence = ReadUInt32LittleEndian(body[2..]);
        ushort peak = ReadUInt16LittleEndian(body[8..]);
        string label = tag == 1 ? "incident" : "summary";
        var details = new System.Text.StringBuilder();
        for (int i = 12; i < body.Length; i += 4)
            details.Append($" [{ReadUInt16LittleEndian(body[i..])}]={ReadUInt16LittleEndian(body[(i + 2)..])}ms");
        Console.WriteLine($"service={service} batch={sequence} peak={peak}ms {label}{details}");
        return body.Length;
    }
}
