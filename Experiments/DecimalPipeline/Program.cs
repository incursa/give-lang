// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string folder = "Experiments/DecimalPipeline";
const string library = "examples/give/Decimal.gv";
var wire = GiveModule.Create("Decimal", SyntaxTree.ParseText(File.ReadAllText(library), library)).Write();
var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));

ScalarPlan Link(string name, string input, string output)
{
    string path = Path.Combine(folder, name + ".gv");
    var tree = SyntaxTree.ParseText(File.ReadAllText(path), path);
    var result = module.Link(tree).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(string.Join("\n", result.Diagnostics.Select(d => module.Format(tree, d))));
    var restored = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    if (restored.Input != input || restored.Output != output)
        throw new InvalidDataException($"Unexpected {name} signature {restored.Input} -> {restored.Output}");
    if (args.Length == 0) Console.WriteLine($"{name} {input} -> {output}, {restored.Body.Steps.Length} slots");
    return restored;
}

var parse = Link("Parse", "text", "bytes");
var fee = Link("Fee", "bytes", "bytes");
var add = Link("Add", "bytes", "bytes");
var format = Link("Format", "bytes", "text");

// The entry points share the same individually compiled, independently bounded plans.
var pipeline = ScalarComposition.Create(
    [new("Money.Parse", parse), new("Money.Fee", fee), new("Money.Add", add), new("Money.Format", format)],
    [new("Api.Total", ["Money.Parse", "Money.Fee", "Money.Add", "Money.Format"]),
     new("Api.Normalize", ["Money.Parse", "Money.Format"]),
     new("Api.FromPair", ["Money.Add", "Money.Format"])]);
var restored = ScalarComposition.Read(Encoding.UTF8.GetBytes(pipeline.Write()));
if (args is ["export"])
{
    Console.WriteLine(restored.Write());
    return;
}
if (args is ["demo", var price])
{
    Console.WriteLine(CompositionRunner.Run(restored, "Api.Total", price));
    return;
}
if (args.Length != 0) throw new ArgumentException("Expected no arguments, export or demo PRICE");

int checks = 0;
void Check(string label, Func<bool, object?> run, object expected)
{
    foreach (bool strict in new[] { true, false })
    {
        object? actual;
        try { actual = run(strict); }
        catch (Exception e) when (expected is Type error && e.GetBaseException().GetType() == error)
        {
            checks++;
            continue;
        }
        if (!(actual is byte[] bytes && expected is byte[] reference
                ? bytes.SequenceEqual(reference) : Equals(actual, expected)))
        {
            static string Show(object? x) => x is byte[] raw ? Convert.ToHexString(raw) : x?.ToString() ?? "null";
            throw new InvalidOperationException($"{label}, checked={strict}: expected {Show(expected)}, got {Show(actual)}");
        }
        checks++;
    }
}

void Entry(string name, object input, object expected) =>
    Check($"{name}({input})", strict => strict ? CompositionRunner.RunChecked(restored, name, input)
        : CompositionRunner.Run(restored, name, input), expected);

void Stage(ScalarPlan plan, object input, object expected)
{
    var snapshot = (input as byte[])?.ToArray();
    Check($"{plan.Input}->{plan.Output}({input})", strict => strict ? ScalarRunner.RunChecked(plan, input)
        : ScalarRunner.Run(plan, input), expected);
    if (snapshot != null && !snapshot.SequenceEqual((byte[])input))
        throw new Exception("A stage mutated its owned input");
}

static byte[] Amount(long coefficient, int scale)
{
    byte[] wire = new byte[9];
    wire[0] = checked((byte)scale);
    BinaryPrimitives.WriteInt64BigEndian(wire.AsSpan(1), coefficient);
    return wire;
}

static string Render(long coefficient, int scale)
{
    var digits = BigInteger.Abs(coefficient).ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
    return (coefficient < 0 ? "-" : "") + (scale == 0 ? digits : digits.Insert(digits.Length - scale, "."));
}

static bool Fits(BigInteger value) => value >= long.MinValue && value <= long.MaxValue;

