// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Data;

public static class EmitTests
{
    public static void Test()
    {
        var empty = Compile(new([], 0));
        Reject(() => empty(0, null, null));

        DataGraph arithmetic = new([
            new(1, "Const", TextKind.Int, [], default) { Literal = int.MinValue },
            new(2, "Const", TextKind.Int, [], default) { Literal = -1 },
            new(3, "Add", TextKind.Int, [1, 2], default),
            new(4, "Sub", TextKind.Int, [1, 2], default),
            new(5, "Mul", TextKind.Int, [1, 2], default),
            new(6, "Div", TextKind.Int, [1, 2], default),
            new(7, "Mod", TextKind.Int, [1, 2], default),
            new(8, "Less", TextKind.Int, [1, 2], default),
            new(9, "FormatInt", TextKind.Text, [6], default)
        ], 9);
        var eval = Compile(arithmetic);
        Equal(int.MinValue, eval(1, null, null));
        Equal(-1, eval(2, null, null));
        Equal(int.MinValue, eval(3, int.MaxValue, 1));
        Equal(int.MaxValue, eval(4, int.MinValue, 1));
        Equal(-2, eval(5, int.MaxValue, 2));
        Equal(int.MinValue, eval(6, int.MinValue, -1));
        Equal(0, eval(7, int.MinValue, -1));
        Equal(-2, eval(6, -7, 3));
        Equal(-1, eval(7, -7, 3));
        Equal(1, eval(8, int.MinValue, int.MaxValue));
        Equal(0, eval(8, -1, -1));
        Equal("-2147483648", eval(9, eval(6, int.MinValue, -1), null));
        Reject(() => eval(6, 1, 0), "division by zero");
        Reject(() => eval(7, 1, 0), "division by zero");

        // The runtime owns ordering. Bytecode must still distinguish literals and operations.
        var baseline = Emit.Wasm(arithmetic);
        byte[] Replace(DataNode node) =>
            Emit.Wasm(arithmetic with { Nodes = arithmetic.Nodes.SetItem(node.Id - 1, node) });
        if (!baseline.SequenceEqual(Replace(arithmetic.Nodes[8] with { After = [3, 4] })) ||
            baseline.SequenceEqual(Replace(arithmetic.Nodes[0] with { Literal = int.MaxValue })) ||
            baseline.SequenceEqual(Replace(arithmetic.Nodes[5] with { Op = "Mod" })))
            throw new Exception("Unexpected WebAssembly dispatch specialization.");

        var mixed = Compile(new([
            new(1, "Utf8", TextKind.Bytes, [0], default),
            new(2, "Copy", TextKind.Bytes, [1], default),
            new(3, "ByteCount", TextKind.Int, [2], default),
            new(4, "Length", TextKind.Int, [0], default),
            new(5, "Less", TextKind.Int, [4, 3], default),
            new(6, "ReadText", TextKind.Text, [], default) { Resource = "rate" },
            new(7, "Select", TextKind.Text, [5, 0, 6], default),
            new(8, "Concat", TextKind.Text, [7, 0], default),
            new(9, "SplitLines", TextKind.Lines, [8], default),
            new(10, "Count", TextKind.Int, [9], default),
            new(11, "FormatInt", TextKind.Text, [10], default),
            new(12, "ParseInt", TextKind.Int, [11], default)
        ], 11));
        object bytes = mixed(1, "🐈", null);
        if (!ReferenceEquals(bytes, mixed(2, bytes, null)))
            throw new Exception("Copy lost immutable byte identity.");
        Equal(4, mixed(3, bytes, null));
        Equal(2, mixed(4, "🐈", null));
        Equal("a\nb", mixed(8, "a\n", "b"));
        Equal(2, mixed(10, mixed(9, "a\nb", null), null));
        Equal(42, mixed(12, mixed(11, 42, null), null));
        foreach (int id in new[] { int.MinValue, -1, 0, 6, 7, 13, int.MaxValue })
            Reject(() => mixed(id, null, null), "Expected a pure data node ID.");

        // Exercise multi-byte table lengths, branch depths and signed constants.
        DataGraph full = new([.. Enumerable.Range(1, 256).Select(id =>
            new DataNode(id, "Const", TextKind.Int, [], default) { Literal = id - 129 })], 0);
        var literals = Compile(full);
        foreach (var node in full.Nodes)
            Equal(node.Id - 129, literals(node.Id, null, null));
        Reject(() => literals(257, null, null));

        DataGraph[] invalid = [
            new([], 1),
            new([new(1, "Const", TextKind.Int, [], default)], 0),
            new([new(1, "Missing", TextKind.Text, [0], default)], 1),
            new([new(1, "Add", TextKind.Int, [0, 0], default)], 0),
            new([new(1, "Copy", TextKind.Text, [1], default)], 1),
            new([.. full.Nodes, new(257, "Copy", TextKind.Text, [0], default)], 257)
        ];
        foreach (var graph in invalid)
        {
            Reject(() => Emit.Cil(graph));
            Reject(() => Emit.Wasm(graph));
        }
    }

    private static Func<int, object?, object?, object> Compile(DataGraph graph)
    {
        var wasm = Emit.Wasm(graph);
        if (!wasm.AsSpan().StartsWith("\0asm\u0001\0\0\0"u8) || !wasm.AsSpan().SequenceEqual(Emit.Wasm(graph)))
            throw new Exception("Expected a deterministic WebAssembly v1 module.");
        return Emit.Cil(graph);
    }

    private static void Equal(object expected, object actual)
    {
        if (!expected.Equals(actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void Reject(Action action, string? message = null)
    {
        try { action(); }
        catch (InvalidDataException e) when (message == null || e.Message == message) { return; }
        throw new Exception("Expected data emission or dispatch to fail.");
    }
}
