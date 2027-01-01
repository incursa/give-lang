// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;

namespace Monad.Text;

/// <summary>Both backends compile the operand graph. Values stay inside the
/// invocation's library. No handles cross from one browser invocation to another.</summary>
internal static class Emit
{
    private static void Verify(TextPlan plan)
    {
        if (plan.Steps.IsDefault || plan.Steps.Length > 256)
            throw new InvalidDataException("Invalid text plan size.");
        var slots = new List<TextKind> { TextKind.Text };
        bool Valid(int i, TextKind? kind) => i >= 0 && i < slots.Count && slots[i] == kind;
        foreach (var step in plan.Steps)
        {
            if (TextCatalog.Find(step.Op) is not { } op || !Valid(step.Left, op.Left) ||
                (step.Right is int r ? !Valid(r, op.Right) : op.Right != null))
                throw new InvalidDataException($"Invalid operands for {step.Op}.");
            slots.Add(op.Result);
        }
        if (!Valid(plan.Result, TextKind.Text))
            throw new InvalidDataException("Expected a text result.");
    }

    public static Func<string,string> Cil(TextPlan plan)
    {
        Verify(plan);
        var method = new DynamicMethod("MonadTextMain", typeof(string), [typeof(string)], typeof(Emit));
        var il = method.GetILGenerator();
        var apply = typeof(TextLibrary).GetMethod(nameof(TextLibrary.Apply))!;
        var locals = new List<LocalBuilder>();
        void Load(int slot)
        {
            if (slot == 0) il.Emit(OpCodes.Ldarg_0);
            else il.Emit(OpCodes.Ldloc, locals[slot - 1]);
        }
        foreach (var step in plan.Steps)
        {
            il.Emit(OpCodes.Ldstr, step.Op);
            Load(step.Left);
            if (step.Right is int r) Load(r);
            else il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Call, apply);
            var local = il.DeclareLocal(typeof(object));
            il.Emit(OpCodes.Stloc, local);
            locals.Add(local);
        }
        Load(plan.Result);
        il.Emit(OpCodes.Castclass, typeof(string));
        il.Emit(OpCodes.Ret);
        var run = method.CreateDelegate<Func<string,string>>();
        return input => { TextLibrary.Validate(input); return run(input); };
    }

    public static byte[] Wasm(TextPlan plan)
    {
        Verify(plan);
        const byte i32 = 0x7f;
        List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        static void Number(List<byte> bytes, int n)
        {
            while (n >= 128)
            {
                bytes.Add((byte)((n & 127) | 128));
                n >>= 7;
            }
            bytes.Add((byte)n);
        }
        void Section(byte id, List<byte> bytes)
        {
            module.Add(id);
            Number(module, bytes.Count);
            module.AddRange(bytes);
        }
        Section(1, [2, 0x60, 1, i32, 1, i32, 0x60, 2, i32, i32, 1, i32]);
        var calls = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var step in plan.Steps) calls.TryAdd(step.Op, calls.Count);
        if (calls.Count != 0)
        {
            var imports = new List<byte>();
            Number(imports, calls.Count);
            foreach (var name in calls.Keys)
            {
                imports.AddRange([3, .. "bcl"u8]);
                var ascii = Encoding.ASCII.GetBytes(name);
                Number(imports, ascii.Length);
                imports.AddRange(ascii);
                imports.Add(0); // Function import, type index 0 unary or 1 binary.
                imports.Add(TextCatalog.Find(name)!.Right == null ? (byte)0 : (byte)1);
            }
            Section(2, imports);
        }
        Section(3, [1, 0]);
        List<byte> exports = [1, 3, .. "run"u8, 0];
        Number(exports, calls.Count);
        Section(7, exports);

        // Local 0 is the input handle. Each distinct binding gets a local.
        var body = new List<byte>();
        if (plan.Steps.IsEmpty) body.Add(0);
        else
        {
            body.Add(1);
            Number(body, plan.Steps.Length);
            body.Add(i32);
        }
        void Instruction(byte opcode, int slot) { body.Add(opcode); Number(body, slot); }
        int target = 1;
        foreach (var step in plan.Steps)
        {
            Instruction(0x20, step.Left);
            if (step.Right is int right) Instruction(0x20, right);
            Instruction(0x10, calls[step.Op]);
            Instruction(0x21, target++);
        }
        Instruction(0x20, plan.Result);
        body.Add(0x0b);
        List<byte> code = [1];
        Number(code, body.Count);
        code.AddRange(body);
        Section(10, code);
        return module.ToArray();
    }
}
