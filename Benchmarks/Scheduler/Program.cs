using System.Text.Json;
using Monad.Computation;
using Stopwatch = System.Diagnostics.Stopwatch;
using static Monad.Scheduler.Workloads;

namespace Monad.Scheduler;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static void Print(object value) => Console.WriteLine(JsonSerializer.Serialize(value, Json));

    private sealed class Trial(string variant, int rounds, int workers, bool skew = false)
    {
        private readonly CpuPlan prepared = skew ? new(Skew, Cost) :
            new(Pair, a => a.Name == "mix" ? rounds : 0);
        private readonly Kernel kernel = skew ? SkewKernel : PairKernel(rounds);
        private Report? last;

        public uint Invoke()
        {
            if (variant == "direct") return skew ? DirectSkew() : Direct(rounds);
            if (variant == "pool") return Pool(rounds);
            if (variant != "plan") throw new ArgumentException("Expected direct, pool or plan.");
            last = prepared.Run(kernel, Seeds, workers, Grain);
            if (!last.Success) throw new InvalidOperationException("Plan failed.", last.Errors.FirstOrDefault()?.Error);
            return checked((uint)last.Value);
        }

        public object Metrics() => last == null ? new { } : new
        {
            last.Started, last.Completed, last.Skipped, last.Blocked, last.Peak, last.Queued
        };

        public object Sample(uint expected)
        {
            const int warmups = 3;
            for (int i = 0; i < warmups; i++) Validate(Invoke(), expected);
            int batch = Math.Clamp(250_000 / Math.Max(rounds, 1), 1, 128);
            double[] ns = new double[7];
            int[] peaks = new int[ns.Length], queues = new int[ns.Length];
            for (int i = 0; i < ns.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int j = 0; j < batch; j++) Validate(Invoke(), expected);
                ns[i] = (Stopwatch.GetTimestamp() - start) * (1e9 / Stopwatch.Frequency) / batch;
                peaks[i] = last?.Peak ?? 0;
                queues[i] = last?.Queued ?? 0;
            }
            return new
            {
                track = skew ? "B" : "A", workload = skew ? "synthetic-skew" : "xorshift-pair",
                variant, workers, roundsPerChain = skew ? (int?)null : rounds, expected,
                warmups, batch, ns, medianNs = ns.Order().ElementAt(ns.Length / 2),
                lastMetrics = Metrics(), lastBatchPeaks = last == null ? null : peaks,
                lastBatchQueues = last == null ? null : queues
            };
        }
    }

    private static void Validate(uint actual, uint expected)
    {
        if (actual != expected) throw new InvalidDataException($"Expected {expected}, got {actual}.");
    }

    private static void Benchmark()
    {
        var rows = new List<object>();
        foreach (int rounds in new[] { 0, 1, 1_000, 100_000, 1_000_000, Long })
        {
            uint expected = Direct(rounds);
            foreach (var (variant, workers) in new[] { ("direct", 1), ("pool", 2), ("plan", 1), ("plan", 2) })
                rows.Add(new Trial(variant, rounds, workers).Sample(expected));
        }
        uint result = DirectSkew();
        foreach (var (variant, workers) in new[] { ("direct", 1), ("plan", 1), ("plan", 2) })
            rows.Add(new Trial(variant, Long, workers, true).Sample(result));
        Print(new
        {
            schema = "monad.scheduler.samples.v1", runtime = Environment.Version.ToString(),
            processors = Environment.ProcessorCount, stopwatchHz = Stopwatch.Frequency,
            grainRounds = Grain, seeds = Seeds, rows
        });
    }

    private static void Trace()
    {
        const int workers = 2;
        var cpu = new CpuPlan(Skew, Cost);
        var report = cpu.Run(SkewKernel, Seeds, workers, Grain, trace: true);
        Validate(checked((uint)report.Value), DirectSkew());
        if (!report.Success || report.Skipped != 1) throw new InvalidDataException("Skew execution failed.");
        Print(new
        {
            schema = "monad.scheduler.trace.v1", @case = "skew", track = "B", workers,
            report.ElapsedNs, report.Started, report.Completed, report.Skipped, report.Blocked,
            report.Peak, report.Queued, nodes = report.Trace
        });
    }

    public static int Main(string[] args)
    {
        switch (args)
        {
            case ["--check"]:
                Checks.Run();
                Print(new { ok = true, generatedPlans = 64, slotsPerPlan = 256, seed = 711 });
                break;
            case ["--bench"]: Benchmark(); break;
            case ["--trace"]: Trace(); break;
            case ["--plan"]: Console.WriteLine(PlanDocument.Write([new("Skew", Skew)])); break;
            case ["--pair", var variant, var size, var degree] when
                int.TryParse(size, out var rounds) && rounds >= 0 &&
                int.TryParse(degree, out var workers) && workers is >= 1 and <= 256 &&
                (variant == "plan" || variant == "direct" && workers == 1 || variant == "pool" && workers == 2):
                var trial = new Trial(variant, rounds, workers);
                uint pair = trial.Invoke();
                Print(new { rounds, pair, reps = 1, metrics = trial.Metrics() });
                break;
            default:
                Console.Error.WriteLine("Usage: --check | --bench | --trace | --plan | --pair direct|pool|plan ROUNDS WORKERS");
                return 2;
        }
        return 0;
    }
}
