using System.Buffers.Binary;
using System.Security.Cryptography;
using Monad.Runtime;

namespace StreamPilot;

internal static class Checks
{
    private sealed record Frame(int Tag, byte[] Body);

    // Independent sequential oracle. Only tests retain the full input and output.
    private static IEnumerable<Frame> Expected(IEnumerable<byte[]> packets)
    {
        var previous = new HashSet<ushort>();
        foreach (byte[] packet in packets)
        {
            using var reader = new BinaryReader(new MemoryStream(packet));
            ushort service = reader.ReadUInt16();
            uint sequence = reader.ReadUInt32();
            ushort[] values = Enumerable.Range(0, (packet.Length - 6) / 2).Select(_ => reader.ReadUInt16()).ToArray();
            int[] slow = Enumerable.Range(0, values.Length).Where(i => values[i] >= 250).ToArray();
            bool incident = previous.Contains(service) && slow.Length > 0;
            if (slow.Length == 0) previous.Remove(service);
            else previous.Add(service);
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(service);
            writer.Write(sequence);
            writer.Write((ushort)values.Length);
            writer.Write(values.Max());
            writer.Write((ushort)slow.Length);
            if (incident)
            {
                foreach (int index in slow)
                {
                    writer.Write((ushort)index);
                    writer.Write(values[index]);
                }
            }
            yield return new Frame(incident ? 1 : 0, buffer.ToArray());
        }
    }

    public static void Run()
    {
        var demo = Samples.Demo().ToArray();
        var tiny = new StreamOptions(2, 2, 1024, 64, 4096, 1);
        Require(Expected(demo).Select(frame => frame.Tag).SequenceEqual([0, 0, 1, 0, 0, 0, 1]), "demo polarity");
        Require(Match(demo, tiny).Windows == 4, "two-item windows");
        Match([], tiny);
        // 64 raw + pooled 16 for summary + pooled 128 for a potential detail.
        // No second source advance fits until the first record is published.
        var one = Match(demo, tiny with { ByteLimit = 208 });
        Require(one.Windows == demo.Length && one.PeakItems == 1, "preflight boundary");
        int pulls = 0;
        var tracked = Samples.Demo().Select(row => { pulls++; return row; });
        Expect<InvalidDataException>(() => LatencyHost.Run(tracked, tiny with { ByteLimit = 207 }, (_, _) => 1));
        Require(pulls == 0, "impossible reservation advanced the source");
        Match([Samples.Packet(11, 1, 249), Samples.Packet(11, 2, 250), Samples.Packet(11, 3, 250)], tiny);
        var maximum = Enumerable.Repeat(ushort.MaxValue, LatencyHost.MaxSamples).ToArray();
        Match([Samples.Packet(1, 1, 251), Samples.Packet(1, 2, maximum)],
            tiny with { MaxItemBytes = LatencyHost.MaxPacket, ByteLimit = 65536 });

        byte[][] large = Samples.Many(4097).ToArray();
        var options = new StreamOptions(2, 64, 4096, 1032, 262144, 1024);
        var serial = Match(large, options with { Workers = 1 });
        // Independently computed over tag, LE32 payload length and payload.
        var parallel = Match(large, options, "e81bb52aae1cb9ff5984b60ab43468cf00e87716268b47aa5aea92df6710caa2");
        Require(parallel.Windows == serial.Windows && parallel.Transformed == serial.Transformed,
            "scheduling changed the stream");
        Require(parallel.PeakRawBytes > options.RawLimit, "fixture must exercise raw threshold crossing");

        Rejections(tiny);
        StopAtPrefix(tiny);
        Console.WriteLine($"PASS byte parity for {parallel.Count} packets, {parallel.Transformed} details, " +
            $"{parallel.Windows} windows, peak raw {parallel.PeakRawBytes}, peak reserved {parallel.PeakReservedBytes}");
        Console.WriteLine("PASS per-service history, polarity, maximum expansion, malformed input, cancellation and commit failure");
    }

    private static StreamReport Match(byte[][] input, StreamOptions options, string? digest = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var expected = Expected(input).ToArray();
        int next = 0;
        int Compare(int tag, ReadOnlySpan<byte> body)
        {
            Require(next < expected.Length && expected[next].Tag == tag && body.SequenceEqual(expected[next].Body),
                $"unexpected frame {next}");
            Span<byte> header = stackalloc byte[5];
            header[0] = (byte)tag;
            BinaryPrimitives.WriteInt32LittleEndian(header[1..], body.Length);
            hash.AppendData(header);
            hash.AppendData(body);
            return ++next;
        }

        var report = LatencyHost.Run(input, options, Compare);
        if (digest != null) Require(Convert.ToHexStringLower(hash.GetHashAndReset()) == digest, "framed digest");
        Require(next == input.Length && report.Count == next && report.Transformed == expected.Sum(f => f.Tag),
            "work counters");
        Require(report.PeakItems <= options.Window && report.PeakRawBytes < options.RawLimit + options.MaxItemBytes &&
            report.PeakReservedBytes <= options.ByteLimit && report.PeakWorkers <= options.Workers, "bounds");
        return report;
    }

    private static void Rejections(StreamOptions options)
    {
        byte[] ok = Samples.Packet(1, 1, 251);
        foreach (byte[] bad in new[] { new byte[7], new byte[9], Samples.Packet(0, 1, 10),
            Samples.Packet(1, 0, 10), Samples.Packet(1, 1, 251), Samples.Packet(1, 3, 10) })
        {
            int calls = 0;
            Expect<InvalidDataException>(() => LatencyHost.Run([ok, bad], options, (_, _) => ++calls));
            Require(calls == 0, "failed window must not publish");
        }
    }

    private static void StopAtPrefix(StreamOptions options)
    {
        using var stop = new CancellationTokenSource();
        int commits = 0, read = 0;
        bool disposed = false;
        IEnumerable<byte[]> Input()
        {
            try
            {
                foreach (var packet in Samples.Demo())
                {
                    read++;
                    yield return packet;
                }
            }
            finally { disposed = true; }
        }

        Expect<IOException>(() => LatencyHost.Run(Input(), options, (_, _) =>
        {
            if (commits == 1) throw new IOException("inbox full");
            return ++commits;
        }));
        Require(commits == 1 && read == 2 && disposed, "failed commit must stop the source");
        commits = read = 0;
        disposed = false;
        Expect<OperationCanceledException>(() => LatencyHost.Run(Input(), options, (_, _) =>
        {
            stop.Cancel();
            return ++commits;
        }, stop.Token));
        Require(commits == 1 && read == 2 && disposed, "canceled commit must stop the source");
        read = 0;
        Expect<OperationCanceledException>(() => LatencyHost.Run(Input(), options, (_, _) => ++commits, stop.Token));
        Require(read == 0 && commits == 1, "pre-canceled input");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
