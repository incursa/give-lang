// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string root = "Experiments/TypesBcl";
var path = Path.Combine(root, "Calendar.gv");
var wire = GiveModule.Create("Calendar", SyntaxTree.ParseText(File.ReadAllText(path), path)).Write();
var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));

ScalarPlan Link(string source)
{
    var tree = SyntaxTree.ParseText(source);
    var result = module.Link(tree).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(source + "\n" + string.Join("\n", result.Diagnostics.Select(d => module.Format(tree, d))));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
}

ScalarPlan Consumer(string name)
{
    var plan = Link(File.ReadAllText(Path.Combine(root, name + ".gv")));
    if (args.Length == 0)
    {
        Console.WriteLine($"{name} {plan.Body.Steps.Length} main slots");
        foreach (var (step, body) in plan.Functions)
            Console.WriteLine($"  {step} {body.Steps.Length} step slots");
    }
    return plan;
}
var calendar = Consumer("MonthOnly");
var normalize = Consumer("NormalizeMonth");
var duration = Consumer("FixedDuration");
var iso = Consumer("ParseFixed");
var years = Link("MonthOnly main(int n){return MonthOnly(23989).AddYears(n);}");
var format = Link("text main(int n){return FormatMonth(MonthOnly(n));}");
var between = Link("int main(int n){return CompareMonth(MonthOnly(n), MonthOnly(23989));}");
var instant = Link("long main(long ticks){return ApplyFixed(1, FixedDuration(ticks));}");
var plus = Link("long main(long n){return PlusDuration(FixedDuration(n),FixedDuration(1)).ticks;}");
var isoTicks = Link("long main(FixedDuration elapsed){return elapsed.ticks;}");
var chain = ScalarComposition.Create([new("Parse", iso), new("Ticks", isoTicks)],
    [new("Elapsed", ["Parse","Ticks"])]);
chain = ScalarComposition.Read(Encoding.UTF8.GetBytes(chain.Write()));

var culture = CultureInfo.InvariantCulture;
if (args is ["month",var monthText]) { Console.WriteLine(ScalarRunner.Run(normalize, monthText)); return; }
if (args is ["duration",var period]) { Console.WriteLine(CompositionRunner.Run(chain, "Elapsed", period)); return; }
if (args.Length != 0) throw new ArgumentException("Expected month TEXT, duration TEXT or no arguments");

int checks = 0;
static PublishedRecord Record(string type, params (string Key, object Value)[] fields) =>
    new(type, fields.ToDictionary(x => x.Key, x => x.Value));

static bool Matches(object actual, object expected) =>
    expected is PublishedRecord record && actual is PublishedRecord output
        ? record.Type == output.Type && record.Fields.Count == output.Fields.Count &&
          record.Fields.All(pair => output.Fields.TryGetValue(pair.Key, out var value) && Equals(value, pair.Value))
        : Equals(actual, expected);

void Check(ScalarPlan plan, object input, object expected)
{
    foreach (bool strict in new[] { true, false })
    {
        object actual;
        try { actual = strict ? ScalarRunner.RunChecked(plan, input) : ScalarRunner.Run(plan, input); }
        catch (Exception ex) when (expected is Type error && ex.GetType() == error) { checks++; continue; }
        if (!Matches(actual, expected)) throw new Exception($"Input {input}, checked={strict}, expected {expected}, got {actual}");
        checks++;
    }
}

void Month(int year, int month, int offset)
{
    var input = Record("MonthQuery", ("year", year), ("month", month), ("offset", offset));
    DateOnly value;
    try { value = new DateOnly(year, month, 1).AddMonths(offset); }
    catch (ArgumentOutOfRangeException) { Check(calendar, input, typeof(ContractException)); return; }
    var day = value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    int index = (value.Year - 1) * 12 + value.Month - 1;
    Check(calendar, input, Record("MonthInfo", ("monthNumber", index), ("year", value.Year), ("month", value.Month),
        ("days", DateTime.DaysInMonth(value.Year, value.Month)), ("startTicks", day.Ticks)));
}

