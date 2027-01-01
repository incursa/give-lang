using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Streaming;

internal static class Checks
{
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task<T> Throws<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class Fixture(byte[][] chunks) : ISource
    {
        private int next;
        public int? NextLength() => next < chunks.Length ? chunks[next].Length : null;
        public void Fill(Span<byte> destination) => chunks[next++].CopyTo(destination);
    }

    private sealed class Verify(byte[][] expected, int failAt = -1) : ISink
    {
        public int Count { get; private set; }
        public void Commit(Record record)
        {
            Require(record.Ordinal == Count, "commit order");
            if (Count == failAt) throw new IOException("sink");
            byte[] input = expected[Count];
            Require(record.Raw.SequenceEqual(input), "lease overwritten");
            Require(record.Hash.SequenceEqual(SHA1.HashData(input)), "wrong digest");
            int first = Array.FindIndex(expected, candidate => input.SequenceEqual(candidate));
            Require(record.Owner == first, "wrong duplicate owner");
            if (first == Count)
            {
                using var bytes = new MemoryStream(record.Packed.ToArray());
                using var zlib = new ZLibStream(bytes, CompressionMode.Decompress);
                var decoded = new byte[input.Length];
                zlib.ReadExactly(decoded);
                Require(zlib.ReadByte() == -1 && decoded.SequenceEqual(input), "incorrect compressed data");
            }
            else Require(record.Packed.IsEmpty, "duplicate compressed");
            Count++;
        }
    }

    public static async Task Run()
    {
        int cost = Kernel.Charge(128);
        byte[][] data = [new byte[128], Enumerable.Repeat((byte)1, 128).ToArray(), new byte[128], [2], [2], [3]];
        var limits = new Limits(2, 3, 3 * cost, 4);
        var sink = new Verify(data);
        var stats = new Counters();
        var release = Gate();
        var second = Gate();
        var run = Pipeline.RunAsync(new Fixture(data), sink, limits, stats, before: async (id, stage, token) =>
        {
            if (stage != Stage.Compress) return;
            if (id == 0) await release.Task.WaitAsync(token);
            if (id == 1) second.SetResult();
        });
        await second.Task;
        Require(sink.Count == 0 && stats.Admitted == 3 && stats.OutstandingBytes == limits.Bytes, "held head");
        release.SetResult();
        await run;
        Require(sink.Count == 6 && stats.Compressions == 4 && stats.Skipped == 2 &&
            stats.PeakItems == 3 && stats.PeakBytes == limits.Bytes && stats.PeakWorkers <= 2, "counts");
        Drained(stats);

        // Partial wrap, exact-end wrap, one-slot and serial controls.
        foreach (var config in new[] { new Limits(1, 1, cost), new Limits(1, 4, cost * 2),
            new Limits(2, 4, 2 * cost + 25), new Limits(2, 8, cost * 6) })
        {
            var record = new Verify(data);
            var observed = new Counters();
            await Pipeline.RunAsync(new Fixture(data), record, config, observed);
            Require(record.Count == data.Length && observed.PeakBytes <= config.Bytes, "ring bounds");
            Drained(observed);
        }
        foreach (int count in new[] { 0, 1, 63, 257 })
        {
            using var baseline = new DigestSink();
            using var parallel = new DigestSink();
            var counters = new Counters();
            Program.Serial(new Generated(count), baseline, new Limits(), new Counters());
            await Pipeline.RunAsync(new Generated(count), parallel, new Limits(Bytes: 52000), counters);
            Require(baseline.Finish() == parallel.Finish() && counters.Skipped == count / 4, "serial mismatch");
            if (count > 50) Require(counters.ByteStalls > 0 && counters.Wraps > 0, "byte pressure");
            Drained(counters);
        }

        foreach (var invalid in new[] { limits with { Bytes = cost - 1 }, limits with { Keys = 1 } })
        {
            var counters = new Counters();
            await Throws<InvalidDataException>(Pipeline.RunAsync(new Fixture(data), new Verify(data), invalid, counters));
            Drained(counters);
        }
        var prefix = new Verify(data, 2);
        var failed = new Counters();
        await Throws<IOException>(Pipeline.RunAsync(new Fixture(data), prefix, limits, failed));
        Require(prefix.Count == 2 && failed.Committed == 2, "committed prefix");
        Drained(failed);
        // Variable-size borrowed slices under repeated fragmentation and wrap.
        var random = new Random(1701);
        var varied = new byte[256][];
        for (int i = 0; i < varied.Length; i++)
        {
            if (i > 0 && i % 3 == 0) varied[i] = varied[random.Next(i)];
            else
            {
                varied[i] = new byte[random.Next(1, 4097)];
                random.NextBytes(varied[i]);
            }
        }
        var fuzz = new Counters();
        var audit = new Verify(varied);
        await Pipeline.RunAsync(new Fixture(varied), audit, new Limits(2, 13, 19201), fuzz);
        Require(audit.Count == varied.Length && fuzz.Wraps > 0 && fuzz.PeakBytes <= 19201, "randomized ring");
        Drained(fuzz);
        await ReplayErrors();
        await Cancellation(data, limits);
        await Failure(data, limits);
        Console.WriteLine("PASS serial parity, independent inflate, first occurrence, bounded FIFO, replay framing, failure and cancellation drain");
    }

