// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Preview;

namespace WideTime;

internal static class TickAdapter
{
    public static string Encode(TimeSpan value) => value.Ticks.ToString(CultureInfo.InvariantCulture);

    public static TimeSpan Parse(string text)
    {
        // A minus sign plus 19 decimal digits covers the entire Int64 range.
        Span<char> canonical = stackalloc char[20];
        if (text is null || text.Length is 0 or > 20 ||
            !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ticks) ||
            !ticks.TryFormat(canonical, out int count, provider: CultureInfo.InvariantCulture) ||
            !canonical[..count].SequenceEqual(text))
            throw new InvalidDataException("Expected canonical signed Int64 ticks.");
        return TimeSpan.FromTicks(ticks);
    }

    public static TimeSpan Lifetime(TimeSpan value) => value >= TimeSpan.Zero
        ? value : throw new InvalidDataException("Cache lifetimes must be nonnegative.");

    public static int CompareTicks(string elapsed, string limit) =>
        TimeSpan.Compare(Parse(elapsed), Lifetime(Parse(limit)));
}

// Validate policy settings once. Elapsed time remains signed for clock rollback.
internal sealed class CachePolicy(TimeSpan healthy, TimeSpan degraded, TimeSpan unhealthy)
{
    private readonly string healthyTicks = TickAdapter.Encode(TickAdapter.Lifetime(healthy));
    private readonly string degradedTicks = TickAdapter.Encode(TickAdapter.Lifetime(degraded));
    private readonly string unhealthyTicks = TickAdapter.Encode(TickAdapter.Lifetime(unhealthy));

    public bool Current(bool present, int status, TimeSpan elapsed) =>
        CurrentText(present, status, present ? TickAdapter.Encode(elapsed) : "0");

    internal bool CurrentText(bool present, int status, string elapsed) =>
        Wide.Current(present ? 1 : 0, status, elapsed, healthyTicks, degradedTicks, unhealthyTicks,
            TickAdapter.CompareTicks) != 0;
}
