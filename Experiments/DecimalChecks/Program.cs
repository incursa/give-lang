// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

string path = "examples/give/Decimal.gv";
var wire = GiveModule.Create("Decimal", SyntaxTree.ParseText(File.ReadAllText(path), path)).Write();
var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));

ScalarPlan Link(string source, GiveModule? provider = null)
{
    provider ??= module;
    var tree = SyntaxTree.ParseText(source);
    var result = provider.Link(tree).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(source + "\n" + string.Join("\n", result.Diagnostics.Select(d => provider.Format(tree, d))));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["probes"]) { LanguageProbes.Check(module); return; }
string Example(string name) => File.ReadAllText($"examples/decimal/{name}.gv");
var addition = DataCompiler.BindGive(SyntaxTree.ParseText(Example("Addition"))).Plan();
if (addition.Scalar is not { } demo) throw new Exception(string.Join("\n", addition.Diagnostics));
var chained = Link("long main(){var a=Decimal(1,0);return a.Add(a).coefficient;}");
if (!Equals(ScalarRunner.Run(chained, null), 2L)) throw new Exception("Chained operation projection");
var normalize = Link(Example("Normalize"));
var quotient = Link(Example("Quotient"));
if (args is ["demo", var input])
{
    Console.WriteLine(ScalarRunner.Run(normalize, input));
    return;
}
if (args is not ([] or ["--vectors", _])) throw new ArgumentException("Expected demo INPUT, probes or --vectors FILE");
using var vectors = args.Length == 2 ? new StreamWriter(args[1], false, new UTF8Encoding(false)) : null;
int checks = 0;
int exported = 0;
var plans = new Dictionary<string, ScalarPlan>();
void Register(string name, ScalarPlan plan)
{
    plans.Add(name, plan);
    if (vectors != null && plan.Input == "bytes" && plan.Output != "text")
        vectors.WriteLine(JsonSerializer.Serialize(new { name, plan = plan.Write() }));
}

void Test(string name, object input, object expected)
{
    var plan = plans[name];
    foreach (bool strict in new[] { true, false })
    {
        object actual;
        try { actual = strict ? ScalarRunner.RunChecked(plan, input) : ScalarRunner.Run(plan, input); }
        catch (Exception ex) when (ex is ContractException or OverflowException or DivideByZeroException or ArgumentOutOfRangeException)
        {
            actual = ex.GetType();
        }
        if (!(actual is byte[] x && expected is byte[] y ? x.SequenceEqual(y) : actual.Equals(expected)))
        {
            static string Show(object o) => o is byte[] bytes ? Convert.ToHexString(bytes) : o.ToString()!;
            throw new Exception($"{name} strict={strict} input {Show(input)}: wanted {Show(expected)}, got {Show(actual)}");
        }
        checks++;
    }
    if (vectors == null || input is not byte[] raw || plan.Output == "text") return;
    string reference = expected switch
    {
        byte[] bytes => Convert.ToBase64String(bytes),
        Type t when t == typeof(ContractException) => "error:4",
        Type t when t == typeof(OverflowException) => "error:1",
        Type t when t == typeof(DivideByZeroException) => "error:2",
        Type t when t == typeof(ArgumentOutOfRangeException) => "error:3",
        _ => expected.ToString()!
    };
    vectors.WriteLine(JsonSerializer.Serialize(new { name, raw, reference }));
    exported++;
}

string binary = File.ReadAllText("Experiments/DecimalChecks/Binary.gv");
foreach (var (name, code) in new Dictionary<string, string>
{
    ["mul"] = "a.MultiplyTo(b, scale)", ["div"] = "a.DivideTo(b, scale)",
    ["sub"] = "a.Subtract(b)", ["add"] = "a.Add(b)", ["rescale"] = "a.Rescale(scale)",
    ["same"] = "AddSameScale(a,b)", ["negate"] = "a.Negate()"
})
{
    var source = binary.Replace("a.MultiplyTo(b, scale)", code);
    Register(name, Link(source));
    Register(name + "Scale", Link(source.Replace("answer.coefficient", "answer.scale")));
}
Register("compare", Link(binary.Replace("a.MultiplyTo(b, scale)", "a.Compare(b)").Replace("answer.coefficient", "answer")));
Register("divError", Link(binary.Replace("a.MultiplyTo(b, scale)", "a.DivideTo(b, scale)")
    .Replace("return answer.coefficient;", "var status=Attempt(answer.coefficient);return status.error;")));
