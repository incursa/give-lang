// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Navigation over the original typed nodes. Tokens and trivia remain on the syntax tree.</summary>
public static class SyntaxNavigation
{
    /// <summary>Immediate nodes in source order, including zero-width recovery nodes.</summary>
    public static IEnumerable<SyntaxNode> ChildNodes(this SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return EnumerateChildren(GetChildren(node));
    }

    private static IEnumerable<SyntaxNode> EnumerateChildren(Children children)
    {
        for (int i = 0; i < children.Count; i++) yield return children[i];
    }

    /// <summary>Depth-first preorder in source order, excluding the receiver.</summary>
    public static IEnumerable<SyntaxNode> DescendantNodes(this SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return EnumerateDescendants(node);
    }

    // Only this function's transfers and assignments contribute to its
    // loop state. Lexical captures still traverse the complete subtree.
    internal static IEnumerable<SyntaxNode> LocalNodes(this SyntaxNode node) => EnumerateDescendants(node, false);

    private static IEnumerable<SyntaxNode> EnumerateDescendants(SyntaxNode node, bool crossFunctions = true)
    {
        // Retain only unfinished sibling lists, even for very wide functions.
        var pending = new Stack<(Children Siblings, int Index)>();
        pending.Push((GetChildren(node), 0));
        while (pending.TryPop(out var frame))
        {
            var (siblings, index) = frame;
            if (index == siblings.Count) continue;
            var child = siblings[index];
            yield return child;
            if (index + 1 < siblings.Count) pending.Push((siblings, index + 1));
            if (crossFunctions || child is not LambdaSyntax) pending.Push((GetChildren(child), 0));
        }
    }

