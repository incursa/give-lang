// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// A prediction has no win count. Only actual paired measurements go into
// the history. The estimator never sees the source, input bytes or results.
internal sealed record PlacementEstimate(double Cpu, double Metal, long Startup, bool Faster, string Evidence)
{
    internal static bool Nearby(int size, int measured) =>
        size <= 2L * measured && measured <= 2L * size;

    internal static PlacementEstimate? Find(int size, Dictionary<int, PlacementCache.Timing> history)
    {
        if (history.TryGetValue(size, out var exact))
            return new(exact.Cpu, exact.Metal, exact.Startup, exact.Faster, "hit");

        // Consult at most the nearest observation on each side. Do not
        // smooth away a crossover or infer another size from a prediction.
        int lower = 0, upper = int.MaxValue;
        foreach (int n in history.Keys)
        {
            if (!Nearby(size, n)) continue;
            if (n < size) lower = Math.Max(lower, n);
            else upper = Math.Min(upper, n);
        }
        if (lower == 0 && upper == int.MaxValue) return null;
        if (lower == 0 || upper == int.MaxValue)
        {
            int n = lower == 0 ? upper : lower;
            return Estimate(size, n, history[n]);
        }
        var a = Estimate(size, lower, history[lower]);
        var b = Estimate(size, upper, history[upper]);
        if (a == null || b == null || a.Faster != b.Faster) return null;
        return new(Math.Min(a.Cpu, b.Cpu), Math.Max(a.Metal, b.Metal), Math.Max(a.Startup, b.Startup),
            a.Faster, $"nearby fromBytes={lower},{upper}");
    }

    private static PlacementEstimate? Estimate(int size, int n, PlacementCache.Timing timing)
    {
        // For cost = overhead + perByte * bytes with both terms nonnegative,
        // the new cost lies between unchanged and proportional. Scheduling,
        // data distribution or a cache boundary can still violate this model.
        double ratio = (double)size / n;
        double low = Math.Min(1, ratio), high = Math.Max(1, ratio);
        double cpuFloor = timing.Cpu * low, gpuCeiling = timing.Metal * high;
        bool metal = timing.Faster && gpuCeiling < 0.90 * cpuFloor;
        bool cpu = timing.Metal * low >= 0.90 * timing.Cpu * high;
        if (!metal && !cpu) return null;
        return new(cpuFloor, gpuCeiling, timing.Startup, metal, $"nearby fromBytes={n}");
    }
}
