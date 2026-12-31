using System.Diagnostics;

internal readonly record struct Interval(int? Seed, int Thread, long StartNs, long EndNs);
internal sealed record Probe(int Peak, int DistinctThreads, Interval[] Intervals,
    long OverlapNs, double WallMs, double CpuMs, bool? GatePassed)
{
    // The passive probe and the rendezvous are different invocations. The wait cannot
    // increase the overlap or the CPU/wall ratio reported by the passive probe.
    internal static Probe Observe(Workload work, uint checksum)
    {
        var intervals = new Interval[work.Variant switch { "add" => 0, "fused" => 1, _ => 2 }];
        long origin = 0;
        long Nanoseconds() => (long)((Stopwatch.GetTimestamp() - origin) * (1e9 / Stopwatch.Frequency));

        int ObserveMix(int seed, int rounds)
        {
            if (intervals.Length != 2)
                throw new InvalidOperationException("A callback-free control invoked Mix.");
            int index = seed == Workload.Left ? 0 : 1;
            int thread = Environment.CurrentManagedThreadId;
            long start = Nanoseconds();
            int result = Workload.Mix(seed, rounds);
            intervals[index] = new(seed, thread, start, Nanoseconds());
            return result;
        }

        int caller = Environment.CurrentManagedThreadId;
        var cpuStart = Environment.CpuUsage.TotalTime;
        origin = Stopwatch.GetTimestamp();
        uint result = work.Run(ObserveMix);
        long end = Stopwatch.GetTimestamp();
        var cpu = Environment.CpuUsage.TotalTime - cpuStart;
        var wall = Stopwatch.GetElapsedTime(origin, end);
        if (work.Variant == "fused")
            intervals[0] = new(null, caller, 0, (long)wall.TotalNanoseconds);
        if (result != checksum || (intervals.Length == 2 &&
            (intervals[0].Seed != Workload.Left || intervals[1].Seed != Workload.Right)))
            throw new InvalidOperationException("Inconsistent probe callbacks.");

        long overlap = intervals.Length < 2 ? 0 :
            Math.Max(0, intervals.Min(x => x.EndNs) - intervals.Max(x => x.StartNs));
        int distinct = intervals.Select(x => x.Thread).Distinct().Count();
        if (overlap > 0 && (distinct < 2 || work.Workers == 1 || work.Variant is "serial" or "direct"))
            throw new InvalidOperationException("Unexpected overlapping callbacks.");

        bool? gatePassed = work.Workers > 1 && work.Rounds >= Workload.DefaultRounds &&
            work.Variant is "auto" or "parallel" ? Rendezvous(work, checksum) : null;
        return new(overlap > 0 ? 2 : distinct == 0 ? 0 : 1,
            distinct, intervals, overlap, wall.TotalMilliseconds, cpu.TotalMilliseconds, gatePassed);
    }

    private static bool Rendezvous(Workload work, uint checksum)
    {
        using var arrivals = new CountdownEvent(2);
        int timedOut = 0;
        int GatedMix(int seed, int rounds)
        {
            arrivals.Signal();
            if (!arrivals.Wait(TimeSpan.FromSeconds(3))) Interlocked.Exchange(ref timedOut, 1);
            return Workload.Mix(seed, rounds);
        }
        if (work.Run(GatedMix) != checksum) throw new InvalidOperationException("Inconsistent gated checksum.");
        return arrivals.IsSet && timedOut == 0;
    }
}
