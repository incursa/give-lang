// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var id = 0;
static long At(int year, int month, int day) => new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).UtcTicks;
void Emit(string route, object[] args, Func<object> evaluate)
{
    var request = new { id = (++id).ToString(), entry = "Schedule." + route, args };
    object? value = null;
    string? failure = null;
    try { value = evaluate(); }
    catch (ArgumentOutOfRangeException) { failure = "Contract"; }
    Console.WriteLine(JsonSerializer.Serialize(new { request, value, failure }));
}

void Apply(long start, params int[] units)
{
    object[] args = [start.ToString(), .. units.Select(x => x.ToString())];
    Emit("Apply", args, () => Oracle.Apply(start, units).ToString());
}

static long Shift(long start, int months) => Oracle.Apply(start, [0, months, 0, 0, 0, 0, 0]);
void Window(long start, int months)
{
    Emit("Window", [start.ToString(), months.ToString()], () =>
    {
        var first = Shift(start, months);
        return new { type = "Dates", fields = new
        {
            first = first.ToString(), repeated = Shift(first, months).ToString(),
            combined = Shift(start, months * 2).ToString()
        }};
    });
}

long leap = At(2020, 2, 29);
long max = DateTimeOffset.MaxValue.UtcTicks;
string Built() => Oracle.Apply(leap, [1024, 0, 0, 0, 0, 0, 0]).ToString();
Emit("Built", [], () => Built());
foreach (var start in new[] { -1L, 0, leap, max, max + 1, long.MinValue, long.MaxValue })
{
    foreach (bool active in new[] { true, false })
        Emit("Choose", [active, start.ToString(), "1024"], () => active ? Shift(start, 1024).ToString() : Built());
    Apply(start, 0, 0, 0, 0, 0, 0, 0);
}

// Each month end in a Gregorian cycle. Preserve the final 100 ns before midnight.
for (int year = 1600; year < 2000; year++)
{
    for (int month = 1; month <= 12; month++)
        Window(At(year, month, DateTime.DaysInMonth(year, month)) + TimeSpan.TicksPerDay - 1,
            month % 2 == 0 ? -1024 : 1024);
    Apply(At(year, 2, DateTime.DaysInMonth(year, 2)), 1024, -1024, 0, 0, 0, 0, 0);
}

foreach (var start in new[] { 0L, 9999L, leap + 17, max - 1, max })
{
    foreach (var months in new[] { -2048, -1024, -1, 0, 1, 512, 1024, 1536 })
        Window(start, months);
    for (int i = 0; i < 7; i++)
    foreach (int n in new[] { int.MinValue, -1025, -1024, -1023, -513, -1, 1, 512, 1023, 1024, 1025, int.MaxValue })
    {
        var units = new int[7];
        units[i] = n;
        Apply(start, units);
    }
}
// Combined moves would be in range, but the first operation is invalid.
Apply(0, -1024, 12288, 0, 0, 0, 0, 0);
Apply(max, 0, 0, 1024, -7168, 0, 0, 0);
Apply(TimeSpan.TicksPerSecond / 2, 0, 0, 0, 0, 0, 0, -1);
for (int i = 0; i < 1024; i++)
    Apply(leap + i, i - 512, 511 - i, -i, i, i - 1024, i + 1, -i - 1);
