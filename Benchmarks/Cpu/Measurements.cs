using System.Diagnostics;

internal readonly record struct Sample(double WallMs, double CpuMs, long AllocatedBytes,
    int Gc0, int Gc1, int Gc2, int ThreadCount, int PoolThreadCount);

internal static class Measurements
{
    internal static Sample Take(Workload work, uint expected, Process process)
    {
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        long bytes = GC.GetTotalAllocatedBytes(precise: true);
        var cpuStart = Environment.CpuUsage.TotalTime;
        long start = Stopwatch.GetTimestamp();
        uint checksum = work.Run(Workload.Mix);
        var wall = Stopwatch.GetElapsedTime(start);
        var cpu = Environment.CpuUsage.TotalTime - cpuStart;
        bytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
        gen0 = GC.CollectionCount(0) - gen0;
        gen1 = GC.CollectionCount(1) - gen1;
        gen2 = GC.CollectionCount(2) - gen2;
        if (checksum != expected) throw new InvalidOperationException("Inconsistent sample checksum.");

        // Thread enumeration can allocate. Do it outside every timed section.
        process.Refresh();
        return new(wall.TotalMilliseconds, cpu.TotalMilliseconds, bytes,
            gen0, gen1, gen2, process.Threads.Count, ThreadPool.ThreadCount);
    }

    internal static Sample[] Collect(Workload work, uint checksum, Process process)
    {
        var samples = new Sample[work.Repeat];
        for (int i = 0; i < samples.Length; i++) samples[i] = Take(work, checksum, process);
        return samples;
    }

    internal static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
