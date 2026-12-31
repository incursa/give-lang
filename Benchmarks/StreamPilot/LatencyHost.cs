using Monad.Runtime;
using static System.Buffers.Binary.BinaryPrimitives;

namespace StreamPilot;

internal static class LatencyHost
{
    public const int MaxSamples = 4096, MaxPacket = 6 + 2 * MaxSamples;
    private const int Threshold = 250;
    private static readonly BufferOperation Summary = new(12, 0, 1, Summarize);
    private static readonly BufferOperation Incident = new(0, 2, 1, Detail);

    // The generated entry point delegates iteration to the runtime. History belongs to this invocation.
    public static StreamReport Run(IEnumerable<byte[]> packets, StreamOptions options,
        BufferCommit publish, CancellationToken token = default) =>
        Ops.Latency.RouteStream(packets, options, Summary, new History().Escalate, Incident, publish, token);

    // Wire format is little endian. Packets carry a service, sequence and one
    // or more observations in ms. The projection keeps only aggregate values.
    private static int Summarize(ReadOnlySpan<byte> packet, Span<byte> output)
    {
        if (packet.Length is < 8 or > MaxPacket || packet.Length % 2 != 0 ||
            ReadUInt16LittleEndian(packet) == 0 || ReadUInt32LittleEndian(packet[2..]) == 0)
            throw new InvalidDataException("Invalid service packet.");
        packet[..6].CopyTo(output);
        ushort peak = 0, slow = 0;
        for (int i = 6; i < packet.Length; i += 2)
        {
            ushort ms = ReadUInt16LittleEndian(packet[i..]);
            peak = Math.Max(peak, ms);
            if (ms >= Threshold) slow++;
        }
        WriteUInt16LittleEndian(output[6..], (ushort)((packet.Length - 6) / 2));
        WriteUInt16LittleEndian(output[8..], peak);
        WriteUInt16LittleEndian(output[10..], slow);
        return 12;
    }

    // Worst case: 12-byte summary plus 4 bytes per sample = 2 * packet length.
    private static int Detail(ReadOnlySpan<byte> packet, Span<byte> output)
    {
        int used = Summarize(packet, output);
        for (int i = 6; i < packet.Length; i += 2)
        {
            ushort ms = ReadUInt16LittleEndian(packet[i..]);
            if (ms < Threshold) continue;
            WriteUInt16LittleEndian(output[used..], (ushort)((i - 6) / 2));
            WriteUInt16LittleEndian(output[(used + 2)..], ms);
            used += 4;
        }
        return used;
    }

    private sealed class History
    {
        private readonly Dictionary<ushort, (uint Sequence, bool Slow)> latest = new();

        public int Escalate(ReadOnlySpan<byte> summary)
        {
            ushort service = ReadUInt16LittleEndian(summary);
            uint sequence = ReadUInt32LittleEndian(summary[2..]);
            bool slow = ReadUInt16LittleEndian(summary[10..]) != 0;
            var prior = latest.GetValueOrDefault(service);
            if ((long)prior.Sequence + 1 != sequence)
                throw new InvalidDataException("Expected consecutive service sequence numbers.");
            latest[service] = (sequence, slow);
            // A noncanonical true verifies the emitted branch normalizes to 1.
            return slow && prior.Slow ? 2 : 0;
        }
    }
}
