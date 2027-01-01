// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// A deliberately unhelpful arithmetic body reveals which operands its caller
// demands. Never infer an operator just from a function or operation name.
internal static class OperatorChecks
{
    private const string Instance = """
        record Cents {
            int units;
            operation Cents Plus(Cents other) { return Left(self, other); }
        }
        """;
    private const string Contract = """
        interface Amount { operation Self Plus(Self other); }
        record Cents implements Amount {
            int units;
            override Plus = Left;
        }
        """;

    private static GiveAnalysis Bind(string declarations, string expression)
    {
        string source = $$"""
            {{declarations}}
            Cents Left(Cents a, Cents b) { return a; }
            serial Cents Strict(Cents a, Cents b) {
                var left = a;
                var right = b;
                return Left(left, right);
            }
            int main(int n) {
                var a = Cents(1);
                var b = Cents(n + 1);
                return {{expression}};
            }
            """;
        return DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Operands.gv")));
    }

    public static void Run()
    {
        foreach (string declaration in new[] { Instance, Contract })
        {
            var invalid = Bind(declaration, "(a + b).units");
            if (invalid.Scalar != null || !invalid.Diagnostics.Any(d => d.Code == "MS5108"))
                throw new Exception("Plus alone must not opt a type into operator syntax.");
            // A missing result in the last column means checked overflow.
            (string Expression, int AtFour, int? AtMax)[] cases = [
                ("Left(a, b).units", 1, 1),
                ("a.Plus(b).units", 1, declaration == Contract ? null : 1),
                ("b.Plus(a).units", 5, null),
                ("Strict(a, b).units", 1, null),
                ("if (n == 2147483647) { 7 } else { Strict(a, b).units }", 1, 7)
            ];
            foreach (var (expr, atFour, atMax) in cases)
            {
                var analysis = Bind(declaration, expr);
                if (!analysis.Diagnostics.IsEmpty || analysis.Scalar == null)
                    throw new Exception(expr + " " + string.Join(", ", analysis.Diagnostics));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
                foreach (int n in new[] { 4, int.MaxValue })
                foreach (bool guided in new[] { false, true })
                {
                    int? expected = n == int.MaxValue ? atMax : atFour;
                    object value;
                    try { value = guided ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n); }
                    catch (OverflowException) when (expected == null) { continue; }
                    if (!value.Equals(expected))
                        throw new Exception($"{expr} at {n} gave {value}");
                }
            }
        }
        Console.WriteLine("PASS operand demand across free, instance, Self and serial calls, guards and operator opt-in");
    }
}
