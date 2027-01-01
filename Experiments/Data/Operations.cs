// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Monad.Compiler;
using Monad.Text;
using Bcl = Monad.Runtime.Library;

namespace Monad.Data;

/// <summary>Evaluates a pure node. The runtime owns reads, selection and permission checks.</summary>
public static class Operations
{
    private static readonly FrozenDictionary<string, TextOp> Signatures =
        DataCatalog.Operations.ToFrozenDictionary(op => op.Name, StringComparer.Ordinal);

    public static object Apply(DataNode node, object? left, object? right)
    {
        if (node is null || node.Inputs.IsDefault || node.Resource is not null)
            throw new InvalidDataException("Expected a pure data node.");

        if (node.Op == "Const")
        {
            if (node.Kind == TextKind.Int && node.Literal is int value &&
                node.Inputs.IsEmpty && left is null && right is null)
                return value;
            throw new InvalidDataException("Expected an integer literal with no operands.");
        }

        if (node.Literal is not null || left is null || node.Inputs.Length != (right is null ? 1 : 2))
            throw new InvalidDataException("Invalid data operands.");

        if (node.Op == "Copy" && right is null)
        {
            if (node.Kind != TextKind.Int || left is not int) Measure(node.Kind, left);
            return left;
        }

        if (node.Kind == TextKind.Int && left is int a && right is int b)
            return Arithmetic(node.Op, a, b);

        if (node.Op is null || !Signatures.TryGetValue(node.Op, out var signature) ||
            signature.Result != node.Kind || signature.Right.HasValue != (right is not null))
            throw new InvalidDataException("Invalid data operation or signature.");

        if (signature.Left != TextKind.Int && signature.Result != TextKind.Int)
            return TextLibrary.Apply(node.Op, left, right);

        return node.Op switch
        {
            "Count" or "ByteCount" or "Length" => Measure(signature.Left, left),
            "ParseInt" when left is string text => Bcl.ParseInt(text),
            "FormatInt" when left is int value => Bcl.FormatInt(value),
            _ => throw new InvalidDataException("Invalid mixed data operand.")
        };
    }

    private static int Arithmetic(string op, int a, int b) => op switch
    {
        "Add" => unchecked(a + b),
        "Sub" => unchecked(a - b),
        "Mul" => unchecked(a * b),
        "Less" => a < b ? 1 : 0,
        "Div" => Bcl.Div(a, b),
        "Mod" => Bcl.Mod(a, b),
        _ => throw new InvalidDataException("Unknown integer operation.")
    };

    // Copy and the three measures validate without cloning immutable slot values.
    private static int Measure(TextKind kind, object value) => (kind, value) switch
    {
        (TextKind.Text, string text) => Bcl.Length(text),
        (TextKind.Bytes, ImmutableArray<byte> bytes) when !bytes.IsDefault =>
            Bcl.ByteCount(ImmutableCollectionsMarshal.AsArray(bytes)!),
        (TextKind.Lines, ImmutableArray<string> lines) when !lines.IsDefault =>
            Bcl.Count(ImmutableCollectionsMarshal.AsArray(lines)!),
        _ => throw new InvalidDataException($"Expected a valid {kind} value.")
    };
}