    private static async Task ReplayErrors()
    {
        byte[] row = new byte[29];
        BinaryPrimitives.WriteInt64LittleEndian(row, 4);
        using var sink = new DigestSink();
        foreach (var (bytes, metadata) in new[] { (new byte[3], row), (new byte[4], row[..28]) })
        {
            var stats = new Counters();
            await Throws<EndOfStreamException>(Pipeline.RunAsync(
                new Replay(new MemoryStream(bytes), new MemoryStream(metadata)), sink, new Limits(), stats));
            Drained(stats);
        }
        await Throws<InvalidDataException>(Pipeline.RunAsync(new Replay(new MemoryStream([0]), new MemoryStream()),
            sink, new Limits(), new Counters()));
    }

    private static async Task Cancellation(byte[][] data, Limits limits)
    {
        using var stop = new CancellationTokenSource();
        var zero = new Counters();
        await Throws<OperationCanceledException>(Pipeline.RunAsync(new Fixture(data), new Verify(data),
            limits, zero, new CancellationToken(true)));
        Require(zero.Admitted == 0, "pre-canceled admission");
        var started = Gate();
        var cleaning = Gate();
        var release = Gate();
        var stats = new Counters();
        var run = Pipeline.RunAsync(new Fixture(data), new Verify(data), limits, stats, stop.Token,
            async (id, _, token) =>
            {
                if (id != 0) return;
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { cleaning.SetResult(); await release.Task; }
            });
        await started.Task;
        stop.Cancel();
        await cleaning.Task;
        Require(!run.IsCompleted && stats.OutstandingBytes != 0, "released before cleanup");
        release.SetResult();
        var error = await Throws<OperationCanceledException>(run);
        Require(error.CancellationToken == stop.Token && stats.Committed == 0, "caller cancellation");
        Drained(stats);
    }

    private static async Task Failure(byte[][] data, Limits limits)
    {
        var started = Gate();
        var counters = new Counters();
        var run = Pipeline.RunAsync(new Fixture(data), new Verify(data), limits, counters, before: async (id, _, token) =>
        {
            if (id == 0)
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { throw new IOException("late"); }
            }
            if (id == 1) { await started.Task; throw new IOException("primary"); }
        });
        var errors = await Throws<AggregateException>(run);
        Require(errors.InnerExceptions.Select(e => e.Message).SequenceEqual(["primary", "late"]), "lost late fault");
        Require(counters.Committed == 0, "fault bypassed prefix");
        Drained(counters);
    }

    private static void Drained(Counters counters) =>
        Require(counters.OutstandingBytes == 0 && counters.Active == 0, "leaked credits or workers");
}
