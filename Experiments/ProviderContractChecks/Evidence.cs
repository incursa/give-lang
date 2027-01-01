// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using Monad.Runtime;

internal static class Evidence
{
    // Walk actual instructions and resolve metadata tokens. Operand bytes
    // can coincide with call opcodes, so byte substring searches are unsafe.
    private sealed class Reader(MethodInfo method)
    {
        private readonly byte[] code = method.GetMethodBody()!.GetILAsByteArray()!;
        public int Offset { get; private set; }

        public void Take(OpCode op)
        {
            if (op.Size == 2 && code[Offset++] != 0xfe || code[Offset++] != unchecked((byte)op.Value))
                throw new InvalidOperationException($"Expected {op} in {method}.");
        }

        private int Operand()
        {
            Offset += 4;
            return BitConverter.ToInt32(code, Offset - 4);
        }

        public void Argument(OpCode operation, byte index)
        {
            Take(operation);
            if (code[Offset++] != index) throw new InvalidOperationException($"Expected argument {index}.");
        }

        public void Load(int argument)
        {
            Take(OpCodes.Ldarg);
            if (BitConverter.ToUInt16(code, Offset) != argument)
                throw new InvalidOperationException($"Expected argument {argument}.");
            Offset += 2;
        }

        public void String(string value)
        {
            Take(OpCodes.Ldstr);
            if (method.Module.ResolveString(Operand()) != value)
                throw new InvalidOperationException($"Expected string {value}.");
        }

        public void Store(FieldInfo field)
        {
            Take(OpCodes.Stfld);
            if (method.Module.ResolveField(Operand()) != field)
                throw new InvalidOperationException($"Expected assignment to {field}.");
        }

        public int Branch()
        {
            Take(OpCodes.Brtrue);
            return Operand() + Offset;
        }

        public MethodBase Target(OpCode op)
        {
            Take(op);
            return method.Module.ResolveMethod(Operand())!;
        }

        public void Call(MethodInfo expected)
        {
            if (Target(OpCodes.Call) != expected) throw new InvalidOperationException($"Expected call to {expected}");
        }

        public void Finish()
        {
            Take(OpCodes.Ret);
            if (Offset != code.Length) throw new InvalidOperationException($"Unexpected tail in {method}.");
        }
    }

    public static void Verify(MethodInfo bound, MethodInfo generated, MethodInfo original, MethodInfo? sequence = null)
    {
        var entry = new Reader(bound);
        entry.Argument(OpCodes.Ldarga_S, sequence == null ? (byte)1 : (byte)3);
        entry.Call(typeof(CancellationToken).GetProperty(nameof(CancellationToken.CanBeCanceled))!.GetMethod!);
        int cancellation = entry.Branch();
        entry.Call(typeof(ProviderObservation).GetProperty(nameof(ProviderObservation.IsEnabled))!.GetMethod!);
        int observation = entry.Branch();
        entry.Take(OpCodes.Ldarg_0);
        entry.Take(OpCodes.Ldarg_1);
        if (sequence != null)
        {
            entry.Argument(OpCodes.Ldarg_S, 2);
            entry.Argument(OpCodes.Ldarg_S, 3);
        }
        entry.Call(sequence ?? generated);
        entry.Take(OpCodes.Ret);
        if (entry.Offset != cancellation || entry.Offset != observation)
            throw new InvalidOperationException("Expected both fallback gates to reach the same delegate path.");
        entry.Take(OpCodes.Ldarg_0);
        if (sequence != null) entry.Take(OpCodes.Ldarg_1);
        entry.Take(OpCodes.Ldnull);
        if (entry.Target(OpCodes.Ldftn) != generated ||
            entry.Target(OpCodes.Newobj).DeclaringType != typeof(Func<int, CancellationToken, Task<int>>))
            throw new InvalidOperationException("Fallback must bind the same provider.");
        if (sequence == null) entry.Take(OpCodes.Ldarg_1);
        else
        {
            entry.Argument(OpCodes.Ldarg_S, 2);
            entry.Argument(OpCodes.Ldarg_S, 3);
        }
        entry.Call(original);
        entry.Finish();

        var adapter = new Reader(generated);
        adapter.Take(OpCodes.Ldarg_0);
        var compute = (MethodInfo)adapter.Target(OpCodes.Call);
        if (compute.DeclaringType != bound.DeclaringType || !compute.IsPrivate || !compute.IsStatic)
            throw new InvalidOperationException("Expected closed local method.");
        adapter.Call(typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(typeof(int)));
        adapter.Finish();

        var body = new Reader(compute);
        body.Argument(OpCodes.Ldarg_S, 0);
        body.Take(OpCodes.Ldc_I4_3);
        body.Take(OpCodes.Mul);
        body.Take(OpCodes.Ldc_I4_1);
        body.Take(OpCodes.Add);
        body.Finish();
        if (sequence != null)
        {
            VerifyPrivateEntry(sequence, bound, original);
            VerifyAdvance(original, 3);
            VerifyAdvance(sequence, 2);
            Console.WriteLine("CIL Quote: 3 -> 2 callback fields, invocation sites, completion probes and resume labels.");
            return;
        }
        Console.WriteLine("CIL direct: local multiply/add -> Task.FromResult<int>. No delegate, task check or await.");
        Console.WriteLine("CIL observed or cancelable: ldftn of same provider -> ordinary delegate export.");
    }

