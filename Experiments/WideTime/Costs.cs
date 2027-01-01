// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using Preview;

namespace WideTime;

internal static class Costs
{
    private const int Calls = 65_536, Rounds = 7;
    private sealed record Sample(int Status, TimeSpan Elapsed, TimeSpan Limit)
    {
        public string Encoded { get; } = TickAdapter.Encode(Elapsed);
    }

    private sealed record Row(string Name, Func<Sample, bool> Current)
    {
        public long[] Ticks { get; } = new long[Rounds];
        public long[] Bytes { get; } = new long[Rounds];
    }

    public static void Run()
    {
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} | " +
            $"{RuntimeInformation.ProcessArchitecture} | {Rounds} batches of {Calls} calls per row");
        Measure("Common domain", int.MaxValue, 300_000_000, 10);
        Measure("Wide domain", 5 * TimeSpan.TicksPerMinute, (1L << 53) + 1, long.MaxValue);
    }

    private static void Measure(string label, long healthy, long degraded, long unhealthy)
    {
        var policy = new CachePolicy(TimeSpan.FromTicks(healthy), TimeSpan.FromTicks(degraded),
            TimeSpan.FromTicks(unhealthy));
        var inputs = new[] { (2, healthy), (1, degraded), (0, unhealthy), (-1, unhealthy) }
            .SelectMany(pair => new long[] { -1, 0, pair.Item2 - 1, pair.Item2 }
                .Select(age => new Sample(pair.Item1, TimeSpan.FromTicks(age), TimeSpan.FromTicks(pair.Item2))))
            .ToArray();

        var rows = new List<Row>
        {
            new("C# signed ticks", s => s.Elapsed.Ticks < (s.Status switch { 2 => healthy, 1 => degraded, _ => unhealthy })),
            new("Wide, preformatted elapsed", s => policy.CurrentText(true, s.Status, s.Encoded)),
            new("Wide, format elapsed", s => policy.Current(true, s.Status, s.Elapsed))
        };
        if (healthy <= int.MaxValue && degraded <= int.MaxValue && unhealthy <= int.MaxValue)
            rows.Add(new("HealthPilot, int ticks", s => Availability.Current(1, s.Status,
                (int)Math.Clamp(s.Elapsed.Ticks, int.MinValue, int.MaxValue),
                checked((int)healthy), checked((int)degraded), checked((int)unhealthy)) != 0));

        int Batch(Row row, int count)
        {
            int hits = 0;
            for (int i = 0; i < count; ++i)
                if (row.Current(inputs[i % inputs.Length])) hits++;
            return hits;
        }

        int hitsPerCycle = inputs.Count(s => s.Elapsed < s.Limit);
        foreach (var row in rows)
        {
            foreach (var sample in inputs)
                if (row.Current(sample) != (sample.Elapsed < sample.Limit))
                    throw new InvalidOperationException($"Wrong result from {row.Name}.");
            Batch(row, 4096);
        }

        for (int round = 0; round < Rounds; ++round)
        for (int i = 0; i < rows.Count; ++i)
        {
            var row = rows[(i + round) % rows.Count];
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int hits = Batch(row, Calls);
            row.Ticks[round] = Stopwatch.GetTimestamp() - start;
            row.Bytes[round] = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (hits != hitsPerCycle * (Calls / inputs.Length)) throw new InvalidOperationException("Hit count mismatch.");
        }

        Console.WriteLine($"{label,-30}   median ns/call    median B/call");
        foreach (var row in rows)
        {
            Array.Sort(row.Ticks);
            Array.Sort(row.Bytes);
            Console.WriteLine($"{row.Name,-30} {row.Ticks[Rounds / 2] * 1e9 / Stopwatch.Frequency / Calls,16:F1}" +
                $"{(double)row.Bytes[Rounds / 2] / Calls,17:F1}");
        }
    }
}
