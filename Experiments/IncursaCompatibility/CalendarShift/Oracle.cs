// Independent UTC calculation using .NET calendar operations and exact binary fractions.
static class Oracle
{
    public static long Apply(long ticks, int[] parts)
    {
        var instant = new DateTimeOffset(ticks, TimeSpan.Zero);
        var components = parts.Select(x => x / 1024.0).ToArray();
        var years = components[0];
        var months = components[1];
        instant = instant.AddYears((int)Math.Floor(years)).AddDays(Math.Floor(365 * (years - Math.Floor(years))));
        instant = instant.AddMonths((int)Math.Floor(months)).AddDays(Math.Floor(30 * (months - Math.Floor(months))));

        // Preserve both bounds checks, including on a negative partial step.
        void Move(double value, int subdivisions, Func<DateTimeOffset, double, DateTimeOffset> add,
                  Func<DateTimeOffset, double, DateTimeOffset> remainder)
        {
            var whole = Math.Floor(value);
            instant = add(instant, whole);
            instant = remainder(instant, Math.Floor((value - whole) * subdivisions));
        }

        Move(components[2] * 7, 24, (t, n) => t.AddDays(n), (t, n) => t.AddHours(n));
        Move(components[3], 24, (t, n) => t.AddDays(n), (t, n) => t.AddHours(n));
        Move(components[4], 60, (t, n) => t.AddHours(n), (t, n) => t.AddMinutes(n));
        Move(components[5], 60, (t, n) => t.AddMinutes(n), (t, n) => t.AddSeconds(n));
        Move(components[6], 1000, (t, n) => t.AddSeconds(n), (t, n) => t.AddMilliseconds(n));
        return instant.UtcTicks;
    }
}
