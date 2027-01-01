// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Benchmarks;
using ClrInterop;

namespace ClrBench;

internal static class Program
{
    private const int Warmup = 16_384;
    private const int Calls = 131_072;
    private const int Rounds = 9;

    private sealed record Input(int Units, int Rate, int Number)
    {
        public string Json { get; } = FormattableString.Invariant($"{{\"rate\":{Rate}}}");
        public int BulkUnits => Units + 6;
    }

    private static readonly Input[] Inputs =
    [
        new(4, 13, int.MinValue), new(5, 0, -500), new(6, 1, -1), new(7, 37, 0),
        new(8, 13, 1), new(9, 999, 100), new(4, 21, 123456789), new(5, 42, int.MaxValue)
    ];

    private static readonly Func<string, int> Parse = RateJson.Parse;
    private static readonly Func<int, int> Adjust = Arithmetic;

    private static int Arithmetic(int number) => unchecked((number * 17 + 5) % 97);

    private static int DirectPrice(int units, string json) =>
        units < 10 ? units * 12 : units * (RateJson.Parse(json) + 1);

    private sealed record Row(string Work, string Path, Func<Input, int> Run, Func<Input, int> Expected)
    {
        public long[] Ticks { get; } = new long[Rounds];
        public long[] Bytes { get; } = new long[Rounds];
    }

    private static Row[] Cases()
    {
        static int Rate(Input i) => i.Rate;
        static int Bulk(Input i) => i.BulkUnits * (i.Rate + 1);
        static int Retail(Input i) => i.Units * 12;
        static int Adjustment(Input i) => unchecked((int)((long)i.Number * 17 + 5)) % 97;

        return
        [
            new("Read JSON", "C# direct", i => RateJson.Parse(i.Json), Rate),
            new("Read JSON", "MSF callback", i => Baseline.ReadRate(i.Json, Parse), Rate),
            new("Bulk price", "C# direct", i => DirectPrice(i.BulkUnits, i.Json), Bulk),
            new("Bulk price", "MSF callback", i => Baseline.PriceJson(i.BulkUnits, i.Json, Parse), Bulk),
            new("Skip JSON", "C# direct", i => DirectPrice(i.Units, i.Json), Retail),
            new("Skip JSON", "MSF callback", i => Baseline.PriceJson(i.Units, i.Json, Parse), Retail),
            new("Arithmetic", "C# direct", i => Arithmetic(i.Number), Adjustment),
            new("Arithmetic", "MSF local", i => Baseline.LocalAdjustment(i.Number), Adjustment),
            new("Arithmetic", "MSF callback", i => Baseline.ImportedAdjustment(i.Number, Adjust), Adjustment)
        ];
    }

    private static void Check(Row[] rows)
    {
        foreach (var row in rows)
        foreach (var input in Inputs)
            if (row.Run(input) != row.Expected(input))
                throw new InvalidOperationException($"Wrong {row.Work} result via {row.Path} for {input}.");

        int calls = 0;
        int Counted(string json)
        {
            calls++;
            return RateJson.Parse(json);
        }

        foreach (var i in Inputs)
        {
            calls = 0;
            Baseline.PriceJson(i.Units, i.Json, Counted);
            if (calls != 0) throw new InvalidOperationException("Unexpected retail parse.");
            Baseline.PriceJson(i.BulkUnits, i.Json, Counted);
            if (calls != 1) throw new InvalidOperationException("Expected one bulk parse.");
            Baseline.ReadRate(i.Json, Counted);
            if (calls != 2) throw new InvalidOperationException("Expected one rate parse.");
        }

        calls = 0;
        if (Baseline.PriceJson(4, "{", Counted) != 48 || calls != 0)
            throw new InvalidOperationException("Retail must skip malformed JSON.");
        try
        {
            Baseline.PriceJson(10, "{", Counted);
            throw new InvalidOperationException("Malformed bulk JSON was accepted.");
        }
        catch (InvalidDataException) when (calls == 1) { }

        // Distinguish genuine delegation from a built-in that happens to return the same numbers.
        if (Baseline.ReadRate("opaque", static _ => 71) != 71 ||
            Baseline.ImportedAdjustment(42, static n => n + 1) != 43)
            throw new InvalidOperationException("The export did not use the supplied callback.");
        Console.WriteLine($"PASS {rows.Length} paths x {Inputs.Length} inputs, skipped/required parsing and callback substitution");
    }

    private static long Batch(Func<Input, int> run, int count)
    {
        long sum = 0;
        for (int i = 0; i < count; i++) sum += run(Inputs[i % Inputs.Length]);
        return sum;
    }

    private static void Measure(Row[] rows)
    {
        var expected = rows.Select(row => Batch(row.Expected, Calls)).ToArray();
        foreach (var row in rows)
            if (Batch(row.Run, Warmup) != Batch(row.Expected, Warmup))
                throw new InvalidOperationException("Warmup checksum mismatch.");

        // Rotate the first path so each row visits every position in the nine rounds.
        for (int round = 0; round < Rounds; round++)
        for (int offset = 0; offset < rows.Length; offset++)
        {
            int index = (round + offset) % rows.Length;
            var row = rows[index];
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            long actual = Batch(row.Run, Calls);
            row.Ticks[round] = Stopwatch.GetTimestamp() - start;
            row.Bytes[round] = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (actual != expected[index])
                throw new InvalidOperationException($"Checksum mismatch for {row.Work} via {row.Path}.");
        }

        Console.WriteLine($"Warmup {Warmup}, {Rounds} rounds of {Calls} calls per path");
        Console.WriteLine("Work          Path             ns/call median       min       max   B/call median");
        double ns = 1e9 / Stopwatch.Frequency / Calls;
        foreach (var row in rows)
        {
            Array.Sort(row.Ticks);
            Array.Sort(row.Bytes);
            Console.WriteLine($"{row.Work,-14}{row.Path,-18}{row.Ticks[Rounds / 2] * ns,13:F2}" +
                $"{row.Ticks[0] * ns,10:F2}{row.Ticks[^1] * ns,10:F2}{(double)row.Bytes[Rounds / 2] / Calls,16:F2}");
        }
    }

    public static int Main(string[] args)
    {
        if (args is not ([] or ["--check"]))
        {
            Console.Error.WriteLine("Usage: sh Experiments/ClrBench/run.sh [--check]");
            return 1;
        }
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} | " +
            $"{RuntimeInformation.ProcessArchitecture} | {Environment.ProcessorCount} logical CPUs");
        Console.WriteLine($"Server GC {GCSettings.IsServerGC} | tiered compilation disabled by project | timer {Stopwatch.Frequency} Hz");
        var rows = Cases();
        Check(rows);
        if (args.Length == 0) Measure(rows);
        return 0;
    }
}
