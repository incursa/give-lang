// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string directory = "Experiments/IncursaTypes/";
var wire = GiveModule.Create("Decimal", SyntaxTree.ParseText(File.ReadAllText("examples/give/Decimal.gv"))).Write();
var library = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));

ScalarPlan Compile(string name)
{
    var tree = SyntaxTree.ParseText(File.ReadAllText(directory + name + ".gv"));
    var result = (name is "Money" or "Charge" ? library.Link(tree) : DataCompiler.BindGive(tree)).Plan();
    if (result.Scalar == null || !result.Diagnostics.IsEmpty)
        throw new Exception(name + "\n" + string.Join("\n", result.Diagnostics));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
}

if (args.Length > 1) throw new ArgumentException("Expected an optional vector file");
using var output = args.Length == 1 ? new StreamWriter(args[0]) : null;
void Write(object value) => output?.WriteLine(JsonSerializer.Serialize(value));

var period = Compile("Period");
var legacy = Compile("LegacyPairs");
var normalize = Compile("Money");
var charge = Compile("Charge");
var app = ScalarComposition.Create([new("Normalize", normalize), new("Apply", charge)],
    [new("Price", ["Normalize", "Apply"])]);
app = ScalarComposition.Read(Encoding.UTF8.GetBytes(app.Write()));
foreach (var (name, plan, ceiling) in new[] {
    ("Period",period,143), ("LegacyPairs",legacy,229), ("Money",normalize,166), ("Charge",charge,151) })
{
    if (plan.Body.Steps.Length > ceiling) throw new Exception($"{name} graph grew beyond {ceiling}");
    Write(new { name, plan = plan.Write() });
    Console.WriteLine($"{name} {plan.Version} main={plan.Body.Steps.Length} " +
        $"steps={plan.Functions.Values.Sum(p => p.Steps.Length)} " +
        $"proven={plan.Proof.Checks.Count(c => c.Proven)}/{plan.Proof.Checks.Length}");
}

int cases = 0, rejected = 0;
static PublishedRecord Row(string name, params (string Key, object Value)[] fields) =>
    new(name, fields.ToDictionary(p => p.Key, p => p.Value));

static object? Wire(PublishedRecord? record) => record == null ? null :
    new { type = record.Type, fields = record.Fields.ToDictionary(p => p.Key,
        p => p.Value is bool ? p.Value : Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)) };

void Check(string name, PublishedRecord input, PublishedRecord? expected, int error = 0)
{
    foreach (bool strict in new[] { true, false })
    {
        try
        {
            var result = (PublishedRecord)(name == "Price"
                ? strict ? CompositionRunner.RunChecked(app, name, input) : CompositionRunner.Run(app, name, input)
                : strict ? ScalarRunner.RunChecked(name == "Period" ? period : legacy, input)
                         : ScalarRunner.Run(name == "Period" ? period : legacy, input));
            if (expected == null || result.Type != expected.Type || result.Fields.Count != expected.Fields.Count ||
                expected.Fields.Any(p => !Equals(result.Fields[p.Key], p.Value)))
                throw new Exception(JsonSerializer.Serialize(new { name, input, result, expected }));
        }
        catch (Exception e) when (expected == null && (error, e.GetBaseException()) is (4, ContractException) or (1, OverflowException)) { }
    }
    Write(new { name, input = Wire(input), expected = Wire(expected), error });
    cases++;
    if (expected == null) rejected++;
}