// Gregorian leap rules repeat after 400 years. Exercise each month in one cycle.
for (int y = 1; y <= 400; y++)
    for (int m = 1; m <= 12; m++) Month(y, m, 0);

foreach (int year in new[] { 1, 4, 99, 100, 400, 1582, 1600, 1700, 1800, 1900, 1999, 2000, 2024, 2100, 2400, 9999 })
foreach (int month in Enumerable.Range(1, 12))
{
    foreach (int offset in new[] { -13, -1, 0, 1, 13 }) Month(year, month, offset);
    string canonical = new DateOnly(year, month, 1).ToString("yyyy-MM", culture);
    int number = (year - 1) * 12 + month - 1;
    Check(format, number, canonical);
    Check(between, number, number.CompareTo(23989));
    Check(normalize, canonical, canonical);
    Check(normalize, FormattableString.Invariant($"{year:D4}-{month}"), canonical);
    if (year < 100)
    {
        Check(normalize, FormattableString.Invariant($"{year:D2}-{month}"), canonical);
        Check(normalize, FormattableString.Invariant($"{year:D2}-{month:D2}"), canonical);
    }
}
foreach (int n in new[] {int.MinValue, -1, 0, 13, 10000, int.MaxValue})
{
    Month(n, 1, 0);
    Month(1, n, 0);
    Month(2024, 2, n);
}
foreach (int n in new[] { int.MinValue, -1, 119988, int.MaxValue })
    Check(format, n, typeof(ContractException));

foreach (int n in new[] {int.MinValue, -2000, -1999, -100, 0, 1, 7999, 8000, int.MaxValue})
{
    try
    {
        var date = new DateOnly(2000, 2, 1).AddYears(n);
        Check(years, n, Record("MonthOnly", ("monthNumber", (date.Year - 1) * 12 + date.Month - 1)));
    }
    catch (ArgumentOutOfRangeException) { Check(years, n, typeof(ContractException)); }
}

foreach (string bad in new[] {"", "-", "1-1", "000-1", "0000-01", "00-1", "99-0", "9999-13", "10000-01",
    "2024-001", "24--1", "24-1-", "-1-02", "24-+1", "20a4-01", "2024/02", "2024-02-01", "２４-2", "24-1\n", "24-1 "})
    Check(normalize, bad, typeof(ContractException));

void Fixed(long start, int weeks, int days, int hours, int minutes, int seconds, int millis)
{
    var input = Record("FixedQuery", ("start", start), ("weeks", weeks), ("days", days),
        ("hours", hours), ("minutes", minutes), ("seconds", seconds), ("milliseconds", millis));
    BigInteger delta = (7 * (BigInteger)weeks + days) * TimeSpan.TicksPerDay +
        (BigInteger)hours * TimeSpan.TicksPerHour + (BigInteger)minutes * TimeSpan.TicksPerMinute +
        (BigInteger)seconds * TimeSpan.TicksPerSecond + (BigInteger)millis * TimeSpan.TicksPerMillisecond;
    if (delta < long.MinValue || delta > long.MaxValue) { Check(duration, input, typeof(OverflowException)); return; }
    DateTimeOffset end;
    try { end = new DateTimeOffset(start, TimeSpan.Zero).AddTicks((long)delta); }
    catch (ArgumentOutOfRangeException) { Check(duration, input, typeof(ContractException)); return; }
    Check(duration, input, Record("FixedAnswer", ("elapsedTicks", (long)delta), ("endTicks", end.UtcTicks)));
}

long max = DateTime.MaxValue.Ticks;
foreach (long start in new[] { -1L, 0, 1, max / 2, max - 1, max, max + 1, long.MaxValue })
foreach (int n in new[] { -1, 0, 1 })
    Fixed(start, 0, 0, 0, 0, 0, n);
foreach (int n in new[] { int.MinValue, -10675200, -10675199, 10675199, 10675200, int.MaxValue })
    Fixed(0, 0, n, 0, 0, 0, 0);
