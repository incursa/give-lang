// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public enum TextKind { Text, Bytes, Lines, Int, Long, Ints, Longs, Slices, Indexed, Counts, View, Record, Bool, SByte, Byte, Short, UShort, UInt, ULong, Char, Bit }

public static class LibraryTypes
{
    // The legacy text and CLR signatures are a closed ABI.
    public static ImmutableArray<TextKind> Supported { get; } =
        [TextKind.Text, TextKind.Bytes, TextKind.Lines, TextKind.Int];
}
public sealed record TextOp(string Name, TextKind Left, TextKind Result, TextKind? Right = null);

/// <summary>The bounded text profile uses the normal lexer, parser and UTF-16 coordinates.</summary>
public static class TextCatalog
{
    public const int MaxUnits = 1_048_576, MaxLines = 65_536;
    public static ImmutableArray<TextOp> Operations { get; } =
    [
        new("Utf8", TextKind.Text, TextKind.Bytes),
        new("DecodeUtf8", TextKind.Bytes, TextKind.Text),
        new("Hex", TextKind.Bytes, TextKind.Text),
        new("Unhex", TextKind.Text, TextKind.Bytes),
        new("Base64", TextKind.Bytes, TextKind.Text),
        new("Unbase64", TextKind.Text, TextKind.Bytes),
        new("SplitLines", TextKind.Text, TextKind.Lines),
        new("TrimLines", TextKind.Lines, TextKind.Lines),
        new("NonEmpty", TextKind.Lines, TextKind.Lines),
        new("Distinct", TextKind.Lines, TextKind.Lines),
        new("Sort", TextKind.Lines, TextKind.Lines),
        new("Reverse", TextKind.Lines, TextKind.Lines),
        new("JoinLines", TextKind.Lines, TextKind.Text),
        new("Trim", TextKind.Text, TextKind.Text),
        new("Concat", TextKind.Text, TextKind.Text, TextKind.Text),
        new("ConcatBytes", TextKind.Bytes, TextKind.Bytes, TextKind.Bytes),
        new("AppendLines", TextKind.Lines, TextKind.Lines, TextKind.Lines)
    ];

    public static TextOp? Find(string name) => Operations.FirstOrDefault(op => op.Name == name);
}

/// <summary>Slot zero is the input. Step i produces slot i+1. Operands reference earlier slots.</summary>
public sealed record TextStep(string Op, int Left, int? Right, TextSpan Span);
public sealed record TextPlan(ImmutableArray<TextStep> Steps, int Result);
public sealed record TextAnalysis(TextPlan? Plan, ImmutableArray<Diagnostic> Diagnostics);
