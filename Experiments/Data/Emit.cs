// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;

namespace Monad.Data;

/// <summary>Compile one pure operation per dispatch. The scheduler owns control,
/// reads, operand readiness and lifetime. Slot zero never executes.</summary>
public static class Emit
{
    private static bool RuntimeOnly(DataNode node) => node.Op is "ReadText" or "Select";

    public static Func<int, object?, object?, object> Cil(DataGraph graph)
    {
        DataVerifier.Verify(graph);
        // Close over the immutable nodes, never over a run's values or providers.
        var method = new DynamicMethod("MonadDataEval", typeof(object),
            [typeof(IReadOnlyList<DataNode>), typeof(int), typeof(object), typeof(object)], typeof(Emit));
        var il = method.GetILGenerator();
        var getNode = typeof(IReadOnlyList<DataNode>).GetProperty("Item")!.GetMethod!;
        var apply = typeof(Operations).GetMethod(nameof(Operations.Apply),
            [typeof(DataNode), typeof(object), typeof(object)])!;

        var invalid = il.DefineLabel();
        var labels = new Label[graph.Nodes.Length + 1];
        labels[0] = invalid;
        foreach (var node in graph.Nodes)
            labels[node.Id] = RuntimeOnly(node) ? invalid : il.DefineLabel();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Switch, labels);
        il.MarkLabel(invalid);
        il.Emit(OpCodes.Ldstr, "Expected a pure data node ID.");
        il.Emit(OpCodes.Newobj, typeof(InvalidDataException).GetConstructor([typeof(string)])!);
        il.Emit(OpCodes.Throw);

        foreach (var node in graph.Nodes)
        {
            if (RuntimeOnly(node)) continue;
            il.MarkLabel(labels[node.Id]);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, node.Id - 1);
            il.Emit(OpCodes.Callvirt, getNode);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Call, apply);
            il.Emit(OpCodes.Ret);
        }
        return method.CreateDelegate<Func<int, object?, object?, object>>(graph.Nodes);
    }

    /// <summary>eval(id, left, right) returns an i32. Integers pass directly,
    /// other values are invocation-local handles. Imports use the same convention.</summary>
    public static byte[] Wasm(DataGraph graph)
    {
        DataVerifier.Verify(graph);
        // Share identical instructions while retaining a dispatch entry per occurrence.
        var cases = new List<DataNode>();
        var depths = new Dictionary<(string Op, int? Literal), int>();
        foreach (var node in graph.Nodes)
            if (!RuntimeOnly(node) && depths.TryAdd((node.Op, node.Literal), cases.Count))
                cases.Add(node);

        List<byte> body = [0]; // No locals beyond id, left, right.
        for (int i = 0; i <= cases.Count; i++)
            body.AddRange([0x02, 0x40]); // block, outermost is the invalid-ID trap
        body.AddRange([0x20, 0, 0x0e]); // local.get id, br_table
        Unsigned(body, graph.Nodes.Length + 1);
        Unsigned(body, cases.Count); // source
        foreach (var node in graph.Nodes)
            Unsigned(body, RuntimeOnly(node) ? cases.Count : depths[(node.Op, node.Literal)]);
        Unsigned(body, cases.Count); // default, including negative IDs

        var imports = new List<DataNode>();
        foreach (var node in cases)
        {
            body.Add(0x0b); // end the target block
            EmitCase(body, node, imports);
            body.Add(0x0f); // return
        }
        body.AddRange([0x0b, 0x00, 0x0b]); // end outer block, unreachable, end function

        const byte i32 = 0x7f;
        List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        void Section(byte id, List<byte> payload)
        {
            module.Add(id);
            Unsigned(module, payload.Count);
            module.AddRange(payload);
        }

        // Function types 0 and 1 are unary and binary imports. Type 2 is eval.
        Section(1, [3, 0x60, 1, i32, 1, i32, 0x60, 2, i32, i32, 1, i32, 0x60, 3, i32, i32, i32, 1, i32]);
        if (imports.Count != 0)
        {
            var entries = new List<byte>();
            Unsigned(entries, imports.Count);
            foreach (var node in imports)
            {
                entries.AddRange([3, .. "bcl"u8]);
                var name = Encoding.UTF8.GetBytes(node.Op);
                Unsigned(entries, name.Length);
                entries.AddRange(name);
                entries.AddRange([0, (byte)(node.Inputs.Length - 1)]);
            }
            Section(2, entries);
        }
        Section(3, [1, 2]);
        List<byte> exports = [1, 4, .. "eval"u8, 0];
        Unsigned(exports, imports.Count);
        Section(7, exports);
        List<byte> code = [1];
        Unsigned(code, body.Count);
        code.AddRange(body);
        Section(10, code);
        return module.ToArray();
    }

    private static void EmitCase(List<byte> body, DataNode node, List<DataNode> imports)
    {
        switch (node.Op)
        {
            case "Const":
                body.Add(0x41); // i32.const
                Signed(body, node.Literal!.Value);
                return;
            case "Copy":
                body.AddRange([0x20, 1]);
                return;
            case "Div" or "Mod":
                // Widen both operands before signed division so MIN / -1 wraps to MIN.
                // Zero still traps. The host reports the language error before dispatch.
                body.AddRange([0x20, 1, 0xac, 0x20, 2, 0xac]); // i64.extend_i32_s
                body.Add(node.Op == "Div" ? (byte)0x7f : (byte)0x81); // i64.div_s / rem_s
                body.Add(0xa7); // i32.wrap_i64
                return;
            case "Add" or "Sub" or "Mul" or "Less":
                body.AddRange([0x20, 1, 0x20, 2]);
                body.Add(node.Op switch
                {
                    "Add" => 0x6a, "Sub" => 0x6b, "Mul" => 0x6c, "Less" => 0x48,
                    _ => throw new InvalidDataException("Unknown arithmetic operation.")
                });
                return;
            default:
                if (DataCatalog.Find(node.Op) is null)
                    throw new InvalidDataException($"Unsupported data operation '{node.Op}'.");
                body.AddRange([0x20, 1]);
                if (node.Inputs.Length == 2) body.AddRange([0x20, 2]);
                body.Add(0x10); // call bcl.<op>
                Unsigned(body, imports.Count);
                imports.Add(node);
                return;
        }
    }

    private static void Unsigned(List<byte> bytes, int value)
    {
        while (value >= 128)
        {
            bytes.Add((byte)((value & 127) | 128));
            value >>= 7;
        }
        bytes.Add((byte)value);
    }

    private static void Signed(List<byte> bytes, int value)
    {
        while (true)
        {
            int chunk = value & 127;
            value >>= 7;
            bool last = value == ((chunk & 64) == 0 ? 0 : -1);
            bytes.Add((byte)(last ? chunk : chunk | 128));
            if (last) return;
        }
    }
}
