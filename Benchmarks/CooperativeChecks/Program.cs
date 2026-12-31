using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Monad.Runtime;

namespace CooperativeChecks;

internal static class Program
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(15);
    private static readonly BufferOperation Copy = new(0, 1, 1, (src, dst) =>
    {
        src.CopyTo(dst);
        return src.Length;
    });

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private enum Exit { Success, Fault, Cancel }

    // Arrange a real backlog: wait on the source side until the single
    // helper has claimed slot 0. Only the caller can now process slot 1.
    private static async Task<object> Rendezvous(Exit exit)
    {
        using var policy = CpuExecution.Limit(2);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var helped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentinel = new IOException("caller fault");
        int caller = 0, returned = 0, drained = 0, pulls = 0, commits = 0, decisions = 0;
        int callerKernels = 0, helperKernels = 0;
        var options = new StreamOptions(4, 2, 2, 1, 66, 0) { Rolling = true, Cooperative = true };

        IEnumerable<byte[]> Input()
        {
            pulls++;
            yield return [0];
            Check(entered.Wait(Watchdog), "Helper did not take the first item");
            pulls++;
            yield return [1];
            Check(commits > 0, "Pulled beyond item credit");
            pulls++;
            yield return [2];
        }

        int Project(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            if (Environment.CurrentManagedThreadId == caller) callerKernels++;
            else helperKernels++;
            if (src[0] == 0)
            {
                Check(Environment.CurrentManagedThreadId != caller, "Caller took the first item");
                dst[0] = 123;
                entered.Set();
                try
                {
                    Check(release.Wait(Watchdog), "No coordinator help");
                    Check(src[0] == 0 && dst[0] == 123, "Released a live kernel buffer");
                }
                finally { Volatile.Write(ref returned, 1); }
            }
            if (src[0] == 1)
            {
                Check(Environment.CurrentManagedThreadId == caller, "Wrong backlog lane");
                if (exit == Exit.Cancel) cancel.Cancel();
                helped.SetResult();
                if (exit == Exit.Fault) throw sentinel;
            }
            return Copy.Invoke(src, dst);
        }

        var run = Task.Run(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            try
            {
                return OrderedStream.Run(Input(), options, Copy with { Invoke = Project },
                    digest =>
                    {
                        Check(Environment.CurrentManagedThreadId == caller && digest[0] == decisions++,
                            "Out-of-order decision");
                        return 0;
                    }, Copy, (tag, bytes) =>
                    {
                        Check(Environment.CurrentManagedThreadId == caller && tag == 0 && bytes[0] == commits,
                            "Out-of-order commit");
                        return ++commits;
                    }, false, cancel.Token);
            }
            finally { drained = Volatile.Read(ref returned); }
        });

        try
        {
            await Task.WhenAny(helped.Task, run).WaitAsync(Watchdog);
            if (run.IsCompleted) await run;
            Check(helped.Task.IsCompleted && !run.IsCompleted && pulls == 2 && decisions == 0 && commits == 0,
                "Passed an unfinished predecessor");
        }
        finally { release.Set(); }

        StreamReport? report = null;
        try { report = await run.WaitAsync(Watchdog); }
        catch (IOException error) when (exit == Exit.Fault && ReferenceEquals(error, sentinel)) { }
        catch (OperationCanceledException error) when (exit == Exit.Cancel && error.CancellationToken == cancel.Token) { }
        Check(drained == 1, "Returned before helper drain");
        if (exit == Exit.Success)
            Check(report is { Count: 3, Transformed: 0, LastReceipt: 3, PeakWorkers: 2, Queued: 1 } &&
                report.InlineKernels == callerKernels && report.DispatchedKernels == helperKernels,
                "Wrong caller/helper accounting");
        else Check(report == null && commits == 0 && pulls == 2, "Unexpected work after stop");
        var next = OrderedStream.Run([[1], [2]], options, Copy, _ => 0, Copy, (_, _) => 1, false);
        Check(next.Queued == 1, "Shared worker permit was not returned");
        return new { exit = exit.ToString(), callerKernels, helperKernels, commits, pulls, drained };
    }

    private static uint Spin(uint x, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
        }
        return x;
    }

    // Synthetic projection and transform. The ordinal checker is shared by
    // all three modes. No file I/O, external codec or compiler is involved.
    private static object Measure(int rounds, int workers, bool cooperative, int samples)
    {
        using var policy = CpuExecution.Limit(workers);
        const int count = 96;
        var input = new byte[count][];
        var expected = new uint[count];
        for (int i = 0; i < count; ++i)
        {
            uint seed = 123456789u + (uint)i;
            input[i] = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(input[i], seed);
            expected[i] = i % 3 == 0 ? seed : Spin(seed, rounds);
        }
        var options = new StreamOptions(workers, 12, 48, 4, 432, 0) { Rolling = true, Cooperative = cooperative };
        var kernel = Copy with { Invoke = (src, dst) =>
        {
            uint seed = BinaryPrimitives.ReadUInt32LittleEndian(src);
            BinaryPrimitives.WriteUInt32LittleEndian(dst, Spin(seed, rounds));
            return 4;
        }};
        int committed = 0;
        int Sink(int tag, ReadOnlySpan<byte> payload)
        {
            int i = committed++;
            Check(tag == (i % 3 == 0 ? 0 : 1) && BinaryPrimitives.ReadUInt32LittleEndian(payload) == expected[i],
                "Tag, payload or order mismatch");
            return i;
        }

        long[] elapsed = new long[samples], calls = new long[samples], waits = new long[samples];
        int[] peaks = new int[samples];
        for (int i = -2; i < samples; ++i)
        {
            committed = 0;
            long start = Stopwatch.GetTimestamp();
            var r = OrderedStream.Run(input, options, Copy,
                b => (int)(BinaryPrimitives.ReadUInt32LittleEndian(b) % 3), kernel, Sink, false);
            long ticks = Stopwatch.GetTimestamp() - start;
            Check(committed == count && r is { Count: count, Transformed: 64, Windows: 8, LastReceipt: 95 } &&
                r.InlineKernels + r.DispatchedKernels == 160 && r.PeakWorkers <= workers &&
                r.PeakItems <= 12 && r.PeakRawBytes <= 48 && r.PeakReservedBytes <= 432, "Accounting mismatch");
            if (!cooperative && workers == 2) Check(r.InlineKernels == 0, "Baseline used caller for maps");
            if (workers == 1) Check(r.DispatchedKernels == 0, "Unexpected helper");
            if (i < 0) continue;
            elapsed[i] = ticks;
            calls[i] = r.InlineKernels;
            waits[i] = r.WaitTicks;
            peaks[i] = r.PeakWorkers;
        }
        return new { rounds, workers, cooperative, count, transformed = 64,
            checksum = expected.Sum(value => (long)value), elapsed, calls, waits, peaks,
            medianUs = elapsed.Order().ElementAt(samples / 2) * 1e6 / Stopwatch.Frequency };
    }

    // Cycle the same slots, varying the number of possible helpers, input
    // credits and skip density. Completions may arrive during a caller kernel.
    private static int Reuse()
    {
        const int cases = 48;
        byte[][] input = [.. Enumerable.Range(0, 251).Select(i => new byte[] { (byte)i })];
        for (int test = 0; test < cases; test++)
        {
            int workers = test % 3 + 2;
            using var policy = CpuExecution.Limit(workers);
            int window = 1 << (test / 3 % 4);
            int credit = 1 + (test * 7 % window);
            var options = new StreamOptions(workers, window, window, 1, 33L * credit, 0)
            {
                Rolling = true, Cooperative = true
            };
            int commits = 0, selected = 0;
            int Tag(int id) => (test / 12) switch
            {
                0 => 0, 1 => 1, 2 => id % 2, _ => id % 7 == 0 ? 1 : 0
            };
            int Sink(int tag, ReadOnlySpan<byte> payload)
            {
                Check(tag == Tag(commits) && payload[0] == commits, "Corrupt ring position");
                selected += tag;
                return ++commits;
            }
            var r = OrderedStream.Run(input, options, Copy, b => Tag(b[0]), Copy, Sink, false);
            Check(r.Count == input.Length && commits == input.Length && r.Transformed == selected &&
                r.InlineKernels + r.DispatchedKernels == input.Length + selected &&
                r.PeakItems <= credit && r.PeakReservedBytes <= 33L * credit && r.PeakWorkers <= workers,
                "Ring accounting, budget or reservation mismatch");
        }
        return cases;
    }

    public static async Task Main(string[] args)
    {
        if (args is not ([] or ["--check"])) throw new ArgumentException("Expected --check or no arguments");
        var gates = new List<object>();
        foreach (var exit in Enum.GetValues<Exit>()) gates.Add(await Rendezvous(exit));
        int reuseCases = await Task.Run(Reuse).WaitAsync(Watchdog);
        var measurements = new List<object>();
        if (args.Length == 0)
        {
            foreach (int rounds in new[] { 0, 120_000 })
            foreach (var (workers, cooperative) in new[] { (1, true), (2, false), (2, true) })
                measurements.Add(Measure(rounds, workers, cooperative, 7));
        }
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, gates, reuseCases,
            frequency = Stopwatch.Frequency, measurements }));
    }
}