    /// <summary>
    /// Returns the innermost node containing the zero-based UTF-16 offset. Spans are
    /// half-open. Trivia and skipped input resolve to their deepest enclosing span,
    /// independently of FindToken's leading-trivia ownership. Missing tokens and
    /// zero-width nodes own no offsets. EOF always resolves to the compilation unit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The offset is negative or past EOF.</exception>
    public static SyntaxNode FindNode(this SyntaxTree tree, int offset)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, tree.SourceText.Text.Length);

        SyntaxNode current = tree.Root;
        while (true)
        {
            var children = GetChildren(current);
            int index = children.Containing(offset);
            if (index < 0) return current;
            current = children[index];
        }
    }

    /// <summary>FindNode with its containing snapshot and source-ordered parent path.</summary>
    public static SyntaxOccurrence FindOccurrence(this SyntaxTree tree, int offset)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, tree.SourceText.Text.Length);
        var current = tree.RootOccurrence;
        while (true)
        {
            var children = GetChildren(current.Node);
            int index = children.Containing(offset);
            if (index < 0) return current;
            current = new(tree, children[index], current, index);
        }
    }

    // Expose a single indexed view of each production without materializing a list.
    // CastUp preserves the underlying immutable arrays and the original node identities.
    internal static Children GetChildren(SyntaxNode node) => node switch
    {
        CompilationUnitSyntax file when !file.Theorems.IsEmpty ||
            (!file.Types.IsEmpty && !file.Functions.IsEmpty && file.Types[^1].Span.Start > file.Functions[0].Span.Start) =>
            new(body: [.. file.Types.Cast<SyntaxNode>().Concat(file.Functions).Concat(file.Theorems).OrderBy(d => d.Span.Start)]),
        CompilationUnitSyntax file => new(body: ImmutableArray<SyntaxNode>.CastUp(file.Types),
            tail: ImmutableArray<SyntaxNode>.CastUp(file.Functions)),
        TheoremSyntax theorem => new(first: theorem.Conclusion, body: ImmutableArray<SyntaxNode>.CastUp(theorem.Premises),
            tail: ImmutableArray<SyntaxNode>.CastUp(theorem.Steps)),
        FunctionSyntax fn => new(first: fn.Requires, second: fn.Ensures, body: ImmutableArray<SyntaxNode>.CastUp(fn.Body),
            tail: ImmutableArray<SyntaxNode>.CastUp(fn.Returns),
            last: (SyntaxNode?)fn.ScalarReturn ?? (SyntaxNode?)fn.ReturnExpression ?? fn.ConditionalReturn),
        SwitchExpressionSyntax selection => new(selection.Subject, body: ImmutableArray<SyntaxNode>.CastUp(selection.Arms)),
        SwitchArmSyntax arm => new(arm.Value),
        ConditionalExpressionSyntax choice => new(choice.Condition, second: choice.Then, last: choice.Else),
        ConditionalReturnSyntax choice => new(choice.Condition, second: choice.Then, last: choice.Else),
        ConditionSyntax condition => new(condition.Left,
            last: (SyntaxNode?)condition.Limit ?? (SyntaxNode?)condition.LimitReference ?? condition.LimitExpression),
        ReturnArmSyntax arm => new(body: ImmutableArray<SyntaxNode>.CastUp(arm.Body),
            last: (SyntaxNode?)arm.Reference ?? (SyntaxNode?)arm.Expression ?? arm.ConditionalReturn),
        RegionSyntax region => new(body: ImmutableArray<SyntaxNode>.CastUp(region.Body)),
        IfSyntax branch => new(branch.Condition, ImmutableArray<SyntaxNode>.CastUp(branch.Body),
            ImmutableArray<SyntaxNode>.CastUp(branch.Else.GetValueOrDefault())),
        BlockSyntax block => new(body: ImmutableArray<SyntaxNode>.CastUp(block.Statements)),
        BranchSyntax branch => new(branch.Condition, second: branch.Then, last: branch.Else),
        WhileSyntax loop => new(first: loop.Condition, last: loop.Body),
        RepeatSyntax repeat => new(first: repeat.Initial, second: repeat.Source, last: repeat.Body),
        TransferSyntax transfer => new(transfer.Value),
        AssignmentSyntax assignment => new(assignment.Expression),
        LoopSyntax loop => new(first: loop.Initial, second: loop.Source, body: ImmutableArray<SyntaxNode>.CastUp(loop.Body), last: loop.Update),
        LoopExitSyntax exit => new(exit.Condition),
        CallStatementSyntax call => new(call.Expression),
        LetSyntax let => new(let.Expression),
        LambdaSyntax lambda => new(lambda.Body),
        TemplateSyntax template => new(body: ImmutableArray<SyntaxNode>.CastUp(template.Parts)),
        InterpolationSyntax hole => new(hole.Value),
        TypeTestExpressionSyntax test => new(test.Operand),
        UnaryExpressionSyntax unary => new(unary.Operand),
        BinaryExpressionSyntax binary => new(binary.Left, second: binary.Right),
        FieldExpressionSyntax field => new(field.Receiver),
        IndexExpressionSyntax index => new(index.Receiver, second: index.Start, last: index.End ?? (SyntaxNode?)index.Replacement),
        IndexEndpointSyntax endpoint => new(endpoint.Distance),
        ReferenceExpressionSyntax value => new(value.Reference),
        ParenthesizedExpressionSyntax group => new(group.Expression),
        ComputedArgumentSyntax argument => new(argument.Expression),
        InvocationSyntax call => new(body: ImmutableArray<SyntaxNode>.CastUp(call.Arguments)),
        PortSyntax port => new(port.Value),
        TypeDeclarationSyntax { IsUnion: true } type => new(body: ImmutableArray<SyntaxNode>.CastUp(type.Cases)),
        UnionCaseSyntax option => new(body: ImmutableArray<SyntaxNode>.CastUp(option.Parameters)),
        TypeDeclarationSyntax type when !type.Methods.IsEmpty || !type.Overrides.IsEmpty || !type.Members.IsEmpty =>
            new(body: [.. type.Fields.Cast<SyntaxNode>().Concat(type.Methods).Concat(type.Overrides).Concat(type.Members).OrderBy(n => n.Span.Start)]),
        TypeDeclarationSyntax type => new(body: ImmutableArray<SyntaxNode>.CastUp(type.Fields)),
        OperationSyntax operation => new(operation.Signature),
        OverrideSyntax => default,
        FieldSyntax or ReferenceSyntax or IntegerSyntax or TextLiteralSyntax => default,
        _ => throw new NotSupportedException($"Unknown syntax node {node.GetType().Name}.")
    };

    internal readonly struct Children(SyntaxNode? first = null, ImmutableArray<SyntaxNode> body = default,
        ImmutableArray<SyntaxNode> tail = default, SyntaxNode? last = null, SyntaxNode? second = null)
    {
        private int BodyCount => body.IsDefault ? 0 : body.Length;
        private int TailCount => tail.IsDefault ? 0 : tail.Length;
        public int Count => (first is null ? 0 : 1) + (second is null ? 0 : 1) + BodyCount + TailCount + (last is null ? 0 : 1);

        // Siblings are ordered and disjoint, even when insertions share an anchor.
        // Only the first child ending after offset can contain it.
        public int Containing(int offset)
        {
            int low = 0, high = Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (this[mid].Span.End <= offset) low = mid + 1;
                else high = mid;
            }
            return low == Count || this[low].Span.Start > offset ? -1 : low;
        }

        public SyntaxNode this[int index]
        {
            get
            {
                if (first is not null)
                {
                    if (index == 0) return first;
                    index--;
                }
                if (second is not null)
                {
                    if (index == 0) return second;
                    index--;
                }
                if (index < BodyCount) return body[index];
                index -= BodyCount;
                if (last is not null && index == TailCount) return last;
                return tail[index];
            }
        }
    }
}