Register("format", Link(binary.Replace("long main", "bytes main").Replace("var answer = a.MultiplyTo(b, scale);", "")
    .Replace("answer.coefficient", "FormatDecimalBytes(a)")));
Register("bytes", Link("bytes main(bytes x){return FormatDecimalBytes(ParseDecimalBytes(x));}"));
Register("coefficient", Link("long main(bytes x){return ParseDecimalBytes(x).coefficient;}"));
Register("scale", Link("int main(bytes x){return ParseDecimalBytes(x).scale;}"));
Register("text", Link("text main(text x){return FormatDecimal(ParseDecimal(x));}"));
Register("normalize", normalize);
Register("quotient", quotient);
Register("demo", demo);
var sameSource = Example("Addition").Replace("price.Add(tax)", "Add(price, tax)");
var samePlan = DataCompiler.BindGive(SyntaxTree.ParseText(sameSource)).Plan();
Providers.ComparePlans(demo, samePlan.Scalar ?? throw new Exception("Free call failed"), "Additive interface");
Register("triple", Link(Example("Triple")));
Register("raw", Link("""
    record Raw { int extra; int scale; long coefficient; }
    int main(int n) {
        var v = Raw(1/0, n, 123);
        if (v is DecimalLayout) { return v.Compare(Decimal(123, 2)); }
        else { return 99; }
    }
    """));
Register("direct", Link("long main(int n){return Decimal(1,n).coefficient;}"));
Register("claimed", Link("""
    record Price implements AdditiveDecimal {int scale; long coefficient;}
    long main(int n){
        var price = Price(n, 100);
        var sum = price.Add(Decimal(1,2));
        return sum.coefficient;
    }
    """));
Register("cents", Link(File.ReadAllText("examples/give/RoundCents.gv")));

var alternate = Providers.Alternate(path, wire);
var wrong = Link(Example("Normalize"), Providers.Alternate(path, wire, incorrectTie: true));
foreach (bool strict in new[] { true, false })
{
    object observed = strict ? ScalarRunner.RunChecked(wrong, "1.345") : ScalarRunner.Run(wrong, "1.345");
    if (!observed.Equals("1.35")) throw new Exception("Expected the negative control to violate ties-to-even");
    checks++;
}
Console.WriteLine("Negative control: same contract metadata admitted 1.35 instead of 1.34 at 1.345");
string member = binary.Replace("a.MultiplyTo(b, scale)", "a.Rescale(scale)");
string direct = member.Replace("a.Rescale(scale)", "Rescale(a, scale)");
Register("halves", Link(member, alternate));
Providers.ComparePlans(plans["rescale"], Link(direct), "Complement");
Providers.ComparePlans(plans["halves"], Link(direct, alternate), "Halves");
if (plans["rescale"].Write() == plans["halves"].Write()) throw new Exception("Alternate implementation missing");
string rounding = binary.Replace("a.MultiplyTo(b, scale)", "RoundEven(a.coefficient,b.coefficient)")
    .Replace("answer.coefficient", "answer");
Register("halfRound", Link(rounding, alternate));
Register("complementRound", Link(rounding));

static BigInteger Power(int n) => BigInteger.Pow(10, n);
static BigInteger Even(BigInteger a, BigInteger b)
{
    var q = BigInteger.DivRem(a, b, out var r);
    int order = (BigInteger.Abs(r) * 2).CompareTo(BigInteger.Abs(b));
    return order > 0 || order == 0 && !q.IsEven ? q + a.Sign * b.Sign : q;
}

