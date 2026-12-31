using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Dedup;

internal static class Checks
{
    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Guard()
    {
        int calls = 0;
        var options = new Settings(true, false, 2, 4).Options((_, _, _) => { });
        var probe = new Monad.Runtime.BufferOperation(1, 0, 1, (input, destination) =>
        {
            calls++;
            destination[0] = 42;
            return 1;
        });
        Monad.Runtime.StreamReport Prepare(int prior) => Rules.EncodeStream([[17]], options, Buffers.ShaOne, _ => prior, probe,
            (tag, payload) => payload.Length, default);
        Require(Prepare(-1) is { Transformed: 0, LastReceipt: 20 } && calls == 0, "Reference executed Deflate.");
        Require(Prepare(0) is { Transformed: 1, LastReceipt: 1 } && calls == 1, "Literal skipped Deflate.");
        Throws<IOException>(() => Rules.EncodeStream([[17]], options, Buffers.ShaOne,
            _ => throw new IOException(), probe, (_, _) => 0, default));
        Require(calls == 1, "Preparation started after index failure.");
        Throws<IOException>(() => Rules.EncodeStream([[17]], options, Buffers.ShaOne, _ => 0,
            probe with { Invoke = (_, _) => throw new IOException() }, (_, _) => 0, default));
    }

    private static byte[] Encode(byte[] raw, Settings settings, out Result result)
    {
        using var sink = new MemoryStream();
        result = Pipeline.Encode(new MemoryStream(raw), sink, settings, default);
        Require(result.PeakInFlight <= settings.Window &&
            result.PeakBytes < Settings.BatchBytes + Codec.MaxChunk, "Batch bounds exceeded.");
        var encoded = sink.ToArray();
        using var restored = new MemoryStream();
        var decoded = Codec.Decode(new MemoryStream(encoded), restored, default);
        Require(decoded == result.Stats && raw.AsSpan().SequenceEqual(restored.ToArray()), "Round trip failed.");
        return encoded;
    }

    private static void Malformed()
    {
        void Reject(byte[] wire)
        {
            using var sink = new MemoryStream();
            try { Codec.Decode(new MemoryStream(wire), sink, default); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { return; }
            throw new InvalidOperationException("Invalid archive was accepted.");
        }
        var archive = Encode(new byte[64], new(true, false, 2, 8), out _);
        int split = archive.Length - 29;
        Reject(archive[..4]);
        Reject([0, .. archive[1..]]);
        Reject([.. archive[..5], 2, .. archive[6..]]);
        Reject(archive[..^1]);
        Reject([.. archive[..5], .. archive[split..]]); // forward reference
        Reject([.. archive, .. archive[5..split]]); // repeated literal
        var oversized = archive.ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(oversized.AsSpan(6), ulong.MaxValue);
        Reject(oversized);
        var trailing = archive[..split];
        BinaryPrimitives.WriteUInt64LittleEndian(trailing.AsSpan(6), (ulong)(split - 14 + 1));
        Reject([.. trailing, 0]); // zlib stream ends before record
        archive[split - 1] ^= 1;
        Reject(archive);
    }

    private sealed class ShortReads(byte[] input) : MemoryStream(input)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(32, buffer.Length)]);
    }

    private sealed class ObservedSink(Action<int> observe) : MemoryStream
    {
        private int writes;
        public override void Write(ReadOnlySpan<byte> data)
        {
            observe(++writes);
            base.Write(data);
        }
    }

    private static void Backpressure(bool cil)
    {
        var options = new Settings(cil, false, 2, 4);
        using var input = new ShortReads(new byte[1024]);
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var sink = new ObservedSink(write =>
        {
            if (write != 3) return;
            blocked.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        });
        var task = Task.Run(() => Pipeline.Encode(input, sink, options, default));
        try
        {
            Require(blocked.Wait(TimeSpan.FromSeconds(10)), "Sink was never reached.");
            Require(input.Position == 4 * 32, "Read beyond the blocked batch.");
        }
        finally { release.Set(); }
        var result = task.GetAwaiter().GetResult();
        Require(result.Batches == 8 && result.PeakInFlight == 4 && result.Compressions == 1,
            "Bad batch boundaries or duplicate admission.");

        input.Position = 0;
        using var failing = new ObservedSink(write => { if (write == 3) throw new IOException(); });
        Throws<IOException>(() => Pipeline.Encode(input, failing, options, default));
        Require(input.Position == 128 && failing.Length == 14, "Progress after output fault.");

        input.Position = 0;
        using var stop = new CancellationTokenSource();
        using var cancel = new ObservedSink(write => { if (write == 3) stop.Cancel(); });
        Throws<OperationCanceledException>(() => Pipeline.Encode(input, cancel, options, stop.Token));
        Require(input.Position == 128 && cancel.Length < sink.Length, "Progress after cancellation.");
        input.Position = 0;
        Throws<OperationCanceledException>(() => Pipeline.Encode(input, cancel, options, stop.Token));
        Require(input.Position == 0, "Pre-cancelled input consumed.");
    }

    public static object Run()
    {
        Guard();
        Malformed();
        Backpressure(false);
        Backpressure(true);
        var control = new Settings(false, false, 1, 1);
        byte[] zeros = new byte[65536];
        var baseline = Encode(zeros, control, out var info);
        Require(info.Stats is { Chunks: 2048, Unique: 1,
            Hash: "280cbcc25f67870177949494bfad68dd208c3864136b1992c9df495c85a54601" },
            "Zero decision vector differs from PARSEC.");
        var skew = new byte[2 * 1024 * 1024 + 9999];
        new Random(19).NextBytes(skew);
        Array.Clear(skew, 0, 2048);
        int cases = 0;
        foreach (var raw in new byte[][] { [], [1], new byte[31], new byte[32], new byte[33], zeros, skew })
        foreach (bool twoLevel in new[] { false, true })
        {
            var expected = Encode(raw, control with { TwoLevel = twoLevel }, out _);
            foreach (var (workers, window) in new[] { (1, 7), (2, 64) })
            {
                var actual = Encode(raw, new(true, twoLevel, workers, window), out _);
                Require(actual.AsSpan().SequenceEqual(expected), "CIL archive differs.");
                cases++;
            }
        }
        return new { ok = true, runtime = Environment.Version.ToString(), guard = true, malformed = 9, backpressure = true, cancellation = true,
            output_fault = true, comparisons = cases, zlib = Codec.Version,
            zeros_ddp_sha256 = Convert.ToHexStringLower(SHA256.HashData(baseline)) };
    }
}
