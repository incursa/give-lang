// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class SmallQuotientCilChecks
{
    private delegate int Kernel(long[] input, out long value);

    internal static void Run()
    {
        const string range = "n>=0 && n<=4294967295";
        Check($"Require({range},n/1)", 1, 0);
        Check($"Require({range},n/100)", 1, 0);
        Check($"Require({range},n/2147483647)", 1, 0);
        Check($"if({range}){{n/(3+1)}}else{{n/(-1)}}", 1, 1);
        Check($"if({range}){{(n/4)+(n/400)}}else{{77}}", 2, 0);
        var first = Check("Require(n>=0,n/4)", 1, 0, narrow: true);
        // Retain slot identities but change a premise after the first proof was used.
        var changed = first.Body.Steps.Select(step => step.Activity).Select(a =>
            a is { Form: Form.Constant, Literal: 0 } ? a with { Literal = -8 } : a);
        Verify(new ScalarPlan(Plan.Create([.. changed], first.Body.Result)), "changed lower bound", 0, 1);
        // Changing just one bound invalidates the narrowing. So does
        // demanding the same quotient outside the tested arm.
        Check("Require(n>=0 && n<=4294967296,n/4)", 0, 1);
        Check("Require(n>=-1 && n<=4294967295,n/4)", 0, 1);
        Check($"if({range}){{q}}else{{q+1}}", 0, 2, prefix: "var q=n/4;");
        Check($"Require({range},n/2147483648)", 0, 1);
        Check($"Require({range},n/(n-1))", 0, 1);
        Check("Require(n==4,100/n)", 0, 1);
        Check("n/(-1)", 0, 1);
        Check("n/(-1)", 0, 1, narrow: true);
        Check("n/0", 0, 1);
        Check("Require(n!=0,n)/0", 0, 1);
        Check("n%(-1)", 0, 0);
        Check("if(n%4!=0){n%4}else{0}", 0, 0);
        // An unused fault stays dormant. A serial predecessor still fires
        // before the guarded quotient, even when the guard would reject.
        Check($"Require({range},n/12)", 1, 0, prefix: "var unused=1/0;");
        Check("Require(n>0 && n<=4294967295,n/12)", 0, 2, prefix: "var prior=1/n;", serial: true);
    }

    private static ScalarPlan Check(string expression, int small, int signed,
        bool narrow = false, string prefix = "", bool serial = false)
    {
        string type = narrow ? "int" : "long";
        string text = (serial ? "serial " : "") + $"{type} main({type} n){{{prefix}return {expression};}}";
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(text, "Quotient.gv")));
        var plan = result.Scalar ?? throw new Exception(text + string.Join(", ", result.Diagnostics));
        plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        Verify(plan, text, small, signed);
        return plan;
    }

    private static void Verify(ScalarPlan plan, string text, int small, int signed)
    {
        bool narrow = plan.Input == "int";
        var image = Cil.EmitNumeric(plan);
        var method = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;
        var ops = FixedEditCilChecks.Decode(method.GetMethodBody()!.GetILAsByteArray()!).ToArray();
        int direct = ops.Count(op => op == OpCodes.Div_Un), wide = ops.Count(op => op == OpCodes.Div);
        if (direct != small || wide != signed)
            throw new Exception($"{text} emitted {direct} small and {wide} signed quotients.");
        var run = method.CreateDelegate<Kernel>();
        long[] inputs = [long.MinValue, int.MinValue, -5, -1, 0, 1, 4, 7, 100, int.MaxValue,
            int.MaxValue + 1L, uint.MaxValue, 1L << 32, long.MaxValue];
        foreach (long n in inputs)
        {
            (int, long) expected;
            if (narrow && (int)n != n) expected = (5, 0);
            else
            {
                object arg = narrow ? (object)(int)n : n;
                try { expected = (0, Convert.ToInt64(ScalarRunner.RunChecked(plan, arg))); }
                catch (OverflowException) { expected = (1, 0); }
                catch (DivideByZeroException) { expected = (2, 0); }
                catch (ContractException) { expected = (4, 0); }
            }
            int status = run([n], out long value);
            if ((status, value) != expected)
                throw new Exception($"{text} at {n} expected {expected}, got {(status, value)}");
        }
    }
}
