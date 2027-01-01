// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Monad.Runtime;

namespace SequenceTraceChecks;

internal static partial class Program
{
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields()
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    private readonly record struct Instruction(OpCode Code, int? Number, string? Text, MethodBase? Call);

    // Parse instruction boundaries, including the resume switch. Searching
    // for raw opcode bytes would count bytes inside operands and tokens.
    private static IEnumerable<Instruction> Decode(MethodInfo method)
    {
        var bytes = method.GetMethodBody()!.GetILAsByteArray()!;
        int Word(int i) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i));
        for (int offset = 0; offset < bytes.Length;)
        {
            short value = bytes[offset++];
            if (value == 0xfe) value = unchecked((short)(0xfe00 | bytes[offset++]));
            var code = Codes[value];
            int size = code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * Word(offset),
                _ => 4
            };
            int? number = code == OpCodes.Ldc_I4 ? Word(offset)
                : code == OpCodes.Ldc_I4_S ? (sbyte)bytes[offset]
                : value >= OpCodes.Ldc_I4_M1.Value && value <= OpCodes.Ldc_I4_8.Value
                    ? value - OpCodes.Ldc_I4_0.Value : null;
            yield return new(code, number, code == OpCodes.Ldstr ? method.Module.ResolveString(Word(offset)) : null,
                code.OperandType == OperandType.InlineMethod ? method.Module.ResolveMethod(Word(offset),
                    method.DeclaringType!.GetGenericArguments(), method.GetGenericArguments()) : null);
            offset += size;
        }
    }

    private static void Inspect(Type api, string name, string[] imports, int[] slots)
    {
        var entry = Decode(api.GetMethod(name)!).ToArray();
        var frame = api.GetNestedType($"<{name}>Sequence", BindingFlags.NonPublic)!;
        var debug = Decode(frame.GetMethod(nameof(IAsyncSequence.Advance))!).ToArray();
        var fast = Decode(frame.GetMethod(nameof(IUntracedSequence.AdvanceUntraced))!).ToArray();
        Require(entry.Where(i => i.Call?.DeclaringType == typeof(AsyncSequence)).Select(i => i.Call!.Name)
            .SequenceEqual(["get_CurrentTrace", "RunUntraced", "RunTraced"]) &&
            entry.Count(i => i.Code.FlowControl == FlowControl.Cond_Branch) == 1, $"{name} entry decision");
        Require(entry.TakeWhile(i => i.Code != OpCodes.Ret).Where(i => i.Text != null)
            .Select(i => i.Text).SequenceEqual(imports) &&
            entry.SkipWhile(i => i.Code != OpCodes.Ret).Where(i => i.Text != null)
            .Select(i => i.Text).SequenceEqual([name]), $"{name} null guards and export identity");
        Require(debug.Where(i => i.Text != null).Select(i => i.Text).SequenceEqual(imports) &&
            debug.Index().Where(p => p.Item.Text != null).Select(p => debug[p.Index - 1].Number!.Value)
                .SequenceEqual(slots), $"{name} traced names and slots");
        // Compare every integer immediate except the debug slots. This keeps
        // resume points, constants and guards distinct from trace identities.
        var other = debug.Index().Where(p => p.Item.Number != null && debug[p.Index + 1].Text == null)
            .Select(p => p.Item.Number);
        Require(fast.All(i => i.Text == null) && other.SequenceEqual(
            fast.Where(i => i.Number != null).Select(i => i.Number)), $"{name} fast metadata");
        var boundaries = fast.Where(i => i.Call?.DeclaringType == typeof(AsyncSequence)).ToArray();
        Require(boundaries.Length == slots.Length &&
            boundaries.All(i => i.Call!.Name is "InvokeOneUntraced" or "InvokeTwoUntraced") &&
            fast.All(i => i.Call?.DeclaringType != typeof(CallbackTrace)), $"{name} fast dispatch");
        foreach (var helper in boundaries.Select(i => (MethodInfo)i.Call!).Append(
            typeof(AsyncSequence).GetMethod(nameof(AsyncSequence.RunUntraced))!).Distinct())
        {
            // Check suspension state and the actual async bodies, not just
            // the thin wrappers emitted by the C# compiler.
            CheckCalls(helper);
            if (helper.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is not { } state) continue;
            Require(state.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .All(f => f.FieldType != typeof(string) && f.FieldType != typeof(CallbackTrace) &&
                    f.FieldType != typeof(AsyncSequence)), $"{helper.Name} trace state");
            var move = state.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic)!;
            CheckCalls(move);
        }
        static void CheckCalls(MethodInfo method) =>
            Require(Decode(method).All(i => i.Call?.DeclaringType != typeof(CallbackTrace) &&
                i.Call?.Name != "get_CurrentTrace"), $"{method.Name} trace check");

        Console.WriteLine($"{name} entry choices=1, Advance names/slots={slots.Length}/{slots.Length}, " +
            $"AdvanceUntraced names/slots=0/0, untraced sites={boundaries.Length}");
    }
}