Fixed(123, 1, -7, 1, -60, 1, -1000);
Fixed(0, int.MaxValue, 0, 0, 0, 0, 0);
Check(plus, long.MaxValue, typeof(OverflowException));
Check(plus, long.MinValue, long.MinValue + 1);
foreach (long delta in new[] {long.MinValue, -2L, -1L, 0L, max - 1, max, long.MaxValue})
    Check(instant, delta, delta >= -1 && delta < max ? delta + 1 : typeof(ContractException));

void Iso(string text, long ticks)
{
    Check(iso, text, Record("FixedDuration", ("ticks", ticks)));
    foreach (bool strict in new[] { true, false })
    {
        var result = strict ? CompositionRunner.RunChecked(chain, "Elapsed", text) : CompositionRunner.Run(chain, "Elapsed", text);
        if (!Equals(result, ticks)) throw new Exception($"Composed {text} returned {result}");
        checks++;
    }
}
Iso("P0D", 0);
Iso("P1W", TimeSpan.FromDays(7).Ticks);
Iso("PT1M", TimeSpan.FromMinutes(1).Ticks);
Iso("p1dt2h30m", new TimeSpan(1,2,30,0).Ticks);
Iso("P-1W7DT-1H60M-0.001S", -TimeSpan.TicksPerMillisecond);
Iso("PT0.5S", TimeSpan.FromMilliseconds(500).Ticks);
Iso("PT-3.05S", TimeSpan.FromMilliseconds(-3050).Ticks);
Iso("PT922337203685.477S", 9223372036854770000L);
Iso("PT-922337203685.477S", -9223372036854770000L);
Check(iso, "PT922337203685.478S", typeof(OverflowException));
Check(iso, "P10675200D", typeof(OverflowException));
Check(iso, "P10675199DT2H48M5.478S", typeof(OverflowException));
foreach (var bad in new[] { "", "P", "PT", "PT1", "1D", "P1Y", "P1M", "P1Y2M", "P1MT2M", "P1H", "P1S", "P1D2W",
    "P1DT", "P1DT1D", "P1D2D", "P1WT1M1H", "PTT1S", "P1.2D", "PT.1S", "PT1.S", "PT0.0001S", "PT1.2.3S",
    "PT1.5H", "PT1S1S", "PT1S1", "P-T1S", "P--1D", "-P1D", "P+1D", "PT-1-S", "PT1-S", "PT1S-", "P1D ", "P１D",
    "P" + new string('0', 127) + "D" })
    Check(iso, bad, typeof(ContractException));

var tryMonth = Link("MonthOnlyResult main(text s){return TryParseMonth(s);}");
var tryFixed = Link("FixedDurationResult main(text s){return TryParseFixed(s);}");
Check(tryMonth, "00-2", new PublishedResult(4, null));
Check(tryFixed, "P1M", new PublishedResult(4, null));
Check(tryFixed, "P10675200D", new PublishedResult(1, null));
foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.RunChecked, ScalarRunner.Run })
{
    if (run(tryMonth, "24-2") is not PublishedResult { Error:0, Value:PublishedRecord month } ||
        !Matches(month, Record("MonthOnly", ("monthNumber", 277)))) throw new Exception("Bad short year");
    if (run(tryFixed, "PT1M") is not PublishedResult { Error:0, Value:PublishedRecord minute } ||
        !Matches(minute, Record("FixedDuration", ("ticks", TimeSpan.TicksPerMinute)))) throw new Exception("Bad minute");
    checks += 2;
}
Iso("P" + new string('0', 126) + "D", 0);
var random = new Random(37);
for (int i = 0; i < 500; i++)
{
    Month(random.Next(1, 10000), random.Next(1, 13), random.Next(-2400, 2401));
    int w = random.Next(-100,101), d = random.Next(-500,501), h = random.Next(-48,49);
    int m = random.Next(-120,121), s = random.Next(60), ms = random.Next(1000);
    Fixed(random.NextInt64(max), w, d, h, m, s, ms);
    Iso(FormattableString.Invariant($"P{w}W{d}DT{h}H{m}M{s}.{ms:D3}S"),
        new TimeSpan(7*w + d,h,m,s,ms).Ticks);
}
Console.WriteLine($"PASS {checks} calendar and fixed-duration checks in checked and proof-guided execution");
