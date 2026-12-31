using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Monad.Computation;

namespace Monad.Optimization;

// Synthetic Track A, written entirely in C#. The host implements both paths.
// No compiler backend or production scheduler participates in this probe.
internal static class Probe
{
    // Reference values computed via GF(2) jump-ahead, separately for each seed.
    private static readonly (int Rounds, uint Left, uint Right, int Reps)[] Cases =
    [
        (0, 123456789, 987654321, 10000),
        (1, 2714967881, 248404469, 10000),
        (1000, 352297027, 1525081141, 1000),
        (100000, 2034735925, 1608041322, 10),
        (1000000, 1600093042, 2279854461, 2),
        (8000000, 2190678960, 728102442, 1)
    ];

    private static readonly Plan Pair = Plan.Create([
        new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
        new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
        new(3, Form.Apply, "host.Spin", "int", [1], [], []),
        new(4, Form.Apply, "host.Spin", "int", [2], [], []),
        new(5, Form.Apply, "Add", "int", [3, 4], [], [])
    ], 5);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Step(uint x)
    {
        x ^= x << 13;
        x ^= x >> 17;
        return x ^ (x << 5);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint Spin(uint x, int rounds)
    {
        for (int i = 0; i < rounds; i++) x = Step(x);
        return x;
    }

    // A stronger one-thread control. This requires access to both loop bodies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (uint, uint) Interleaved(int rounds)
    {
        uint left = 123456789, right = 987654321;
        for (int i = 0; i < rounds; i++)
        {
            left = Step(left);
            right = Step(right);
        }
        return (left, right);
    }

    private static (uint, uint) Fork(int rounds)
    {
        var right = Task.Run(() => Spin(987654321, rounds));
        uint left = Spin(123456789, rounds);
        return (left, right.GetAwaiter().GetResult());
    }

    private enum Variant { Inline, Fork, Interleaved }

    private static uint Execute(Variant variant, int rounds, int reps, uint expectedLeft, uint expectedRight)
    {
        uint pair = 0;
        for (int i = 0; i < reps; i++)
        {
            (uint left, uint right) = variant switch
            {
                Variant.Fork => Fork(rounds),
                Variant.Interleaved => Interleaved(rounds),
                _ => (Spin(123456789, rounds), Spin(987654321, rounds))
            };
            pair = unchecked(left + right);
            if (left != expectedLeft || right != expectedRight || pair != unchecked(expectedLeft + expectedRight))
                throw new InvalidOperationException("Kernel mismatch.");
        }
        return pair;
    }

    internal static object Kernel(string mode, int rounds, int reps)
    {
        if (mode is not ("inline" or "fork" or "interleaved") || reps is < 1 or > 10000 || !Cases.Any(c => c.Rounds == rounds))
            throw new InvalidDataException("Expected inline/fork/interleaved, a supported sweep size and 1..10000 reps.");
        var c = Cases.Single(c => c.Rounds == rounds);
        var pair = Execute(Enum.Parse<Variant>(mode, true), rounds, reps, c.Left, c.Right);
        return new { mode, rounds, pair, reps, metrics = new { tasks = mode == "fork" ? reps : 0, spins = reps * 2 } };
    }

    private sealed record Sample(double NsPerPair, long AllocatedBytes);

    internal static object Measure()
    {
        var results = new List<object>();
        long overhead = 0;
        foreach (var (rounds, left, right, reps) in Cases)
        {
            Sample Time(Variant variant)
            {
                long bytes = GC.GetTotalAllocatedBytes(true);
                long before = Stopwatch.GetTimestamp();
                Execute(variant, rounds, reps, left, right);
                long ticks = Stopwatch.GetTimestamp() - before;
                return new(ticks * 1e9 / Stopwatch.Frequency / reps, GC.GetTotalAllocatedBytes(true) - bytes);
            }

            // Warm every path, then estimate using independent calibration batches.
            Time(Variant.Inline);
            Time(Variant.Fork);
            Time(Variant.Interleaved);
            long interleavedEstimateNs = (long)Math.Round(Time(Variant.Interleaved).NsPerPair);
            long spinNs = (long)Math.Round(Time(Variant.Inline).NsPerPair / 2);
            if (rounds == 0)
            {
                var extra = Enumerable.Range(0, 5).Select(_ => Time(Variant.Fork).NsPerPair - Time(Variant.Inline).NsPerPair);
                overhead = Math.Max(0, (long)Math.Round(extra.Order().ElementAt(2)));
            }
            var profile = new CostProfile { Workers = 2, ForkNs = overhead, CostNs = new() { ["host.Spin"] = spinNs } };
            var prediction = Optimizer.Analyze(Pair, profile).Alternatives.Single();
            bool forkHint = prediction.Decisions[3].Action == "fork";
            var samples = new List<Sample>[] { [], [], [] };
            for (int i = 0; i < 9; i++)
                for (int j = 0; j < 3; j++)
                {
                    int k = (i + j) % 3;
                    samples[k].Add(Time((Variant)k));
                }
            double Median(int k) => samples[k].Select(s => s.NsPerPair).Order().ElementAt(4);
            double inlineNs = Median(0), forkNs = Median(1), interleavedNs = Median(2);
            results.Add(new
            {
                rounds, left, right, pair = unchecked(left + right), reps, spinNs, prediction,
                inline = samples[0], forked = samples[1], interleaved = samples[2],
                inlineNs, forkNs, interleavedNs, forkHint, matchedFasterMedian = forkHint == (forkNs < inlineNs),
                interleavedEstimateNs, forkBeatsBestSerial = forkNs < Math.Min(inlineNs, interleavedNs),
                tasksPerForkBatch = reps
            });
        }
        return new
        {
            schema = "monad.optimization.probe.v1", track = "A", workload = "synthetic-csharp-xorshift32",
            runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            arch = RuntimeInformation.ProcessArchitecture.ToString(), processors = Environment.ProcessorCount,
            tieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            workers = 2, clockHz = Stopwatch.Frequency, calibratedForkNs = overhead, results
        };
    }
}