    // Walk every instruction from the wrapper's unobserved target through
    // admission. No other call, branch, trace capture or user code can intervene.
    private static void VerifyPrivateEntry(MethodInfo core, MethodInfo bound, MethodInfo original)
    {
        var type = core.DeclaringType!;
        var frame = type.GetNestedTypes(BindingFlags.NonPublic).Single();
        var ordinary = original.DeclaringType!.GetNestedTypes(BindingFlags.NonPublic).Single();
        if (!type.IsNestedPrivate || type.DeclaringType != bound.DeclaringType ||
            !frame.GetInterfaces().SequenceEqual([typeof(IUntracedSequence)]) ||
            frame.GetMethod(nameof(IAsyncSequence.Advance)) != null ||
            !typeof(IAsyncSequence).IsAssignableFrom(ordinary) ||
            !typeof(IUntracedSequence).IsAssignableFrom(ordinary) ||
            core.GetMethodBody()!.LocalVariables is not [{ LocalType: var state }] || state != frame)
            throw new InvalidOperationException("Unexpected entry or trace metadata.");

        var entry = new Reader(core);
        foreach (var (arg, name) in new[] { (1, "Authorize"), (2, "Publish") })
        {
            entry.Load(arg);
            entry.String(name);
            entry.Call(typeof(ArgumentNullException).GetMethod("ThrowIfNull", [typeof(object), typeof(string)])!);
        }
        foreach (var (arg, name) in new[] { (0, "Value1"), (1, "Provider0"), (2, "Provider1") })
        {
            entry.Argument(OpCodes.Ldloca_S, 0);
            entry.Load(arg);
            entry.Store(frame.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!);
        }
        entry.Take(OpCodes.Ldloc_0);
        entry.Load(3);
        entry.Call(typeof(AsyncSequence).GetMethod(nameof(AsyncSequence.RunUntraced))!.MakeGenericMethod(frame));
        entry.Finish();
        Console.WriteLine("Private Quote core: both null guards, frame setup, RunUntraced only. No trace body or decision.");
    }

    // Read only the opcodes used by this fixture. An unknown operand shape
    // fails the evidence check instead of treating payload bytes as IL.
    private static void VerifyAdvance(MethodInfo entry, int providers)
    {
        var frame = entry.DeclaringType!.GetNestedTypes(BindingFlags.NonPublic).Single();
        var method = frame.GetMethod(nameof(IUntracedSequence.AdvanceUntraced))!;
        var fields = frame.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (fields.Count(f => f.FieldType == typeof(Func<int, CancellationToken, Task<int>>)) != providers)
            throw new InvalidOperationException("Callback capture count");
        var ops = typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
            .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(op => (ushort)op.Value);
        var code = method.GetMethodBody()!.GetILAsByteArray()!;
        var events = new List<string>();
        int labels = 0;
        for (int i = 0; i < code.Length;)
        {
            int key = code[i++];
            if (key == 0xfe) key = 0xfe00 | code[i++];
            var op = ops[(ushort)key];
            if (op == OpCodes.Call || op == OpCodes.Callvirt)
                events.Add(method.Module.ResolveMethod(BitConverter.ToInt32(code, i))!.Name);
            if (op == OpCodes.Mul || op == OpCodes.Add) events.Add(op.Name!);
            if (op == OpCodes.Switch) labels = BitConverter.ToInt32(code, i);
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineI or OperandType.ShortInlineVar or OperandType.ShortInlineBrTarget => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineMethod or OperandType.InlineField or
                    OperandType.InlineType => 4,
                OperandType.InlineSwitch => 4 + 4 * labels,
                _ => throw new InvalidOperationException($"Unexpected IL {op}")
            };
        }
        string[] call = [nameof(AsyncSequence.InvokeOneUntraced), "get_IsCompletedSuccessfully", "get_Result"];
        string[] lookup = providers == 3 ? call : ["mul", "add"];
        string[] expected = [.. call, .. lookup, "ThrowIfCancellationRequested", "Div", "add", .. call];
        if (labels != providers || !events.SequenceEqual(expected))
            throw new InvalidOperationException($"Unexpected residual instructions ({labels}): {string.Join(", ", events)}");
    }
}