static object Fit(BigInteger n) => n < long.MinValue || n > long.MaxValue ? typeof(OverflowException) : (long)n;
static string Format(long n, int scale)
{
    string digits = BigInteger.Abs(n).ToString().PadLeft(scale + 1, '0');
    return (n < 0 ? "-" : "") + (scale == 0 ? digits : digits.Insert(digits.Length - scale, "."));
}
static byte[] Input(long x, int a, long y, int b, int target)
{
    var raw = new byte[19];
    raw[0]=(byte)a;
    raw[1]=(byte)b;
    raw[2]=(byte)target;
    BinaryPrimitives.WriteInt64BigEndian(raw.AsSpan(3), x);
    BinaryPrimitives.WriteInt64BigEndian(raw.AsSpan(11), y);
    return raw;
}

void Arithmetic(long x, int a, long y, int b, int target)
{
    var raw = Input(x, a, y, b, target);
    int scale = Math.Max(a, b);
    BigInteger left = x * Power(scale-a), right = y * Power(scale-b);
    void Result(string name, object expected, int resultScale)
    {
        Test(name, raw, expected);
        Test(name+"Scale", raw, expected is Type ? expected : (long)resultScale);
    }
    Result("add", Fit(left + right), scale);
    Result("sub", Fit(left - right), scale);
    Result("mul", Fit(Even((BigInteger)x * y * Power(target), Power(a+b))), target);
    object div = y == 0 ? typeof(DivideByZeroException) : Fit(Even(left * Power(target), right));
    Result("div", div, target);
    Test("divError", raw, (long)(y == 0 ? 2 : div is Type ? 1 : 0));
    var rescaled = Fit(Even(x * Power(target), Power(a)));
    Result("rescale", rescaled, target);
    Test("halves", raw, rescaled);
    object rounded = y > 0 ? Fit(Even(x, y)) : typeof(ContractException);
    Test("halfRound", raw, rounded);
    Test("complementRound", raw, rounded);
    Result("same", a == b ? Fit(left + right) : typeof(ContractException), a);
    Result("negate", Fit(-(BigInteger)x), a);
    Test("compare", raw, (long)left.CompareTo(right));

    string normalized = Format(x, a);
    byte[] digits = Encoding.ASCII.GetBytes(normalized);
    Test("format", raw, digits);
    Test("bytes", digits, digits);
    Test("coefficient", digits, x);
    Test("scale", digits, a);
    Test("text", normalized, normalized);
}

foreach (int scale in new[] {int.MinValue, -1, 19, int.MaxValue})
{
    Test("raw", scale, 99);
    Test("direct", scale, typeof(ContractException));
    Test("claimed", scale, typeof(ContractException));
}
Test("raw", 2, 0);
Test("raw", 3, -1);
Test("raw", 1, 1);
Test("claimed", 1, 1001L);
Test("claimed", 2, 101L);
Test("triple", "1.345", "4.04");
Test("triple", "-1.355", "-4.06");
Test("triple", "9223372036854775807", typeof(OverflowException));

foreach (var bad in new[] {"", "+", "-", ".", "-.", ".5", "-.1", "1.", "1..0", "1.2.3", "++1",
    "-+1", "1-2", "1+2", " 1", "1 ", "1e2", "1,20", "1_000", "1/2", "1\0", "1\r\n", "１２", "−1",
    "0.0000000000000000000", "-0.0000000000000000001"})
{
    Test("text", bad, typeof(ContractException));
    foreach (string name in new[] {"bytes", "scale", "coefficient"})
        Test(name, Encoding.UTF8.GetBytes(bad), typeof(ContractException));
}
foreach (string bad in new[] {"9223372036854775808", "-9223372036854775809", "10000000000000000000",
    "+9.223372036854775808", "-9.223372036854775809"})
{
    Test("text", bad, typeof(OverflowException));
    Test("bytes", Encoding.UTF8.GetBytes(bad), typeof(OverflowException));
    Test("scale", Encoding.UTF8.GetBytes(bad), typeof(OverflowException));
    Test("coefficient", Encoding.UTF8.GetBytes(bad), typeof(OverflowException));
}
Test("bytes", new byte[]{0xff}, typeof(ContractException));
Test("bytes", new byte[]{0}, typeof(ContractException));
Test("bytes", Encoding.ASCII.GetBytes(new string('0', 65536)), "0"u8.ToArray());
Test("bytes", Encoding.ASCII.GetBytes(new string('0', 65537)), typeof(ArgumentOutOfRangeException));
Test("text", "-0.000", "0.000");
Test("text", "+000001.2300", "1.2300");
Test("text", "-000009.223372036854775808", "-9.223372036854775808");

