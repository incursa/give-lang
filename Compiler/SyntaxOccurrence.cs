// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>
/// One node at a path in a particular snapshot. A parent and child can cover the
/// same span. A recovered node can have no width at all. Neither is ambiguous here.
/// </summary>
public sealed class SyntaxOccurrence : IEquatable<SyntaxOccurrence>
{
    public SyntaxTree Tree { get; }
    public SyntaxNode Node { get; }
    public SyntaxOccurrence? Parent { get; }
    /// <summary>Zero-based slot in the parent's source-ordered children. Zero for the root.</summary>
    public int Index { get; }
    private readonly int hash;

    internal SyntaxOccurrence(SyntaxTree tree, SyntaxNode node, SyntaxOccurrence? parent, int index)
    {
        Tree = tree;
        Node = node;
        Parent = parent;
        Index = index;
        hash = HashCode.Combine(parent?.hash ?? tree.GetHashCode(), index);
    }

    public bool Equals(SyntaxOccurrence? other)
    {
        if (other is null || !ReferenceEquals(Tree, other.Tree) || hash != other.hash) return false;
        SyntaxOccurrence? current = this;
        while (!ReferenceEquals(current, other))
        {
            if (current is null || other is null || current.Index != other.Index) return false;
            current = current.Parent;
            other = other.Parent;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is SyntaxOccurrence other && Equals(other);
    public override int GetHashCode() => hash;
    public static bool operator ==(SyntaxOccurrence? left, SyntaxOccurrence? right) =>
        ReferenceEquals(left, right) || left is not null && left.Equals(right);
    public static bool operator !=(SyntaxOccurrence? left, SyntaxOccurrence? right) => !(left == right);

    /// <summary>
    /// True for the same occurrence or the same slot in an unchanged, reused function.
    /// This is evidence of syntax sharing only. It grants no binding or source identity.
    /// </summary>
    public bool IsIncrementallyIdenticalTo(SyntaxOccurrence other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(Tree, other.Tree)) return Equals(other);
        var current = this;
        while (current.Parent != null && other.Parent != null)
        {
            if (current.Index != other.Index) return false;
            if (current.Parent.Parent == null && other.Parent.Parent == null)
                return Tree.SharesFunction(current.Index, other.Tree);
            current = current.Parent;
            other = other.Parent;
        }
        return false;
    }

    public IEnumerable<SyntaxOccurrence> Children()
    {
        var children = SyntaxNavigation.GetChildren(Node);
        for (int i = 0; i < children.Count; i++) yield return new(Tree, children[i], this, i);
    }

    /// <summary>Preorder traversal without recursion or retaining previously visited siblings.</summary>
    public IEnumerable<SyntaxOccurrence> DescendantsAndSelf()
    {
        yield return this;
        var stack = new Stack<(SyntaxOccurrence Parent, SyntaxNavigation.Children Children, int Next)>();
        stack.Push((this, SyntaxNavigation.GetChildren(Node), 0));
        while (stack.TryPop(out var frame))
        {
            var (parent, children, index) = frame;
            if (index == children.Count) continue;
            if (index + 1 < children.Count) stack.Push((parent, children, index + 1));
            var child = new SyntaxOccurrence(Tree, children[index], parent, index);
            yield return child;
            stack.Push((child, SyntaxNavigation.GetChildren(child.Node), 0));
        }
    }
}
