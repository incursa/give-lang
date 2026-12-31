using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Streaming;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--test"])
            {
                await Checks.Run().WaitAsync(TimeSpan.FromSeconds(30));
                return 0;
            }
            int count = 1024, samples = 1;
            string? raw = null, trace = null;
            bool serial = false;
            var limits = new Limits();
            for (int i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException("Missing value.");
                int Number() => int.Parse(Value(), NumberStyles.None, CultureInfo.InvariantCulture);
                switch (args[i])
                {
                    case "--serial": serial = true; break;
                    case "--replay": raw = Value(); trace = Value(); break;
                    case "--workers": limits = limits with { Workers = Number() }; break;
                    case "--window": limits = limits with { Window = Number() }; break;
                    case "--bytes": limits = limits with { Bytes = Number() }; break;
                    case "--keys": limits = limits with { Keys = Number() }; break;
                    case "--count": count = Number(); break;
                    case "--samples": samples = Number(); break;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }
            limits.Validate();
            if (samples is < 1 or > 100 || count is < 0 or > 1_000_000 || trace != null && args.Contains("--count"))
                throw new ArgumentException("Use 1..100 samples and 0..1000000 chunks, or replay without --count.");
            if (serial) limits = limits with { Window = 1, Workers = 1 };
            string? expected = null;
            if (trace != null)
            {
                using var stream = File.OpenRead(trace);
                expected = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            var times = new List<double>();
            Digests? check = null;
            var stats = new Counters();
            int warmup = samples == 1 ? 0 : 1;
            for (int trial = -warmup; trial < samples; trial++)
            {
                using var data = raw == null ? null : File.OpenRead(raw);
                using var oracle = trace == null ? null : File.OpenRead(trace);
                ISource source = data == null ? new Generated(count) : new Replay(data, oracle!);
                stats = new Counters();
                using var sink = new DigestSink();
                long start = Stopwatch.GetTimestamp();
                if (serial) Serial(source, sink, limits, stats);
                else await Pipeline.RunAsync(source, sink, limits, stats);
                var result = sink.Finish();
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (trial >= 0) times.Add(elapsed);
                if ((expected != null && result.Decisions != expected) || (check != null && result != check))
                    throw new InvalidDataException("Ordered digest mismatch.");
                check = result;
                if (stats.Admitted != stats.Committed || stats.Hashes != stats.Committed ||
                    stats.Compressions + stats.Skipped != stats.Committed || stats.PeakBytes > limits.Bytes ||
                    stats.PeakWorkers > limits.Workers || stats.PeakItems > limits.Window ||
                    stats.Active != 0 || stats.OutstandingBytes != 0)
                    throw new InvalidDataException("Broken work or credit invariant.");
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true, mode = serial ? "serial" : "stream", input = raw == null ? "generated-v1" : "trace-replay",
                decisionSha256 = check!.Decisions, payloadSha256 = check.Payload, limits,
                metrics = stats, warmup, samplesMs = times, framework = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription, arch = RuntimeInformation.ProcessArchitecture.ToString(),
                processors = Environment.ProcessorCount
            }, Json));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    // Matched kernels, no tasks or window. Also used as the serial control in tests.
    internal static void Serial(ISource source, ISink sink, Limits limits, Counters stats)
    {
        var arena = new byte[limits.Bytes];
        var index = new Index(limits.Keys);
        while (source.NextLength() is int n)
        {
            int cost = Kernel.Charge(n);
            if (cost > arena.Length) throw new InvalidDataException("Chunk exceeds byte credits.");
            int id = checked(stats.Admitted++);
            stats.PeakItems = stats.PeakWorkers = 1;
            stats.PeakBytes = Math.Max(stats.PeakBytes, cost);
            source.Fill(arena.AsSpan(0, n));
            stats.RawBytes += n;
            Kernel.Hash(arena, 0, n);
            stats.Hashes++;
            int owner = index.Claim(arena.AsSpan(n, Kernel.HashSize), id);
            int packed = 0;
            if (owner == id)
            {
                packed = Kernel.Compress(arena, 0, n);
                stats.Compressions++;
                stats.PackedBytes += packed;
            }
            else stats.Skipped++;
            sink.Commit(new Record(arena, 0, n, packed, id, owner));
            stats.Committed++;
        }
    }
}
