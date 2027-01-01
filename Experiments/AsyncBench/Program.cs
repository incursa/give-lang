// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using ClrInterop;
using Fetch = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<string>>;

namespace AsyncBench;

internal static class Program
{
    private const int Rounds = 7;
    private const int DelayMs = 1;
    private static readonly Func<string, int> Parse = RateJson.Parse;
    private static readonly Task<string> First = Task.FromResult(Body(10));
    private static readonly Task<string> Second = Task.FromResult(Body(20));

    internal static string Body(int units) => units switch
    {
        10 => """{"rate":13}""",
        20 => """{"rate":11}""",
        _ => throw new InvalidOperationException("Unexpected supplier request.")
    };

    private static Task<string> Ready(int units, CancellationToken token) => units switch
    {
        10 => First,
        20 => Second,
        _ => throw new InvalidOperationException("Unexpected supplier request.")
    };

    private static async Task<string> Delayed(int units, CancellationToken token)
    {
        await Task.Delay(DelayMs, token).ConfigureAwait(false);
        return Body(units);
    }

    private sealed record Row(Workload Work, string Host, Call Invoke)
    {
        public double[] Latency { get; } = new double[Rounds];
        public double[] Allocated { get; } = new double[Rounds];
        public int Pending { get; set; }
    }

    private static async Task<int> Batch(Row row, Fetch fetch, int count)
    {
        int pending = 0, checksum = 0;
        for (int i = 0; i < count; i++)
        {
            var task = row.Invoke(Parse, fetch);
            if (!task.IsCompleted) pending++;
            checksum += await task.ConfigureAwait(false);
        }
        if (checksum != row.Work.Result * count)
            throw new InvalidOperationException($"Bad checksum for {row.Work.Kind} via {row.Host}.");
        return pending;
    }

    private static async Task Measure(bool delayed, bool checkOnly)
    {
        Fetch fetch = delayed ? Delayed : Ready;
        var rows = Workload.All.SelectMany(w => new[]
        {
            new Row(w, "C#", w.Direct), new Row(w, "Quotes.dll", w.Generated)
        }).ToArray();

        // A skipped call has no delay. Give it the same batch size in both profiles.
        int Calls(Row row) => delayed && row.Work.Reads > 0 ? 24 : 4096;
        foreach (var row in rows)
        {
            int warmup = checkOnly ? 3 : Calls(row) / 4;
            int pending = await Batch(row, fetch, warmup);
            if (delayed && row.Work.Reads > 0 && pending == 0)
                throw new InvalidOperationException($"No suspension observed for {row.Work.Kind} via {row.Host}.");
        }
        if (checkOnly) return;

        for (int round = 0; round < Rounds; round++)
        for (int i = 0; i < rows.Length; i++)
        {
            // Alternate which host goes first within each pair.
            var row = rows[i ^ (round & 1)];
            int count = Calls(row);
            // Continuations can run on another thread. Take process-wide deltas around a whole batch.
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            int pending = await Batch(row, fetch, count);
            long elapsed = Stopwatch.GetTimestamp() - start;
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            row.Latency[round] = elapsed * 1e9 / Stopwatch.Frequency / count;
            row.Allocated[round] = (double)allocated / count;
            row.Pending += pending;
        }

        Console.WriteLine(delayed ? $"Provider: Task.Delay({DelayMs} ms)" : "Provider: cached completed task");
        Console.WriteLine("Path       Host          Calls    Pending   ns/call median        min        max  B/call median");
        foreach (var row in rows)
        {
            Array.Sort(row.Latency);
            Array.Sort(row.Allocated);
            Console.WriteLine($"{row.Work.Kind,-11}{row.Host,-12}{Calls(row)*Rounds,7}{row.Pending,11}" +
                $"{row.Latency[Rounds / 2],17:F1}{row.Latency[0],11:F1}{row.Latency[^1],11:F1}" +
                $"{row.Allocated[Rounds / 2],15:F1}");
        }
    }

    public static async Task<int> Main(string[] args)
    {
        if (args is not ([] or ["--check"]))
        {
            Console.Error.WriteLine("Usage: sh Experiments/AsyncBench/run.sh [--check]");
            return 1;
        }

        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} | " +
            $"{RuntimeInformation.ProcessArchitecture} | {Environment.ProcessorCount} logical CPUs");
        Console.WriteLine($"Server GC {GCSettings.IsServerGC} | project tiering off | timer {Stopwatch.Frequency} Hz");
        await Checks.Run();
        if (args.Length == 0)
            Console.WriteLine($"{Rounds} warmed batches per row | Pending counts incomplete tasks at return | process-wide managed bytes");
        foreach (bool delayed in new[] { false, true })
            await Measure(delayed, args.Length != 0).WaitAsync(TimeSpan.FromMinutes(2));
        if (args.Length != 0) Console.WriteLine("PASS completed and delayed provider checks");
        return 0;
    }
}
