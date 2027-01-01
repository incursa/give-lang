// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Monad.Compiler;
using Bcl = Monad.Runtime.Library;

namespace Monad.Text;

/// <summary>Adapts the pure runtime to immutable text-plan slots.</summary>
public static class TextLibrary
{
    private static readonly FrozenDictionary<string, TextOp> Signatures =
        TextCatalog.Operations.ToFrozenDictionary(op => op.Name, StringComparer.Ordinal);

    public static void Validate(string text) => Bcl.Validate(text);

    public static object Apply(string op, object left, object? right)
    {
        if (op is null || !Signatures.TryGetValue(op, out var signature))
            throw new InvalidDataException("Unknown text operation.");
        if (signature.Right.HasValue != (right is not null))
            throw new InvalidDataException($"Invalid argument count for {op}.");

        return op switch
        {
            "Utf8" => Freeze(Bcl.Utf8(Text(left))),
            "DecodeUtf8" => Bcl.DecodeUtf8(Borrow<byte>(left)),
            "Hex" => Bcl.Hex(Borrow<byte>(left)),
            "Unhex" => Freeze(Bcl.Unhex(Text(left))),
            "Base64" => Bcl.Base64(Borrow<byte>(left)),
            "Unbase64" => Freeze(Bcl.Unbase64(Text(left))),
            "SplitLines" => Freeze(Bcl.SplitLines(Text(left))),
            "TrimLines" => Freeze(Bcl.TrimLines(Borrow<string>(left))),
            "NonEmpty" => Freeze(Bcl.NonEmpty(Borrow<string>(left))),
            "Distinct" => Freeze(Bcl.Distinct(Borrow<string>(left))),
            "Sort" => Freeze(Bcl.Sort(Borrow<string>(left))),
            "Reverse" => Freeze(Bcl.Reverse(Borrow<string>(left))),
            "JoinLines" => Bcl.JoinLines(Borrow<string>(left)),
            "Trim" => Bcl.Trim(Text(left)),
            "Concat" => Bcl.Concat(Text(left), Text(right)),
            "ConcatBytes" => Freeze(Bcl.ConcatBytes(Borrow<byte>(left), Borrow<byte>(right))),
            "AppendLines" => Freeze(Bcl.AppendLines(Borrow<string>(left), Borrow<string>(right))),
            _ => throw new InvalidDataException("Unsupported text operation.")
        };
    }

    private static string Text(object? value) =>
        value as string ?? throw new InvalidDataException("Expected text.");

    // Runtime operations never retain or modify an operand. Their array results
    // are owned here, so the adapter can freeze them without another full copy.
    private static T[] Borrow<T>(object? value) =>
        value is ImmutableArray<T> array && !array.IsDefault
            ? ImmutableCollectionsMarshal.AsArray(array)!
            : throw new InvalidDataException(typeof(T) == typeof(byte) ? "Expected bytes." : "Expected lines.");

    private static ImmutableArray<T> Freeze<T>(T[] result) => ImmutableCollectionsMarshal.AsImmutableArray(result);
}
