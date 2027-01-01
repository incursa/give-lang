// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Targets;

/// <summary>Specialization for a two-input decision with a checked alternate arm.
/// The host owns the read and retains failures until drain. Poll observes an input
/// snapshot. It never issues an IO request or waits for an unselected argument.</summary>
internal sealed record ChoiceKernel(EmitResult Program, int Threshold, int Fast, int Initial)
{
    internal static ChoiceKernel Compile(string text)
    {
        var tree = SyntaxTree.ParseText(text);
        var e = new Compilation(tree).Emit();
        if (!e.Success) throw new InvalidDataException(tree.SourceText.Format(e.Diagnostics[0]));
        var flow = e.Graph!;
        Verifier.Verify(flow);
        // Require the complete graph shape, including guard polarity and every wait.
        // A similar looking serial function or an extra effect cannot use this ABI.
        if (flow.Nodes is [var number, var read, var limit, var test, var yes, var no, var pick] &&
            flow.Outputs.Count == 1 && flow.Outputs.GetValueOrDefault("result") == pick.Id &&
            number.Op == "const" && read.Op == "read" && limit.Op == "const" &&
            test.Op == "less" && test.Inputs.SequenceEqual([number.Id, limit.Id]) &&
            yes.Op == "const" && yes.Guards.SequenceEqual([new Guard(test.Id, true)]) &&
            no.Op == "check" && no.Guards.SequenceEqual([new Guard(test.Id, false)]) &&
            no.Inputs[0] == read.Id && pick.Op == "select" &&
            pick.Inputs.SequenceEqual([test.Id, yes.Id, no.Id]) &&
            flow.Nodes.All(n => n.Order.Length == 0 && n.Success.Length == 0 &&
                (n == yes || n == no || n.Guards.Length == 0)))
            return new(e, limit.Value!.Value, yes.Value!.Value, number.Value!.Value);
        throw new InvalidDataException("Expected a literal and a read, a signed comparison, a literal fast result and a checked alternate with no other effects or waits.");
    }

    // Three i32 arguments: number, state (0 pending, 1 ready, 2 failed), payload.
    // High 32 bits of the result: 0 waiting, 1 available, 2 blocked, 3 validation failure.
    // Only an available result carries a signed i32 bit pattern in the low 32 bits.
    private const long Ready = 1L << 32;
    private const long Blocked = 2L << 32;
    private const long Failed = 3L << 32;
    private long Immediate => Ready | unchecked((uint)Fast);

    internal string Ir() => $$"""
        define i64 @poll(i32 %number, i32 %state, i32 %payload) {
        entry:
          %small = icmp slt i32 %number, {{Threshold}}
          br i1 %small, label %fast, label %slow
        fast:
          ret i64 {{Immediate}}
        slow:
          switch i32 %state, label %blocked [ i32 0, label %pending
                                             i32 1, label %check ]
        pending:
          ret i64 0
        blocked:
          ret i64 {{Blocked}}
        check:
          %zero = icmp eq i32 %payload, 0
          %bits = zext i32 %payload to i64
          %value = or i64 %bits, {{Ready}}
          %result = select i1 %zero, i64 {{Failed}}, i64 %value
          ret i64 %result
        }

        """;

    internal byte[] Cil()
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Monad.Decision"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Decision");
        var type = module.DefineType("Monad.Generated.Decision", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var method = type.DefineMethod("Poll", MethodAttributes.Public | MethodAttributes.Static, typeof(long),
            [typeof(int), typeof(int), typeof(int)]);
        var il = method.GetILGenerator();
        var slow = il.DefineLabel();
        var resolved = il.DefineLabel();
        var check = il.DefineLabel();
        var valid = il.DefineLabel();
        void Return(long value) { il.Emit(OpCodes.Ldc_I8, value); il.Emit(OpCodes.Ret); }

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, Threshold);
        il.Emit(OpCodes.Bge, slow);
        Return(Immediate);
        il.MarkLabel(slow);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brtrue, resolved);
        Return(0);
        il.MarkLabel(resolved);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Beq, check);
        Return(Blocked);
        il.MarkLabel(check);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Brtrue, valid);
        Return(Failed);
        il.MarkLabel(valid);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Ldc_I8, Ready);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Ret);
        type.CreateType();
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();
    }

    internal void Export(string directory)
    {
        var wasm = ChoiceWasm.Emit(Threshold, Fast);
        var data = JsonSerializer.Serialize(new { wasm, threshold = Threshold, initial = Initial, fast = Fast });
        var html = File.ReadAllText("Experiments/Targets/choice.html").Replace("/*DECISION*/", data);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "decision.dll"), Cil());
        File.WriteAllBytes(Path.Combine(directory, "decision.wasm"), wasm);
        File.WriteAllText(Path.Combine(directory, "decision.ll"), Ir());
        File.WriteAllText(Path.Combine(directory, "decision.html"), html);
        Console.WriteLine($"Wrote decision.dll, decision.wasm, decision.ll and decision.html to {directory}.");
    }
}
