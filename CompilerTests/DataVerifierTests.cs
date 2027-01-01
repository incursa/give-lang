// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TextKind;

namespace Monad.Compiler;

/// <summary>Hand-built graphs and single-field mutations, independent of the binder and runtime.</summary>
public static class DataVerifierTests
{
    public static void Test()
    {
        Operations();
        ControlFlow();
        ShapeAndLimits();
    }

    private static void Reject(DataGraph graph, string expected)
    {
        try { DataVerifier.Verify(graph); }
        catch (InvalidDataException error)
        {
            if (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) return;
            throw new InvalidOperationException($"Expected a diagnostic containing '{expected}'.", error);
        }
        throw new InvalidOperationException($"Accepted an invalid data graph, expected '{expected}'.");
    }

    private static void Operations()
    {
        // One producer per kind, with source text at slot zero. The expected
        // signatures intentionally do not come from DataCatalog.
        TextKind[] kinds = [Text, Bytes, Lines, Int];
        DataGraph Graph(DataNode last) => new([
            new(1, "Utf8", Bytes, [0], default),
            new(2, "SplitLines", Lines, [0], default),
            new(3, "Const", Int, [], default) { Literal = int.MinValue },
            last
        ], 0);

        void Check(DataNode node)
        {
            DataVerifier.Verify(Graph(node));
            Reject(Graph(node with { Inputs = node.Inputs.Add(0) }), "inputs");
            if (!node.Inputs.IsEmpty)
                Reject(Graph(node with { Inputs = node.Inputs.RemoveAt(0) }), "inputs");
            foreach (var other in kinds.Where(k => k != node.Kind))
                Reject(Graph(node with { Kind = other }), "node 4");
            for (int i = 0; i < node.Inputs.Length; i++)
            {
                foreach (int slot in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, int.MaxValue })
                    if (slot != node.Inputs[i])
                        Reject(Graph(node with { Inputs = node.Inputs.SetItem(i, slot) }), $"Input {i}");
            }
            Reject(Graph(node with { Literal = node.Literal == null ? 0 : null }), "literal");
            Reject(Graph(node with { Resource = node.Resource == null ? "rate" : null }), "resource");
        }

        void Op(string name, TextKind kind, params int[] slots) =>
            Check(new(4, name, kind, [.. slots], default));

