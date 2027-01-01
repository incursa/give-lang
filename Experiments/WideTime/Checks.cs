// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Preview;

namespace WideTime;

internal static class Checks
{
    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Expected invalid data for {name}.");
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        int decisions = 0, original = 0;
        void Compare(bool present, int status, long elapsed, long healthy, long degraded, long unhealthy)
        {
            long limit = status switch { 2 => healthy, 1 => degraded, _ => unhealthy };
            bool expected = present && elapsed < limit;
            var policy = new CachePolicy(TimeSpan.FromTicks(healthy), TimeSpan.FromTicks(degraded),
                TimeSpan.FromTicks(unhealthy));
            var actual = policy.Current(present, status, TimeSpan.FromTicks(elapsed));
            if (actual != expected)
                throw new InvalidOperationException($"Wide mismatch: {present}, {status}, {elapsed}, {limit}.");
            decisions++;

            if (healthy > int.MaxValue || degraded > int.MaxValue || unhealthy > int.MaxValue) return;
            // Match the original HealthPilot adapter's saturation of elapsed ticks only.
            int age = (int)Math.Clamp(elapsed, int.MinValue, int.MaxValue);
            int prior = Availability.Current(present ? 1 : 0, status, age, (int)healthy, (int)degraded, (int)unhealthy);
            Require(prior == (actual ? 1 : 0), "HealthPilot differed on its supported domain.");
            original++;
        }

        long[] limits = [0, 1, int.MaxValue, 1L + int.MaxValue, 215 * TimeSpan.TicksPerSecond,
            5 * TimeSpan.TicksPerMinute, TimeSpan.TicksPerDay, (1L << 53) + 1, long.MaxValue];
        int[] statuses = [int.MinValue, -1, 0, 1, 2, 3, int.MaxValue];
        foreach (long limit in limits)
        foreach (int status in statuses)
        {
            long healthy = status == 2 ? limit : 21;
            long degraded = status == 1 ? limit : 13;
            long unhealthy = status is 1 or 2 ? 8 : limit;
            foreach (long elapsed in new[] { long.MinValue, -1, 0, limit - 1, limit, long.MaxValue }.Distinct())
                Compare(true, status, elapsed, healthy, degraded, unhealthy);
            if (limit < long.MaxValue) Compare(true, status, limit + 1, healthy, degraded, unhealthy);
            Compare(false, status, -1, healthy, degraded, unhealthy);
        }

        const int seed = 20261212;
        var rng = new Random(seed);
        for (int i = 0; i < 10_000; i++)
        {
            long upper = i % 2 == 0 ? 1L + int.MaxValue : long.MaxValue;
            long elapsed = i % 3 == 0 ? rng.NextInt64(upper) : rng.NextInt64(long.MinValue, long.MaxValue);
            Compare(i % 101 != 0, statuses[rng.Next(statuses.Length)], elapsed,
                rng.NextInt64(upper), rng.NextInt64(upper), rng.NextInt64(upper));
        }

        // Hidden inputs may be well-formed text without being valid tick strings.
        int calls = 0;
        int Counted(string age, string limit)
        {
            calls++;
            return TickAdapter.CompareTicks(age, limit);
        }
        Require(Wide.Current(0, 2, "bad", "bad", "bad", "bad", Counted) == 0 && calls == 0,
            "A miss must not compare.");
        Require(Wide.Current(1, 1, "4", "bad", "5", "bad", Counted) == 1 && calls == 1,
            "Only the selected lifetime may be compared.");
        Require(Wide.Current(1, 1, "4", "0", "5", "0", static (_, _) => 0) == 0,
            "The selected callback must control ordering.");

        foreach (var value in new[] { TimeSpan.MinValue, TimeSpan.FromTicks(-1), TimeSpan.Zero, TimeSpan.MaxValue })
            Require(value == TickAdapter.Parse(TickAdapter.Encode(value)), "Tick round trip failed.");

        string[] bad = ["", " ", "+1", "-0", "01", "-01", "1.0", "1e2", "1\n", "1\0", "\ufeff1", "١", "−1",
            "9223372036854775808", "-9223372036854775809", new string('1', 21), "\ud800", null!];
        foreach (string text in bad)
        {
            Reject(() => Wide.Current(1, 2, text, "1", "0", "0", TickAdapter.CompareTicks), "elapsed");
            Reject(() => Wide.Current(1, 2, "0", text, "0", "0", TickAdapter.CompareTicks), "limit");
        }
        Reject(() => Wide.Current(1, 2, "0", "-1", "0", "0", TickAdapter.CompareTicks), "negative lifetime");
        Reject(() => new CachePolicy(TimeSpan.Zero, TimeSpan.MinValue, TimeSpan.Zero), "invalid configuration");
        Console.WriteLine($"PASS {decisions} wide decisions, {original} HealthPilot comparisons, seed {seed}, " +
            $"{bad.Length * 2 + 2} rejections, status fallback, rollback and callback demand");
    }
}