// Independent oracle. The fee in cents is exactly n * 75 / (10 * 10^scale).
// Round that rational once and then add at the finer of the two scales.
void Verify(long n, int scale)
{
    var input = Render(n, scale);
    var amount = Amount(n, scale);
    Stage(parse, input, amount);
    Stage(format, amount, input);
    Entry("Api.Normalize", input, input);
    BigInteger numerator = (BigInteger)n * 75;
    var denominator = BigInteger.Pow(10, scale + 1);
    var cents = BigInteger.DivRem(numerator, denominator, out var remainder);
    var comparison = (2 * BigInteger.Abs(remainder)).CompareTo(denominator);
    if (comparison > 0 || comparison == 0 && !cents.IsEven) cents += numerator.Sign;
    if (!Fits(cents))
    {
        Stage(fee, amount, typeof(OverflowException));
        Entry("Api.Total", input, typeof(OverflowException));
        return;
    }

    byte[] pair = [.. amount, .. Amount((long)cents, 2)];
    Stage(fee, amount, pair);
    int finalScale = Math.Max(scale, 2);
    var total = n * BigInteger.Pow(10, finalScale - scale) + cents * BigInteger.Pow(10, finalScale - 2);
    if (!Fits(total))
    {
        Stage(add, pair, typeof(OverflowException));
        Entry("Api.FromPair", pair, typeof(OverflowException));
        Entry("Api.Total", input, typeof(OverflowException));
        return;
    }

    var encoded = Amount((long)total, finalScale);
    string result = Render((long)total, finalScale);
    Stage(add, pair, encoded);
    Stage(format, encoded, result);
    Entry("Api.FromPair", pair, result);
    Entry("Api.Total", input, result);
}

foreach (var (input, expected) in new (string, string)[]
{
    ("+0001.345", "1.445"), ("0.20", "0.22"), ("0.60", "0.64"),
    ("-0.20", "-0.22"), ("-0.60", "-0.64"), ("0.600", "0.640"),
    ("-0", "0.00"), ("1", "1.08"), ("2", "2.15"), ("1.00", "1.08"),
    ("-0000.0000", "0.0000"), ("0.000000000000000001", "0.000000000000000001")
}) Entry("Api.Total", input, expected);

foreach (int scale in Enumerable.Range(0, 19))
foreach (long n in new long[] { long.MinValue, long.MinValue + 1, -600, -60, -20, -1, 0, 1, 20, 60, 600,
    long.MaxValue - 1, long.MaxValue })
    Verify(n, scale);

var random = new Random(34);
for (int i = 0; i < 384; i++)
    Verify(random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64), random.Next(19));

foreach (string invalid in new[] { "", ".", "1.", ".1", "--1", " 1", "1,25", "1e2", "1.0000000000000000000" })
    Entry("Api.Total", invalid, typeof(ContractException));
foreach (string outside in new[] { "9223372036854775808", "-9223372036854775809" })
    Entry("Api.Total", outside, typeof(OverflowException));

foreach (int size in Enumerable.Range(0, 21))
{
    if (size != 9)
    {
        Stage(fee, new byte[size], typeof(ContractException));
        Stage(format, new byte[size], typeof(ContractException));
    }
    if (size != 18) Stage(add, new byte[size], typeof(ContractException));
}
foreach (int invalid in new[] { 19, 255 })
{
    Stage(fee, Amount(1, invalid), typeof(ContractException));
    Stage(format, Amount(1, invalid), typeof(ContractException));
    Stage(add, (byte[])[.. Amount(1, invalid), .. Amount(1, 2)], typeof(ContractException));
}
foreach (int wrongFeeScale in new[] { 0, 1, 3, 18, 19, 255 })
    Entry("Api.FromPair", (byte[])[.. Amount(1, 2), .. Amount(1, wrongFeeScale)], typeof(ContractException));
Entry("Api.FromPair", (byte[])[.. Amount(92233720368547759, 0), .. Amount(-93, 2)], "92233720368547758.07");
Entry("Api.FromPair", (byte[])[.. Amount(-92233720368547759, 0), .. Amount(92, 2)], "-92233720368547758.08");

// The same overflow type must identify the precise failed call.
void FailureAt(string input, string part, int ordinal, Type cause)
{
    foreach (bool strict in new[] { true, false })
    {
        try
        {
            _ = strict ? CompositionRunner.RunChecked(restored, "Api.Total", input)
                : CompositionRunner.Run(restored, "Api.Total", input);
            throw new Exception($"Expected {part} to fail on {input}");
        }
        catch (CompositionException e) when (e.Entry == "Api.Total" && e.Part == part &&
            e.Ordinal == ordinal && e.GetBaseException().GetType() == cause)
        {
            checks++;
        }
    }
}
FailureAt("1.", "Money.Parse", 0, typeof(ContractException));
FailureAt("9223372036854775808", "Money.Parse", 0, typeof(OverflowException));
FailureAt("9223372036854775807", "Money.Fee", 1, typeof(OverflowException));
FailureAt("92233720368547758.07", "Money.Add", 2, typeof(OverflowException));

using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
Check("pre-cancelled", strict => strict
    ? CompositionRunner.RunChecked(restored, "Api.Total", "1", cancelled.Token)
    : CompositionRunner.Run(restored, "Api.Total", "1", cancelled.Token), typeof(OperationCanceledException));
Console.WriteLine($"PASS {checks} Decimal pipeline checks across four plans and three entries");