foreach (string operation in new[] {"mul", "div", "rescale"})
{
    var invalid = Input(1, 0, 0, 0, 19);
    Test(operation, invalid, typeof(ContractException));
    Test(operation + "Scale", invalid, typeof(ContractException));
}
foreach (string operation in new[] {"mul", "div", "add", "sub", "same", "compare"})
{
    Test(operation, Input(1, 19, 1, 0, 0), typeof(ContractException));
    Test(operation, Input(1, 0, 1, 255, 0), typeof(ContractException));
}
Test("divError", Input(1, 0, 0, 0, 19), 4L);
Test("same", Input(long.MaxValue, 1, 1, 2, 0), typeof(ContractException));
Test("demo", 125L, 150L);
Test("demo", long.MaxValue, typeof(OverflowException));
Test("normalize", "-001.355", "-1.36");
Test("normalize", "+1.345", "1.34");
Test("quotient", 100L, "0.33");
Test("quotient", -101L, "-0.34");
for (long n = -1025; n <= 1025; n++)
    Test("cents", n, (long)Even(n, 10));

Arithmetic(922337203685477581, 0, -3, 1, 1);
Arithmetic(-922337203685477581, 0, 2, 1, 1);
Arithmetic(1, 0, 0, 0, 2);
Arithmetic(0, 0, 0, 0, 2);
Arithmetic(long.MinValue, 18, -1, 0, 0);
Arithmetic(long.MinValue, 0, 1, 0, 0);
Arithmetic(long.MaxValue, 18, long.MaxValue, 18, 0);
Arithmetic(long.MinValue, 18, long.MinValue, 18, 0);
Arithmetic(long.MinValue, 0, long.MinValue, 18, 18);
Arithmetic(1, 0, long.MinValue, 18, 18);
foreach (long n in new long[] { -251,-250,-249,-151,-150,-149,-51,-50,-49,49,50,51,149,150,151,249,250,251 })
{
    Arithmetic(n, 2, 1, 0, 0);
    Arithmetic(n, 1, 10, 0, 0);
    Arithmetic(n, 0, 100, 0, 0);
    Arithmetic(n, 2, -1, 0, 0);
}

long[] edges = [long.MinValue, long.MinValue+1, -1000000000000000000, -10, -1, 0, 1, 3,
    10, 999999999, 1000000000000000000, long.MaxValue-1, long.MaxValue];
foreach (long x in edges)
foreach (long y in edges)
{
    Arithmetic(x, 0, y, 0, 0);
    Arithmetic(x, 18, y, 18, 18);
    Arithmetic(x, 18, y, 0, 0);
    Arithmetic(x, 0, y, 18, 18);
}

var random = new Random(20261213);
long Operand()
{
    Span<byte> bytes = stackalloc byte[8];
    random.NextBytes(bytes);
    return BinaryPrimitives.ReadInt64LittleEndian(bytes) >> random.Next(0,64);
}
for (int i = 0; i < 1000; i++)
    Arithmetic(Operand(), random.Next(19), Operand(), random.Next(19), random.Next(19));
Console.WriteLine($"PASS {checks} .NET checks, {plans.Count} plans, {exported} exported vectors");
