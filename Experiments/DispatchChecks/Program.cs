// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

var source = File.ReadAllText("examples/decimal/Providers.gv");
using var vectors = args is [var path] ? new StreamWriter(path, false, new UTF8Encoding(false)) : null;
var plans = new Dictionary<string, ScalarPlan>();
void Register(string name, string gv)
{
    var tree = SyntaxTree.ParseText(gv);
    var result = DataCompiler.BindGive(tree).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(string.Join("\n", result.Diagnostics.Select(tree.SourceText.Format)));
    plans.Add(name, ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
    vectors?.WriteLine(JsonSerializer.Serialize(new { name, plan = plan.Write() }));
}

Register("dynamic", source);
Register("incorrect", source.Replace("if (5 < mag) { 1 } else { Narrow(q & 1) }", "1"));
Register("extreme", source.Replace("override ToCents = Halves;", "override ToCents = Bad;") +
    "long Bad(Thousandths amount){return 9223372036854775807;}");
Register("fault", source.Replace("override ToCents = Halves;", "override ToCents = Bad;") +
    "long Bad(Thousandths amount){return amount.units / 0;}");
var known = source.Replace("Choose(ByteAt(input, 0), units)", "Standard(units)");
Register("fixed", known);
Register("single", known.Replace("override ToCents = Halves;", ""));
foreach (string key in new[] { "dynamic", "fixed", "single" })
    Console.WriteLine($"{key}: {plans[key].Body.Steps.Length} main slots");

int checks = 0;
void Check(string name, byte tag, long n, int error = 0, int length = 9)
{
    byte[] raw = new byte[9];
    raw[0] = tag;
    BinaryPrimitives.WriteInt64BigEndian(raw.AsSpan(1), n);
    Array.Resize(ref raw, length);
    long expected = (long)decimal.Round(n / 10m, 0, MidpointRounding.ToEven);
    string reference = error == 0 ? expected.ToString(CultureInfo.InvariantCulture) : "error:" + error;
    vectors?.WriteLine(JsonSerializer.Serialize(new { name, raw, reference }));
    var plan = plans[name];
    foreach (bool strict in new[] { true, false })
    {
        try
        {
            object actual = strict ? ScalarRunner.RunChecked(plan, raw) : ScalarRunner.Run(plan, raw);
            if (error != 0 || !actual.Equals(expected))
                throw new Exception($"{name} {tag} {n}: got {actual}, expected {reference}");
        }
        catch (ContractException) when (error == 4) { }
        catch (DivideByZeroException) when (error == 2) { }
        checks++;
    }
}
foreach (byte tag in new byte[] { 0, 1 })
{
    for (long n = -1025; n <= 1025; n++) Check("dynamic", tag, n);
    foreach (long n in new[] { long.MinValue, long.MinValue + 3, long.MaxValue - 2, long.MaxValue })
        Check("dynamic", tag, n);
    Check("fixed", tag, 1345);
    Check("single", tag, 1345);
    Check("extreme", tag, long.MinValue, tag == 1 ? 4 : 0);
    Check("fault", tag, 1345, tag == 1 ? 2 : 0);
    Check("incorrect", tag, 1345, tag == 1 ? 4 : 0);
    Check("incorrect", tag, -1345, tag == 1 ? 4 : 0);
}
foreach (int length in new[] { 0, 1, 8, 10 }) Check("dynamic", 1, 0, 4, length);
Console.WriteLine($"PASS {checks} dispatch and override checks");
