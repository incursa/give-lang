// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Apps;

internal static class WasmTests
{
    internal static void Test()
    {
        static Node Constant(int i) => new($"main/n{i}", "main", $"/functions/0/body/{i}",
            "const", [], i, null, [], [], []);
        static Flow App(params Node[] nodes) => new(1, nodes, new() { ["result"] = "main/n0" });

        static void Reject(Flow graph, params string[] details)
        {
            try
            {
                Wasm.Emit(graph);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                if (error.Message.Contains("Wasm") && details.All(error.Message.Contains)) return;
                throw;
            }
            throw new InvalidDataException("Wasm app accepted an invalid graph.");
        }

        var first = Constant(0);
        var second = Constant(1) with { Op = "copy", Inputs = [first.Id], Value = null };
        Reject(App(), "1", "256");
        Reject(App(Enumerable.Range(0, 257).Select(Constant).ToArray()), "256");
        Reject(App(first) with { Version = 2 }, "version");
        Reject(App(first with { Value = null }), first.Id, "integer");
        Reject(App(first, first), "duplicates", first.Id);
        Reject(App(first, second with { Inputs = ["main/missing"] }), second.Id, "main/missing");
        Reject(App(first, second with { Op = "add" }), second.Id, "add", "length 2");
        Reject(App(first, second with { Op = "float" }), second.Id, "float");
        // Even an unreachable node must have a Wasm implementation.
        Reject(App(first, second with { Op = "opaque", Resource = "*" }), second.Id, "opaque");
        var full = App(Enumerable.Range(0, 256).Select(Constant).ToArray());
        if (!Wasm.Emit(full).SequenceEqual(Wasm.Emit(full)))
            throw new InvalidDataException("Wasm app emission was not deterministic.");
        Console.WriteLine("PASS Wasm app graph bounds, invalid edges and unsupported operations");
    }
}