const long max = 3155378975999999999;
void Windows(long a, long b, long c, long d, long e, long f, long tick)
{
    var q = Row("Query", ("start",a), ("end",b), ("otherStart",c), ("otherEnd",d),
        ("thirdStart",e), ("thirdEnd",f), ("tick",tick));
    bool valid = a >= 0 && b >= a && b <= max && c >= 0 && d >= c && d <= max &&
                 e >= 0 && f >= e && f <= max && tick is >= 0 and <= max;
#if INC_TYPES_REFERENCE
    static DateTimeOffset At(long value) => new(value, TimeSpan.Zero);
    try
    {
        var x = new Incursa.Period(At(a), At(b));
        var y = new Incursa.Period(At(c), At(d));
        var z = new Incursa.Period(At(e), At(f));
        bool contains = x.Contains(At(tick));
        if (!valid || contains != (a <= tick && tick < b) || x.Overlaps(y) != (a < d && c < b) ||
            x.Overlaps(z) != (a < f && e < b) || y.Overlaps(z) != (c < f && e < d) ||
            x.EndInclusive.UtcTicks != (a == b ? b : b - 1))
            throw new Exception("Incursa.Period disagrees with the reference");
    }
    catch (ArgumentException) when (!valid) { }
#endif
    foreach (var name in new[] { "Period", "LegacyPairs" })
    {
        object Flag(bool value) => name == "Period" ? value : Convert.ToInt32(value);
        Check(name, q, valid ? Row("Observation", ("contains",Flag(a <= tick && tick < b)),
            ("overlaps",Flag(a < d && c < b)), ("overlapsThird",Flag(a < f && e < b)),
            ("otherPair",Flag(c < f && e < d)), ("endInclusive",b == a ? b : b - 1)) : null, valid ? 0 : 4);
    }
}

for (int mask = 0; mask < 4096; mask++)
{
    int Get(int index) => (mask >> (2 * index)) & 3;
    Windows(Get(0), Get(1), Get(2), Get(3), Get(4), Get(5), 1);
}
Windows(0,max,0,max,max,max,max);
Windows(0,max,0,max,max,max,max+1);
Windows(-1,0,0,0,0,0,0);
Windows(0,0,0,0,max,max+1,0);

void Price(long amount, int amountScale, long rate, int rateScale, int error = 0)
{
    var input = Row("Quote", ("amount",amount), ("amountScale",amountScale), ("rate",rate), ("rateScale",rateScale));
    PublishedRecord? expected = null;
    if (error == 0)
    {
        static decimal Scaled(long n, int scale) => n / Enumerable.Repeat(10m, scale).Aggregate(1m, (x,y) => x*y);
        var money = Math.Round(Scaled(amount, amountScale), 2, MidpointRounding.ToEven);
        var ratio = Math.Truncate(Scaled(rate, rateScale) * 10000m) / 10000m;
        var product = Math.Round(money * ratio, 2, MidpointRounding.ToEven);
#if INC_TYPES_REFERENCE
        var original = new Incursa.Money(Scaled(amount, amountScale));
        var percentage = new Incursa.Percentage(Scaled(rate, rateScale));
        if (original.Value != money || percentage.Value != ratio || (original * percentage).Value != product)
            throw new Exception("Incursa.Money or Incursa.Percentage disagrees with the reference");
#endif
        expected = Row("Charge", ("cents",(long)(money*100)), ("tenThousandths",(long)(ratio*10000)),
            ("chargeCents",(long)(product*100)));
    }
    Check("Price", input, expected, error);
}
foreach (int amount in new[] {-1355,-1345,-15,-5,0,5,15,1345,1355})
    foreach (int rate in new[] {-123459,-50009,-1,0,1,50009,123459})
        Price(amount,3,rate,5);
var random = new Random(371);
for (int i = 0; i < 1000; i++)
    Price(random.Next(-1000000,1000001), random.Next(19), random.Next(-10000,10001), random.Next(19));
Price(1,19,1,0,4);
Price(1,0,1,-1,4);
Price(long.MaxValue,0,1,4,1);
Price(1,2,long.MinValue,0,1);
Price(long.MaxValue,2,2,0,1);
Console.WriteLine($"PASS {cases} typed comparisons per mode including {rejected} rejected inputs");
#if INC_TYPES_REFERENCE
Console.WriteLine($"PASS 4100 periods and 1063 prices against {typeof(Incursa.Money).Assembly.FullName}");
#endif
if (output != null) Metrics.Measure(Compile, args[0] + ".metrics.json");
