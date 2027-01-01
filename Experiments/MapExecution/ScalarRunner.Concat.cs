// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Bcl = Monad.Runtime.Library;

namespace Monad.MapExecution;

// Ordinary text '+' can keep references to both operands. No consumer can
// change an old prefix. A small constant amount of copying for adjacent
// fragments keeps a million one-character appends from retaining a million
// individual nodes. Check the bound at the original Concat, even if only
// Length, a guard, or a recovery handler will use its result.
internal sealed class TextPieces
{
    internal const int LeafUnits = 32;
    private readonly object left, right;
    internal int Length { get; }

    private TextPieces(object left, object right, int length) =>
        (this.left, this.right, Length) = (left, right, length);

    private static int Units(object value) =>
        value is string text ? text.Length : ((TextPieces)value).Length;

    internal static object Join(object left, object right, TextConstruction? counts)
    {
        int a = Units(left), b = Units(right);
        int length = a + b;
        if (length > Bcl.MaxUnits) throw new InvalidDataException($"Value exceeds {Bcl.MaxUnits} units.");
        if (counts != null) counts.Joins++;
        if (a == 0) return right;
        if (b == 0) return left;
        if (right is string suffix)
        {
            if (left is string text && length <= LeafUnits)
            {
                if (counts != null) counts.PackedUnits += length;
                return text + suffix;
            }
            if (left is TextPieces { right: string tail } earlier && tail.Length + b <= LeafUnits)
            {
                if (counts != null) counts.PackedUnits += tail.Length + b;
                return new TextPieces(earlier.left, tail + suffix, length);
            }
        }
        return new TextPieces(left, right, length);
    }

    internal string Flatten(CancellationToken token = default, TextConstruction? counts = null)
    {
        token.ThrowIfCancellationRequested();
        // Descend into the smaller child first. Pending siblings use at most
        // log2(maximum units) slots even for a deep right or left spine.
        string result = string.Create(Length, (Root: this, Stop: token), static (output, state) =>
        {
            var pending = new Stack<(object Item, int Offset)>();
            pending.Push((state.Root, 0));
            int blocks = 0;
            while (pending.TryPop(out var work))
            {
                if ((blocks++ & 255) == 0) state.Stop.ThrowIfCancellationRequested();
                var (item, at) = work;
                while (item is TextPieces tree)
                {
                    int split = at + Units(tree.left);
                    if (Units(tree.left) <= Units(tree.right))
                    {
                        pending.Push((tree.right, split));
                        item = tree.left;
                    }
                    else
                    {
                        pending.Push((tree.left, at));
                        (item, at) = (tree.right, split);
                    }
                }
                ((string)item).AsSpan().CopyTo(output[at..]);
            }
        });
        token.ThrowIfCancellationRequested();
        if (counts != null)
        {
            counts.Finishes++;
            counts.FinishedUnits += Length;
        }
        return result;
    }
}

// Internal structural observations for the differential checks. A normal
// invocation keeps no construction counters or references after it ends.
internal sealed class TextConstruction
{
    internal long Joins, PackedUnits, Finishes, FinishedUnits;
}
