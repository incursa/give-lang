// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Monad.Computation;
using Bcl = Monad.Runtime.Library;

namespace Monad.MapExecution;

// A private bytes value owns every referenced segment. Never keep a borrowed
// view after Retain, and never expose a segment to a host. Append and prepend
// copy at most a small end page. Replacing one byte path-copies the index and
// the touched page, even when the input was one large, contiguous packet.
internal sealed class BytePieces
{
    internal const int PageSize = 32;
    private readonly ReadOnlyMemory<byte> first, last;
    private readonly Node? body;
    internal int Length { get; }
    internal int Height => Level(body);

    private BytePieces(ReadOnlyMemory<byte> first, Node? body, ReadOnlyMemory<byte> last)
    {
        (this.first, this.body, this.last) = (first, body, last);
        Length = first.Length + (body?.Length ?? 0) + last.Length;
    }

    // Nonempty AVL leaves and a one MiB value limit bound recursion even
    // for a chain of single-byte appends or alternating joins and edits.
    private abstract class Node(int length, int height)
    {
        internal readonly int Length = length, Height = height;
    }
    private sealed class Leaf(ReadOnlyMemory<byte> data) : Node(data.Length, 1)
    {
        internal readonly ReadOnlyMemory<byte> Data = data;
    }
    private sealed class Branch(Node left, Node right)
        : Node(left.Length + right.Length, 1 + Math.Max(left.Height, right.Height))
    {
        internal readonly Node Left = left, Right = right;
    }

    private static int Level(Node? node) => node?.Height ?? 0;
    private static Leaf? Page(ReadOnlyMemory<byte> data) => data.IsEmpty ? null : new(data);
    private Node? Whole() => Link(Link(Page(first), body), Page(last));

    private static Node? Link(Node? a, Node? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        if (a.Height > b.Height + 1)
        {
            var high = (Branch)a;
            return Balance(high.Left, Link(high.Right, b)!);
        }
        if (b.Height > a.Height + 1)
        {
            var high = (Branch)b;
            return Balance(Link(a, high.Left)!, high.Right);
        }
        return new Branch(a, b);
    }

    private static Node Balance(Node a, Node b)
    {
        if (a.Height > b.Height + 1)
        {
            var left = (Branch)a;
            if (left.Left.Height >= left.Right.Height)
                return new Branch(left.Left, new Branch(left.Right, b));
            var pivot = (Branch)left.Right;
            return new Branch(new Branch(left.Left, pivot.Left), new Branch(pivot.Right, b));
        }
        if (b.Height > a.Height + 1)
        {
            var right = (Branch)b;
            if (right.Right.Height >= right.Left.Height)
                return new Branch(new Branch(a, right.Left), right.Right);
            var pivot = (Branch)right.Left;
            return new Branch(new Branch(a, pivot.Left), new Branch(pivot.Right, right.Right));
        }
        return new Branch(a, b);
    }

    private static int Size(object data) => data is BytePieces parts ? parts.Length : ((byte[])data).Length;

    private static byte[] Pack(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b, ByteConstruction? work)
    {
        var bytes = new byte[a.Length + b.Length];
        a.Span.CopyTo(bytes);
        b.Span.CopyTo(bytes.AsSpan(a.Length));
        if (work != null) work.PackedBytes += bytes.Length;
        return bytes;
    }

    internal static object Join(object left, object right, ByteConstruction? work = null)
    {
        int a = Size(left), b = Size(right);
        if (a + b > Bcl.MaxUnits) throw new InvalidDataException($"Value exceeds {Bcl.MaxUnits} units.");
        if (work != null) work.Joins++;
        if (a == 0) return right;
        if (b == 0) return left;
        if (right is byte[] suffix)
        {
            if (left is byte[] prefix)
            {
                if (a + b <= PageSize) return Pack(prefix, suffix, work);
                return new BytePieces(prefix, null, suffix);
            }
            var previous = (BytePieces)left;
            if (previous.last.Length + b <= PageSize && !previous.last.IsEmpty)
                return new BytePieces(previous.first, previous.body, Pack(previous.last, suffix, work));
            return new BytePieces(previous.first, Link(previous.body, Page(previous.last)), suffix);
        }
        var tail = (BytePieces)right;
        if (left is byte[] head)
        {
            if (a + tail.first.Length <= PageSize && !tail.first.IsEmpty)
                return new BytePieces(Pack(head, tail.first, work), tail.body, tail.last);
            return new BytePieces(head, Link(Page(tail.first), tail.body), tail.last);
        }
        var start = (BytePieces)left;
        return new BytePieces(start.first,
            Link(Link(start.body, Page(start.last)), Link(Page(tail.first), tail.body)), tail.last);
    }

    private static void CheckIndex(int index, int length)
    {
        if (index < 0 || index >= length) throw new InvalidDataException("Byte index out of range.");
    }

    internal static object Replace(object value, int index, int octet, ByteConstruction? work = null)
    {
        CheckIndex(index, Size(value));
        var replacement = checked((byte)octet);
        if (work != null) work.Replacements++;
        var root = value is BytePieces source ? source.Whole()! : new Leaf((byte[])value);
        var next = Changed(root, index);
        if (ReferenceEquals(root, next)) return value;
        return new BytePieces(default, next, default);

