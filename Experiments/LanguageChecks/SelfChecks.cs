// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using System.Security.Cryptography;
using System.Text;

internal static class SelfChecks
{
    const string Contract = """
        interface Quantity {
            int units;
            requires Positive;
            operation Self Combine(Self rhs) requires (rhs.units < 100) ensures (result.units < 150);
        }
        int Positive(int n) { return if (0 < n) { 1 } else { 0 }; }
        """;
    const string Provider = """
        record Price implements Quantity { int units; override Combine = Increase; }
        Price Increase(Price a, Price b){ return Price(a.units + b.units); }
        int main(int n){ var p = Price(70); return p.Combine(Price(n)).units; }
        """;

    static GiveAnalysis Bind(string source) => DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source));
    static void Reject(string source, string code)
    {
        var result = Bind(source);
        if (result.Scalar != null || !result.Diagnostics.Any(d => d.Code == code))
            throw new Exception($"Expected {code} in {source}: {string.Join(", ", result.Diagnostics)}");
    }
    static ScalarPlan Plan(GiveAnalysis result)
    {
        if (result.Scalar is not { } plan) throw new Exception(string.Join(", ", result.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    }
    static void Check(ScalarPlan plan, int n, object expected)
    {
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.RunChecked, ScalarRunner.Run })
        {
            object value;
            try { value = run(plan, n); }
            catch (Exception error) when (error.GetType().Equals(expected)) { continue; }
            if (!Equals(value, expected)) throw new Exception($"{n} returned {value} instead of {expected}");
        }
    }
    public static void Test()
    {
        var example = File.ReadAllText("examples/give/Amounts.gv");
        var units = Plan(Bind(example));
        Reject("record Self { int n; }" + example, "GV2014");
        Check(units, 100, 3350L);
        Check(units, int.MaxValue, (int.MaxValue + 25L) * 10 + 2100);
        Reject(example.Replace("price.Plus(Cents(25))", "price.Plus(Millis(0, 250))"), "MS3058");
        Reject(example.Replace("AddCents(Cents left, Cents right)", "AddCents(Cents left, Millis right)"), "GV2012");
        Reject(example + "Amount Erased(Amount a){return a.Plus(a);}", "GV2014");
        Reject(example.Replace("Plus(Self other);", "Plus(Self other) default AddCents;"), "GV2014");
        Reject(example.Replace("Plus(Self other);", "Plus(Self other) requires (self.units);"), "MS5100");
        var wire = GiveModule.Create("Units", SyntaxTree.ParseText(Contract)).Write();
        var pinned = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        var program = Plan(pinned.Link(SyntaxTree.ParseText(Provider)).Plan());
        Check(program, 0, typeof(ContractException));
        Check(program, 12, 82);
        Check(program, 80, typeof(ContractException));
        Check(program, 100, typeof(ContractException));
        GiveAnalysis Link(string consumer) => pinned.Link(SyntaxTree.ParseText(consumer)).Plan();
        var failing = Plan(Link(Provider.Replace("a.units + b.units", "1 / 0")));
        Check(failing, 100, typeof(ContractException));
        Check(failing, 1, typeof(DivideByZeroException));
        var invalid = Plan(Link(Provider.Replace("a.units + b.units", "0")));
        Check(invalid, 1, typeof(ContractException));
        Check(Plan(Link(Provider.Replace("return p.Combine(Price(n)).units;",
            "return if (n) { p.Combine(Price(n)).units } else { 7 };"))), 0, 7);
        Console.WriteLine("PASS Self across layouts, same-provider operands and result, shared pre/postconditions, module linkage");
    }
}