        Op("Utf8", Bytes, 0);
        Op("DecodeUtf8", Text, 1);
        Op("Hex", Text, 1);
        Op("Unhex", Bytes, 0);
        Op("Base64", Text, 1);
        Op("Unbase64", Bytes, 0);
        Op("SplitLines", Lines, 0);
        foreach (string op in new[] { "TrimLines", "NonEmpty", "Distinct", "Sort", "Reverse" })
            Op(op, Lines, 2);
        Op("JoinLines", Text, 2);
        Op("Trim", Text, 0);
        Op("Concat", Text, 0, 0);
        Op("ConcatBytes", Bytes, 1, 1);
        Op("AppendLines", Lines, 2, 2);
        Op("Count", Int, 2);
        Op("ByteCount", Int, 1);
        Op("Length", Int, 0);
        Op("ParseInt", Int, 0);
        Op("FormatInt", Text, 3);
        Check(new(4, "Const", Int, [], default) { Literal = int.MaxValue });
        var read = new DataNode(4, "ReadText", Text, [], default) { Resource = "_rate2" };
        Check(read);
        foreach (string name in new[] { "", "*", "input.rate", "x\n", "1a", "K", "if" })
            Reject(Graph(read with { Resource = name }), "resource");
        foreach (string op in new[] { "Add", "Sub", "Mul", "Div", "Mod", "Less" })
            Op(op, Int, 3, 3);
        for (int i = 0; i < kinds.Length; i++)
        {
            Op("Copy", kinds[i], i);
            Op("Select", kinds[i], 3, i, i);
        }
        foreach (string? op in new[] { null, "", "trim", "read", "WriteText", "Select " })
            Reject(Graph(new(4, op!, Text, [0], default)), "operation");
    }

    private static void ControlFlow()
    {
        var graph = new DataGraph([
            new(1, "ParseInt", Int, [0], default),
            new(2, "Const", Int, [], default) { Literal = 0, Guards = [1] },
            new(3, "ReadText", Text, [], default) { Resource = "rate", Guards = [1, 2] },
            new(4, "Trim", Text, [0], default) { Guards = [1, -2] },
            new(5, "Select", Text, [2, 3, 4], default) { Guards = [1] },
            new(6, "Trim", Text, [0], default) { Guards = [-1] },
            new(7, "Select", Text, [1, 5, 6], default),
            new(8, "Copy", Text, [7], default) { After = [1, 2, 3, 4, 5, 6, 7] }
        ], 8);
        DataVerifier.Verify(graph);
        DataGraph Change(int id, Func<DataNode, DataNode> mutate) =>
            graph with { Nodes = graph.Nodes.SetItem(id - 1, mutate(graph.Nodes[id - 1])) };

        // The chosen operand may be available from an outer scope. The
        // unchosen operand must still be structurally valid.
        DataVerifier.Verify(Change(5, n => n with { Inputs = [2, 0, 4] }));
        Reject(Change(5, n => n with { Inputs = [2, 4, 3] }), "guards");
        Reject(Change(7, n => n with { Inputs = [1, 3, 6] }), "guards");
        Reject(Change(7, n => n with { Inputs = [2, 5, 6] }), "Input 0");
        Reject(Change(6, n => n with { Inputs = [5] }), "guards");
        Reject(Change(8, n => n with { Inputs = [5] }), "guards");
        Reject(graph with { Result = 5 }, "unguarded");
        Reject(graph with { Result = 1 }, "text");

        foreach (int predicate in new[] { int.MinValue, -4, -3, -2, 0, 2, 3, 4, int.MaxValue })
            Reject(Change(3, n => n with { Guards = [predicate] }), "guard");
        Reject(Change(3, n => n with { Guards = [-1, 2] }), "guard");
        Reject(Change(8, n => n with { Guards = [7] }), "Guard 7");
        foreach (int prior in new[] { -1, 0, 8, 9, int.MaxValue })
            Reject(Change(8, n => n with { After = [prior] }), "After");
        Reject(Change(8, n => n with { After = [1, 2, 1] }), "Duplicate After");

        // Nested helpers may test the very same caller value, including its opposite.
        DataVerifier.Verify(new([
            new(1, "Length", Int, [0], default),
            new(2, "Trim", Text, [0], default) { Guards = [1, 1] },
            new(3, "Trim", Text, [0], default) { Guards = [1, -1] },
            new(4, "Select", Text, [1, 2, 3], default) { Guards = [1] },
            new(5, "Select", Text, [1, 4, 0], default)
        ], 5));
    }

    private static void ShapeAndLimits()
    {
        DataVerifier.Verify(new([], 0));
        Reject(null!, "graph");
        Reject(new(default, 0), "graph");
        Reject(new([null!], 0), "node 1");
        Reject(new([], -1), "result");
        Reject(new([], 1), "result");

        var copy = new DataNode(1, "Copy", Text, [0], default);
        foreach (int id in new[] { -1, 0, 2, int.MaxValue })
            Reject(new([copy with { Id = id }], 0), "ID");
        Reject(new([copy, copy], 0), "ID");
        Reject(new([copy with { Kind = (TextKind)99 }], 0), "kind");
        Reject(new([copy with { Inputs = default }], 0), "inputs");
        Reject(new([copy with { Guards = default }], 0), "guards");
        Reject(new([copy with { After = default }], 0), "After");
        Reject(new([copy with { CallSites = default }], 0), "CallSites");

        var full = Enumerable.Range(1, 256).Select(i => copy with { Id = i, Inputs = [i - 1] }).ToImmutableArray();
        DataVerifier.Verify(new(full, 256));
        Reject(new(full.Add(copy with { Id = 257 }), 256), "256");

        var predicate = new DataNode(1, "Length", Int, [0], default);
        var nested = copy with { Id = 2, Guards = [.. Enumerable.Repeat(1, 129)],
            CallSites = [.. Enumerable.Repeat(new TextSpan(0, 1), 128)] };
        DataVerifier.Verify(new([predicate, nested], 0));
        Reject(new([predicate, nested with { Guards = nested.Guards.Add(1) }], 0), "guards");
        Reject(new([predicate, nested with { CallSites = nested.CallSites.Add(default) }], 0), "CallSites");
    }
}