        Node Changed(Node node, int at)
        {
            if (node is Branch branch)
            {
                if (at < branch.Left.Length)
                {
                    var child = Changed(branch.Left, at);
                    return child == branch.Left ? node : Link(child, branch.Right)!;
                }
                var other = Changed(branch.Right, at - branch.Left.Length);
                return other == branch.Right ? node : Link(branch.Left, other)!;
            }
            var data = ((Leaf)node).Data;
            if (data.Span[at] == replacement) return node;
            int from = at / PageSize * PageSize;
            int to = Math.Min(data.Length, from + PageSize);
            var copy = data[from..to].ToArray();
            copy[at - from] = replacement;
            if (work != null) work.PackedBytes += copy.Length;
            return Link(Link(Page(data[..from]), new Leaf(copy)), Page(data[to..]))!;
        }
    }

    // Return the contiguous run starting at a known valid offset. A cursor
    // can finish its current page without descending the tree again.
    internal ReadOnlyMemory<byte> Segment(int index)
    {
        if (index < first.Length) return first[index..];
        if (index >= Length - last.Length) return last[(index - (Length - last.Length))..];
        index -= first.Length;
        Node node = body!;
        while (node is Branch branch)
        {
            if (index < branch.Left.Length) node = branch.Left;
            else { index -= branch.Left.Length; node = branch.Right; }
        }
        return ((Leaf)node).Data[index..];
    }

    internal int At(int index)
    {
        CheckIndex(index, Length);
        return Segment(index).Span[0];
    }

    internal object Slice(int start, int count) => Slice(0, Length, start, count);

    private object Slice(int origin, int length, int start, int count)
    {
        if (start < 0 || count < 0 || start > length - count) throw new ArgumentOutOfRangeException(nameof(start));
        if (count == 0) return ReadOnlyMemory<byte>.Empty;
        int offset = origin + start;
        var data = Segment(offset);
        if (data.Length >= count) return data[..count];
        return new Window(this, offset, count);
    }

    internal sealed class Window(BytePieces owner, int start, int length)
    {
        internal BytePieces Owner => owner;
        internal int Start => start;
        internal int Length => length;
        internal object Slice(int offset, int count) => owner.Slice(start, length, offset, count);
        internal int At(int index)
        {
            CheckIndex(index, length);
            return owner.At(start + index);
        }
        internal byte[] Retain(CancellationToken token, ByteConstruction? work) =>
            owner.ToArray(start, length, token, work);
    }

    internal byte[] ToArray(CancellationToken token = default, ByteConstruction? work = null) =>
        ToArray(0, Length, token, work);

    private byte[] ToArray(int offset, int length, CancellationToken token, ByteConstruction? work)
    {
        token.ThrowIfCancellationRequested();
        var data = new byte[length];
        int pages = 0, end = offset + length;
        Copy(first, 0);
        if (body != null) Visit(body, first.Length);
        Copy(last, Length - last.Length);

        void Visit(Node node, int start)
        {
            if (start >= end || start + node.Length <= offset) return;
            if (node is Leaf leaf) Copy(leaf.Data, start);
            else
            {
                var branch = (Branch)node;
                Visit(branch.Left, start);
                Visit(branch.Right, start + branch.Left.Length);
            }
        }

        void Copy(ReadOnlyMemory<byte> segment, int start)
        {
            int from = Math.Max(offset, start), to = Math.Min(end, start + segment.Length);
            if (from >= to) return;
            if ((pages++ & 255) == 0) token.ThrowIfCancellationRequested();
            segment.Span.Slice(from - start, to - from).CopyTo(data.AsSpan(from - offset));
        }
        token.ThrowIfCancellationRequested();
        if (work != null) { work.Finishes++; work.FinishedBytes += length; }
        return data;
    }
}

internal sealed class ByteConstruction
{
    internal long Joins, Replacements, PackedBytes, Finishes, FinishedBytes, BorrowedBytes;
}

internal sealed class ByteTextRange(ReadOnlyMemory<byte> input)
{
    private static readonly ConditionalWeakTable<Plan, bool[]> safe = new();

    // No returns, captures, host calls, forwarded values, or observed
    // activity results. A frozen table has its own admission and lifetime.
    internal static bool OnlyConversions(Plan body, int id) =>
        safe.GetValue(body, static plan =>
        {
            var result = new bool[plan.Steps.Length + 1];
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                if (a is { Form: Form.Apply, Effect: Effect.Pure, Name: "Retain", Type: "bytes" } &&
                    a.Id != plan.Result && !plan.Roots.Contains(a.Id)) result[a.Id] = true;
                if (a is { Form: Form.Apply, Effect: Effect.Pure, Name: "DecodeUtf8" or "Hex" or "Base64",
                    Type: "text", Inputs.Length: 1 }) continue;
                foreach (int input in a.Inputs) result[input] = false;
            }
            return result;
        })[id];

    internal string Convert(string operation) => operation switch
    {
        "DecodeUtf8" => Bcl.DecodeUtf8Span(input.Span),
        "Hex" => Bcl.HexSpan(input.Span),
        "Base64" => Bcl.Base64Span(input.Span),
        _ => throw new InvalidOperationException("Unexpected consumer of a byte conversion range.")
    };
}
