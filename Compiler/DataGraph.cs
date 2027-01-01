// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Slot 0 is the source text. Other IDs are one-based and topologically ordered.
/// Inputs carry values, After requires successful settlement and Guards are signed
/// predicate IDs. Select consumes its predicate and only the chosen operand.</summary>
public sealed record DataNode(int Id, string Op, TextKind Kind, ImmutableArray<int> Inputs, TextSpan Span)
{
    public ImmutableArray<int> After { get; init; } = [];
    public ImmutableArray<int> Guards { get; init; } = [];
    public ImmutableArray<TextSpan> CallSites { get; init; } = [];
    public int? Literal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Monad.Computation.ByteConstant? Bytes { get; init; }
    public string? Resource { get; init; }
}

public sealed record DataGraph(ImmutableArray<DataNode> Nodes, int Result);
public sealed record DataAnalysis(DataGraph? Graph, ImmutableArray<Diagnostic> Diagnostics);

/// <summary>Only named, pure language functions. Operators and resource reads have special syntax.</summary>
public static class DataCatalog
{
    public static ImmutableArray<TextOp> Operations { get; } =
    [
        .. TextCatalog.Operations,
        new("Count", TextKind.Lines, TextKind.Int),
        new("ByteCount", TextKind.Bytes, TextKind.Int),
        new("Length", TextKind.Text, TextKind.Int),
        new("ParseInt", TextKind.Text, TextKind.Int),
        new("FormatInt", TextKind.Int, TextKind.Text)
    ];

    public static TextOp? Find(string name) => Operations.FirstOrDefault(op => op.Name == name);
}
