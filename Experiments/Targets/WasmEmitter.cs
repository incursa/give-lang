// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Targets;

public static class WasmEmitter
{
    // The runner verifies the pure, topologically ordered i32 graph before emission.
    public static byte[] Emit(Flow graph, int inputIndex)
    {
        const byte i32 = 0x7f;
        var locals = new Dictionary<string, int>(StringComparer.Ordinal);
        List<byte> body = [1]; // One local declaration group. Parameter 0 is implicit.
        Unsigned(body, graph.Nodes.Length);
        body.Add(i32);

        void Get(int index)
        {
            body.Add(0x20); // local.get
            Unsigned(body, index);
        }

        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var node = graph.Nodes[i];
            switch (node.Op)
            {
                case "const" when i == inputIndex:
                    Get(0);
                    break;
                case "const":
                    body.Add(0x41); // i32.const
                    Signed(body, node.Value!.Value);
                    break;
                case "copy":
                    Get(locals[node.Inputs[0]]);
                    break;
                case "add":
                    Get(locals[node.Inputs[0]]);
                    Get(locals[node.Inputs[1]]);
                    body.Add(0x6a); // i32.add wraps modulo 2^32
                    break;
                default:
                    throw new InvalidDataException($"Unsupported Wasm operation '{node.Op}'.");
            }

            // Materialize once even when several consumers refer to this producer.
            locals.Add(node.Id, i + 1);
            body.Add(0x21); // local.set
            Unsigned(body, i + 1);
        }
        Get(locals[graph.Outputs["result"]]);
        body.Add(0x0b); // end

        List<byte> module = [0x00, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        void Section(byte id, List<byte> payload)
        {
            module.Add(id);
            Unsigned(module, payload.Count);
            module.AddRange(payload);
        }

        Section(1, [1, 0x60, 1, i32, 1, i32]); // type 0: (i32) -> i32
        Section(3, [1, 0]); // function 0 uses type 0
        Section(7, [1, 8, .. "evaluate"u8, 0, 0]); // export function 0
        List<byte> code = [1];
        Unsigned(code, body.Count);
        code.AddRange(body);
        Section(10, code);
        return module.ToArray();
    }

    private static void Unsigned(List<byte> bytes, int value)
    {
        while (value >= 0x80)
        {
            bytes.Add((byte)((value & 0x7f) | 0x80));
            value >>= 7;
        }
        bytes.Add((byte)value);
    }

    private static void Signed(List<byte> bytes, int value)
    {
        while (true)
        {
            int chunk = value & 0x7f;
            value >>= 7;
            // The final payload's sign bit must extend to every remaining bit.
            bool last = value == ((chunk & 0x40) == 0 ? 0 : -1);
            bytes.Add((byte)(last ? chunk : chunk | 0x80));
            if (last) return;
        }
    }
}
