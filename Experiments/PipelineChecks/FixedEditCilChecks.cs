// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Library;
using Monad.MapExecution;

internal static class FixedEditCilChecks
{
    private delegate int Kernel(long[] input, out long value);

    // Decode operands so a byte in a branch displacement or literal cannot
    // masquerade as a removed instruction. These fixtures have no switches.
    internal static IEnumerable<OpCode> Decode(byte[] il) => Instructions(il).Select(i => i.Op);

    internal static IEnumerable<(OpCode Op, int Operand)> Instructions(byte[] il)
    {
        var codes = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(op => (ushort)op.Value);
        for (int i = 0; i < il.Length;)
        {
            ushort tag = il[i++];
            if (tag == 0xfe) tag = (ushort)(0xfe00 | il[i++]);
            var op = codes[tag];
            yield return (op, i);
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineVar or OperandType.ShortInlineI or OperandType.ShortInlineBrTarget => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or
                    OperandType.InlineType or OperandType.InlineMethod => 4,
                OperandType.InlineI8 => 8,
                _ => throw new Exception($"Unexpected CIL operand for {op}.")
            };
        }
    }

    internal static void Run()
    {
        Check("var b=ReplaceAt(Base,1,n);return b[1];", 0, 0, 0);
        Check("var b=Append(Base,n);return b[2];", 0, 0, 0);
        Check("var b=ReplaceAt(Base,1,n);return b[0];", 0, 0, 0);
        Check("var b=ReplaceAt(Base,n,7);return b[1];", 1, 1, 4);
        Check("var b=ReplaceAt(Base,1,n);return b[n];", 1, 1, 4);
        // Facts from one branch must not escape into a sibling or past a join.
        Check("var i=if(n<0){0}else{1};var b=ReplaceAt(Base,i,7);return b[1];", 1, null, 4);
        Check("var b=ReplaceAt(Base,1,12/n);return if(n==0){33}else{b[1]};", 0, null, 0);
        Check("var b=ReplaceAt(Base,2,12/n);return b[0];", 0, null, null);
    }

    private static void Check(string body, int bounds, int? matches, int? reads)
    {
        var text = "namespace Probe;private const int[] Base=Append(Append(int[](),3),5);" +
            "public int main(int n){" + body + "}";
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(text, "Fixed.gv")));
        var plan = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        var type = Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!;
        var method = type.GetMethod("Run")!;
        var code = Decode(method.GetMethodBody()!.GetILAsByteArray()!).ToArray();
        if (code.Count(op => op == OpCodes.Bgt_Un) != bounds ||
            matches != null && code.Count(op => op == OpCodes.Bne_Un) != matches ||
            reads != null && code.Count(op => op == OpCodes.Ldind_U1) != reads ||
            reads == 0 && type.GetFields(BindingFlags.NonPublic | BindingFlags.Static).Length != 0)
            throw new Exception($"Unexpected checks or table accesses for {body}");
        var run = method.CreateDelegate<Kernel>();
        foreach (int n in new[] { int.MinValue, -1, 0, 1, 2, int.MaxValue, 1 })
        {
            (int, long) expected;
            try { expected = (0, (int)ScalarRunner.RunChecked(plan, n)); }
            catch (DivideByZeroException) { expected = (2, 0); }
            catch (ArgumentOutOfRangeException) { expected = (3, 0); }
            int error = run([n], out long value);
            if ((error, value) != expected)
                throw new Exception($"{body} at {n} expected {expected}, got {(error, value)}");
        }
    }
}
