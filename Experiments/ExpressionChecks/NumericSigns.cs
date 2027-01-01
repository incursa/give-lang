// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class NumericSigns
{
    public static void Run()
    {
        int cases = 0;
        void Check(string type, string expr, object input, object expected, string? output = null)
        {
            string source = $$"""
                namespace Signed;
                public {{output ?? type}} main({{type}} n) {
                    var local = n;
                    return {{expr}};
                }
                record Price {
                    {{type}} cents;
                    operation {{type}} Total() { return self.cents; }
                }
                {{type}} Cost({{type}} v) { return v; }
                """;
            var text = new SourceText(source, "Signed.gv");
            var tree = SyntaxTree.ParseGiveText(text);
            var analysis = DataCompiler.AnalyzeGive(tree);
            if (tree.ToFullString() != source || analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics.Select(text.Format)));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            var package = EntryPackage.Read(new GivePackage([text]).Model.Write());
            var entry = new EntryRunner(package.Link(["Signed.main"], [])["Signed.main"],
                (_, _) => throw new Exception("Unexpected effect"));
            foreach (var run in new Func<object>[] {
                () => ScalarRunner.RunChecked(plan, input), () => ScalarRunner.Run(plan, input),
                () => entry.RunChecked([input]), () => entry.Run([input]) })
            {
                object value;
                try { value = run(); }
                catch (OverflowException) when (expected.Equals(typeof(OverflowException))) { continue; }
                if (!value.Equals(expected))
                    throw new Exception($"{type} {expr} at {input} gave {value}, expected {expected}");
            }
            cases++;
        }

        foreach (string term in new[] { "n", "(local)", "Cost(n)", "Price(n).cents", "Price(n).Total()",
            "(if (true) { n } else { 1/0 })" })
        {
            Check("int", "Cost(+" + term + ")", int.MinValue, int.MinValue);
            Check("int", "-" + term, -7, 7);
            Check("int", "-" + term, int.MinValue, typeof(OverflowException), "long");
            Check("int", "-Widen(" + term + ")", int.MinValue, 2147483648L, "long");
            Check("long", "-" + term, long.MinValue, typeof(OverflowException));
            Check("long", "-(+" + term + ")", long.MaxValue, -long.MaxValue);
        }
        Check("int", "if (n < 0) { 4 } else { -n }", int.MinValue, 4);
        Check("int", "-n / 2 + +Cost(1)", 8, -3);
        Check("int", "if (-n < +1) { -Cost(n) } else { +n }", 7, -7);
        Check("int", "-2147483648", 0, int.MinValue);
        Check("long", "-9223372036854775808", 0L, long.MinValue);
        foreach (int depth in new[] { 64, 65 }) Check("int", new string('+', depth) + "n", 7, 7);
        var folded = SyntaxTree.ParseText("const int Low = -2147483648; const int Bad = -Low; int main(){return 0;}");
        if (!DataCompiler.AnalyzeGive(folded).Diagnostics.Any(d => d.Code == "GV2015"))
            throw new Exception("A closed constant lost checked negation.");
        foreach (var (expr, code) in new[] {
            ("+false", "MS5108"), ("-(true)", "MS5108"), ("-Byte(1)", "MS5108"),
            ("+1", "MS5109"), ("-9223372036854775809", "MS5116") })
        {
            string output = expr == "+1" ? "bool" : "int";
            var invalid = SyntaxTree.ParseText($"{output} main(int n){{return {expr};}}");
            if (!DataCompiler.AnalyzeGive(invalid).Diagnostics.Any(d => d.Code == code))
                throw new Exception($"Expected {code} for {expr}");
        }
        Console.WriteLine($"PASS {cases} numeric sign cases in four paths, typed rejections and nested signs");
    }
}
