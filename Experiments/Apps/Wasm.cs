// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Apps;

/// <summary>Emit an import-free eval(index, a, b) for the host's verified app graph.</summary>
public static class Wasm
{
    public static byte[] Emit(Flow graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (graph.Nodes is not { Length: >= 1 and <= 256 })
            throw new InvalidDataException("A Wasm app requires between 1 and 256 nodes.");
        try
        {
            Verifier.Verify(graph);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"Cannot emit Wasm app. {error.Message}", error);
        }

        // Keep one table slot per occurrence, sharing code only for identical operations.
        var labels = new Dictionary<(string Op, int? Value), int>();
        var cases = new List<Node>();
        var table = new List<byte>();
        Unsigned(table, graph.Nodes.Length);
        foreach (var node in graph.Nodes)
        {
            var key = (node.Op, node.Value);
            if (!labels.TryGetValue(key, out int depth))
            {
                depth = cases.Count;
                labels.Add(key, depth);
                cases.Add(node);
            }
            Unsigned(table, depth);
        }
        Unsigned(table, cases.Count); // Default skips every case, including for a negative index.

        List<byte> body = [0]; // No locals beyond index, a and b.
        for (int i = 0; i <= cases.Count; i++)
            body.AddRange([0x02, 0x40]); // Nested void blocks, outermost is the default.
        body.AddRange([0x20, 0, 0x0e]); // local.get index, br_table
        body.AddRange(table);
        foreach (var node in cases)
        {
            body.Add(0x0b); // Exit the block targeted by this depth.
            EmitCase(body, node);
            body.Add(0x0f); // return
        }
        body.AddRange([0x0b, 0x41, 0, 0x0b]); // Default: return zero.

        const byte i32 = 0x7f;
        List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        void Section(byte id, List<byte> payload)
        {
            module.Add(id);
            Unsigned(module, payload.Count);
            module.AddRange(payload);
        }

        Section(1, [1, 0x60, 3, i32, i32, i32, 1, i32]);
        Section(3, [1, 0]); // Function 0 uses type 0.
        Section(7, [1, 4, .. "eval"u8, 0, 0]);
        List<byte> code = [1];
        Unsigned(code, body.Count);
        code.AddRange(body);
        Section(10, code);
        return module.ToArray();
    }

    private static void EmitCase(List<byte> body, Node node)
    {
        switch (node.Op)
        {
            case "const":
                Constant(body, node.Value ?? throw new InvalidDataException($"Missing literal at '{node.Id}'."));
                return;
            case "copy" or "check" or "select" or "write" or "read":
                // Host owns selection, permission, validation and IO. It supplies the value as a.
                body.AddRange([0x20, 1]);
                return;
            case "fail":
                Constant(body, 0); // Host records the failure.
                return;
            case "div" or "mod":
                // The host reports zero divisors. Never trap while computing the numeric fallback.
                body.AddRange([0x20, 2, 0x45, 0x04, 0x40]); // if b == 0
                body.AddRange([0x41, 0, 0x0f, 0x0b]); // return 0, end

                // Negating a with wrapping subtraction also handles MIN / -1 without a trap.
                body.AddRange([0x20, 2, 0x41, 0x7f, 0x46, 0x04, 0x40]); // if b == -1
                Constant(body, 0);
                if (node.Op == "div") body.AddRange([0x20, 1, 0x6b]); // 0 - a
                body.AddRange([0x0f, 0x0b]); // return, end
                break;
        }

        body.AddRange([0x20, 1, 0x20, 2]); // local.get a, local.get b
        body.Add(node.Op switch
        {
            "add" => 0x6a,
            "sub" => 0x6b,
            "mul" => 0x6c,
            "div" => 0x6d, // i32.div_s
            "mod" => 0x6f, // i32.rem_s
            "less" => 0x48, // i32.lt_s
            _ => throw new NotSupportedException($"Unsupported Wasm app operation '{node.Op}' at '{node.Id}'.")
        });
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

    private static void Constant(List<byte> bytes, int value)
    {
        bytes.Add(0x41); // i32.const with signed LEB128 immediate
        while (true)
        {
            int chunk = value & 0x7f;
            value >>= 7;
            bool last = value == ((chunk & 0x40) == 0 ? 0 : -1);
            bytes.Add((byte)(last ? chunk : chunk | 0x80));
            if (last) return;
        }
    }
}
