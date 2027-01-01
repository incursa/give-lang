// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Library;
using Monad.MapExecution;

internal static class ShiftLiteralCilChecks
{
    private delegate int Kernel(long[] input, out long value);

    internal static void Run()
    {
        // A little-endian word has one shift for each octet after the first.
        Check("""
            private const long[] Rows=Append(Append(long[](),-1234567890L),55L);
            public long main(int n){return Rows[n];}
            """, 7, 0);
        Check("""
            private const int[] Rows=Append(Append(int[](),3),5);
            public int main(int n){var b=ReplaceAt(Rows,1,17);return b[n];}
            """, 3, 0);
        // The first shift is checked at run time. Sign extension uses
        // two adjacent literal counts. No count crosses the skipped arm.
        Check("public sbyte main(int n){var a=(sbyte)(-61);return if(n==-1){a}else{a<<n};}", 2, 1);
        Check("public int main(int n){return n>>>n;}", 0, 1);
    }

    private static void Check(string source, int direct, int converted)
    {
        var text = new SourceText("namespace Probe;" + source, "Shift.gv");
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(text));
        var plan = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        var method = Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;
        var ops = FixedEditCilChecks.Decode(method.GetMethodBody()!.GetILAsByteArray()!).ToArray();
        for (int i = 1; i < ops.Length; i++)
        {
            if (ops[i] != OpCodes.Shl && ops[i] != OpCodes.Shr && ops[i] != OpCodes.Shr_Un) continue;
            var count = ops[i - 1];
            if (count == OpCodes.Conv_I4) converted--;
            else if (count == OpCodes.Ldc_I4_8 || count == OpCodes.Ldc_I4_S) direct--;
            else throw new Exception($"Unexpected shift operand {count}.");
        }
        if (direct != 0 || converted != 0) throw new Exception($"Unexpected shift counts for {source}");
        var run = method.CreateDelegate<Kernel>();
        foreach (int n in new[] { int.MinValue, -2, -1, 0, 1, 2, 7, 8, 31, 32, 63, 64, int.MaxValue })
        {
            (int, long) expected;
            try { expected = (0, Convert.ToInt64(ScalarRunner.RunChecked(plan, n))); }
            catch (ArgumentOutOfRangeException) { expected = (3, 0); }
            int error = run([n], out long value);
            if ((error, value) != expected)
                throw new Exception($"{source} at {n} expected {expected}, got {(error, value)}");
        }
    }
}
