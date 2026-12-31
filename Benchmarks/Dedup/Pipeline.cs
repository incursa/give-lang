using System.Diagnostics;
using Monad.Runtime;

namespace Dedup;

internal sealed record Settings(bool Cil, bool TwoLevel, int Workers, int Window, string Schedule = "window")
{
    public const int BatchBytes = 8 * 1024 * 1024;
    public const long ByteLimit = 128L * 1024 * 1024;

    public void Validate()
    {
        if (Schedule is not ("window" or "rolling" or "owned" or "adaptive" or "cooperative" or "indexed" or "partitioned"))
            throw new ArgumentException("Expected --schedule window|rolling|owned|adaptive|cooperative|indexed|partitioned.");
        if (Workers is < 1 or > 256 || Window is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(Settings), "workers 1..256, window 1..4096");
    }

    public StreamOptions Options(StreamReceipt? observe = null) =>
        new(Workers, Window, BatchBytes, Codec.MaxChunk, ByteLimit) {
            Observe = observe, Rolling = Schedule is not ("window" or "indexed" or "partitioned"), Adaptive = Schedule == "adaptive",
            Cooperative = Schedule == "cooperative"
        };
}

internal sealed record Result(Stats Stats, StreamReport Execution)
{
    public long Compressions => Execution.Transformed;
    public int PeakInFlight => Execution.PeakItems;
    public int PeakBytes => Execution.PeakRawBytes;
    public long Batches => Execution.Windows;
}

internal static class Pipeline
{
    // Each invocation owns its index and its sink. The ordered decision is
    // atomic with respect to other items of this stream, including later windows.
    internal sealed class Index(int capacity = 0)
    {
        private readonly HashSet<Key> seen = new(capacity);
        public int Count => seen.Count;

        public int Remember(ReadOnlySpan<byte> digest)
        {
            if (!seen.Add(new Key(digest))) return 1;
            if (Count > Codec.MaxKeys) throw new InvalidDataException("Too many distinct chunks.");
            return 0;
        }
    }

    public static Result Encode(Stream source, Stream sink, Settings settings, CancellationToken token,
        Stream? trace = null)
    {
        settings.Validate();
        token.ThrowIfCancellationRequested();
        var index = new Index();
        using var log = new Decisions(trace);
        var report = Execute(source, sink, settings, settings.Options(log.Add), index, token);
        var stats = log.Finish();
        if (report.Count != stats.Chunks || report.Transformed != stats.Unique || index.Count != stats.Unique)
            throw new InvalidOperationException("Incorrect number of records.");
        return new(stats, report);
    }

    // Shared by the verified encoder and the unobserved ROI. Both use the
    // generated stream driver in CIL mode and the same ordered writer.
    internal static StreamReport Execute(Stream source, Stream sink, Settings settings,
        StreamOptions options, Index index, CancellationToken token)
    {
        int Append(int tag, ReadOnlySpan<byte> payload)
        {
            Codec.Write(sink, tag, payload);
            return payload.Length;
        }

        Codec.Start(sink);
        StreamReport report;
        if (settings.Schedule is "owned" or "adaptive" or "cooperative")
        {
            var chunks = Rabin.ReadOwned(source, settings.TwoLevel, token);
            report = settings.Cil
                ? Rules.EncodeOwned(chunks, options, Buffers.ShaOne, index.Remember, Buffers.Deflate, Append, token)
                : OrderedStream.ExecuteOwned(chunks, options, Buffers.ShaOne, index.Remember,
                    Buffers.Deflate, Append, static prior => prior == 0 ? 1 : 0, token);
        }
        else
        {
            var chunks = settings.TwoLevel && settings.Schedule is "partitioned" or "indexed"
                ? Rabin.Partitioned(source as MemoryStream ?? throw new ArgumentException("Preload required."),
                    settings.Workers, token, settings.Schedule == "indexed")
                : Rabin.Read(source, settings.TwoLevel, token);
            report = settings.Cil
                ? Rules.EncodeStream(chunks, options, Buffers.ShaOne, index.Remember, Buffers.Deflate, Append, token)
                : OrderedStream.Run(chunks, options, Buffers.ShaOne, index.Remember, Buffers.Deflate, Append, true, token);
        }
        return report;
    }

    // The decision-only measurement excludes the sink, compression and the
    // checksum. Copy the small digest for verification after its loan expires.
    public static (Stats Stats, long Ticks) Kernel(byte[] input, Settings settings, CancellationToken token)
    {
        settings.Validate();
        using var source = new MemoryStream(input, writable: false);
        var rows = new (int Size, int Tag, byte[] Digest)[input.Length / 32 + input.Length / (2 << 20) + 1];
        int count = 0;
        long start = Stopwatch.GetTimestamp();
        var index = new Index();
        var options = settings.Options((size, tag, digest) => rows[count++] = (size, tag, digest.ToArray()));
        var chunks = Rabin.Read(source, settings.TwoLevel, token);
        var report = settings.Cil
            ? Rules.EncodeDecisions(chunks, options, Buffers.ShaOne, index.Remember, token)
            : OrderedStream.Decisions(chunks, options, Buffers.ShaOne, index.Remember,
                static prior => prior == 0 ? 1 : 0, token);
        long ticks = Stopwatch.GetTimestamp() - start;
        if (report.Count != count || report.Transformed != 0 || report.LastReceipt != null)
            throw new InvalidOperationException("Unexpected work in decision-only execution.");
        using var decisions = new Decisions(null);
        foreach (var row in rows.AsSpan(0, count)) decisions.Add(row.Size, row.Tag, row.Digest);
        return (decisions.Finish(), ticks);
    }
}
