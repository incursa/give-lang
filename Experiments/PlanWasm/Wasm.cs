// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;

namespace Monad.PlanWasm;

// No start function, imports or shared memory. The scheduler calls only ready slots.
internal static class Wasm
{
    public static byte[] Emit(List<(string Name, Activity Op)> functions)
    {
        List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        if (functions.Count == 0) return module.ToArray();

        // One type for every function, (i32, i32) -> i32.
        Section(1, [1, 0x60, 2, 0x7f, 0x7f, 1, 0x7f]);
        List<byte> types = [], exports = [], code = [];
        foreach (var vector in new[] { types, exports, code }) Leb(vector, functions.Count);
        for (int index = 0; index < functions.Count; index++)
        {
            var (name, op) = functions[index];
            types.Add(0);
            byte[] label = Encoding.UTF8.GetBytes(name);
            Leb(exports, label.Length);
            exports.AddRange(label);
            exports.Add(0); // function export
            Leb(exports, index);

            List<byte> body = [0]; // no locals
            Instruction(body, op);
            body.Add(0x0b);
            Leb(code, body.Count);
            code.AddRange(body);
        }
        Section(3, types);
        Section(7, exports);
        Section(10, code);
        return module.ToArray();

        void Section(byte id, List<byte> contents)
        {
            module.Add(id);
            Leb(module, contents.Count);
            module.AddRange(contents);
        }
    }

    private static void Instruction(List<byte> body, Activity op)
    {
        if (op.Form == Form.Constant)
        {
            body.Add(0x41); // i32.const
            Leb(body, op.Literal!.Value, signed: true);
            return;
        }
        body.AddRange([0x20, 0]); // local.get left
        if (op.Name == "Copy") return;
        if (op.Name == "Div")
        {
            // Widen before division to wrap MIN / -1. A zero divisor still traps.
            body.AddRange([0xac, 0x20, 1, 0xac, 0x7f, 0xa7]);
            return;
        }
        body.AddRange([0x20, 1]); // local.get right
        body.Add(op.Name switch
        {
            "Add" => 0x6a, "Sub" => 0x6b, "Mul" => 0x6c, "Mod" => 0x6f, "Less" => 0x48,
            _ => throw new InvalidDataException($"Unsupported integer operation '{op.Name}'.")
        });
    }

    // Counts and indices use unsigned LEB128. Signed literals also need the
    // top payload bit to match the sign extension of the remaining bits.
    private static void Leb(List<byte> bytes, int value, bool signed = false)
    {
        while (true)
        {
            int chunk = value & 127;
            value >>= 7;
            int stop = signed && (chunk & 64) != 0 ? -1 : 0;
            bool last = value == stop;
            bytes.Add((byte)(last ? chunk : chunk | 128));
            if (last) return;
        }
    }
}
