#if ADAPTIVE
using System.Diagnostics;
using Monad.Runtime;

namespace MemoryBench;

internal static class Adaptive
{
    public static object Probe(Trial[] trials, bool check)
    {
        using var two = CpuExecution.Limit(2);
        var observations = new List<object>();
        foreach (var trial in trials.Where(t => t.Variant == "cil-cached" && t.Group is "pair-32" or "pair-8000000"))
        {
            // Let the same adaptive site forget the earlier workload before
            // timing a different cost class. Calls include exactly one pair.
            int n = trial.Iterations;
            for (int i = 0; i < (n == 1 ? 4 : 64); i++)
                if (trial.Run() != trial.Expected) throw new InvalidDataException("Adaptive warmup failed.");

            var samples = new List<object>();
            for (int i = 0; !check && i < 7; i++)
            {
                long sum = 0;
                long before = GC.GetTotalAllocatedBytes(true);
                long start = Stopwatch.GetTimestamp();
                for (int j = 0; j < n; j++) sum += trial.Run();
                long ticks = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetTotalAllocatedBytes(true) - before;
                if (sum != (long)trial.Expected * n) throw new InvalidDataException("Adaptive sample failed.");
                samples.Add(new { ticks, bytes, sum, nsPerOp = ticks * 1e9 / Stopwatch.Frequency / n, bytesPerOp = (double)bytes / n });
            }

            using var trace = CpuExecution.Trace();
            if (trial.Run() != trial.Expected) throw new InvalidDataException("Adaptive trace failed.");
            var events = trace.Snapshot();
            if (events.Length != 4 || events.GroupBy(e => e.Slot).Count(g =>
                    g.Select(e => e.Phase).SequenceEqual(["start", "end"])) != 2)
                throw new InvalidDataException("Expected two completed operand intervals.");
            observations.Add(new { trial.Group, iterations = n, samples, events });
        }
        return new { workers = 2, observations };
    }
}
#endif
