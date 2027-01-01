// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private static ExpressionSyntax Peel(ExpressionSyntax e)
    {
        while (e is ParenthesizedExpressionSyntax p) e = p.Expression;
        return e;
    }

    // In "i < limit && more" or "i >= limit || done", only the first
    // comparison establishes the bound. Evaluate all remaining tests
    // inside the visit, in order and under their original guards.
    private static (ExpressionSyntax Head, ExpressionSyntax? Residual) SplitGuard(
        ConditionSyntax condition, TokenKind connective)
    {
        var head = Peel(condition.AsExpression());
        Stack<BinaryExpressionSyntax>? predicates = null;
        while (head is BinaryExpressionSyntax binary && binary.Operator.Kind == connective)
        {
            (predicates ??= new()).Push(binary);
            head = Peel(binary.Left);
        }
        ExpressionSyntax? rest = null;
        while (predicates != null && predicates.TryPop(out var predicate))
            rest = rest == null ? predicate.Right :
                new BinaryExpressionSyntax(rest, predicate.Operator, predicate.Right,
                    TextSpan.FromBounds(rest.Span.Start, predicate.Right.Span.End));
        return (head, rest);
    }

    private static ConditionSyntax LogicalTest(SyntaxToken keyword, ExpressionSyntax test) =>
        new(new ComputedArgumentSyntax(keyword, test), null, null, test.Span) { LogicalOperand = true };

    private static BlockSyntax GuardedBody(SyntaxToken keyword, ExpressionSyntax? test, bool onTrue,
        BlockSyntax body, TextSpan span)
    {
        if (test == null) return body;
        var exit = new TransferSyntax(keyword, Transfer.Break, null, test.Span);
        var stop = new BlockSyntax(keyword, [exit], test.Span);
        var branch = new BranchSyntax(keyword, LogicalTest(keyword, test),
            onTrue ? body : stop, onTrue ? stop : body, span);
        return new(keyword, [branch], span);
    }

    private sealed partial class Analysis
    {
        // The cursor remains an ordinary user local. A checked positive
        // increment is strictly increasing on success. The range driver bounds
        // the number of tests without computing end - first as an int.
        private sealed record CursorBound(ReferenceExpressionSyntax First, ExpressionSyntax End,
            ExpressionSyntax? Test)
        {
            internal SyntaxToken Name => First.Reference.Name;
        }

        private static Diagnostic? InspectCursor(WhileSyntax loop, out CursorBound? bound)
        {
            bound = null;
            var (head, test) = SplitGuard(loop.Condition, TokenKind.AndAlso);
            if (loop.Condition.TestType != null ||
                head is not BinaryExpressionSyntax { Operator.Kind: TokenKind.Less } comparison ||
                Peel(comparison.Left) is not ReferenceExpressionSyntax { Reference.Port: null } first)
                return new("GV2138", "Start the while test with 'cursor < end' using an int local.", head.Span);
            var limit = Peel(comparison.Right);
            if (limit is not (IntegerSyntax or ReferenceExpressionSyntax or
                InvocationSyntax { IsMember: false, TypeArgument: null, Name.Text: "Length" or "Count", Arguments: [ReferenceSyntax] }))
                return new("GV2138", "Save the exclusive limit in a local before the while loop.", limit.Span);

            string name = first.Reference.Name.Text;
            var writes = loop.Body.LocalNodes().OfType<AssignmentSyntax>()
                .Select(a => a.Name.Text).ToHashSet(StringComparer.Ordinal);
            Diagnostic? error = null;
            var initial = new Progress(false, ImmutableHashSet<string>.Empty);
            var end = Scan(loop.Body.Statements, Assume(initial, loop.Condition, true));
            if (end is { Advanced: false })
                error ??= new("GV2139", $"Every path back to the while test must advance '{name}'.", first.Span);
            if (error != null) return error;
            bound = new(first, comparison.Right, test);
            return null;

            // Retain only facts that hold on every path to the next
            // statement. An exiting arm need not make progress. A nested
            // loop can execute zero times so its writes are checked but
            // cannot discharge the enclosing progress obligation.
            Progress? Scan(ImmutableArray<StatementSyntax> body, Progress start)
            {
                var pending = new Stack<ProgressFrame>();
                Progress? path = start;
                int index = 0;
                bool inner = false;
                while (error == null)
                {
                    if (path is not { } at || index == body.Length)
                    {
                        if (!pending.TryPop(out var frame)) break;
                        body = frame.Body;
                        index = frame.Index + 1;
                        inner = frame.Inner;
                        switch (body[frame.Index])
                        {
                            case BranchSyntax branch when !frame.InElse:
                                var other = Assume(frame.Entry, branch.Condition, false);
                                if (branch.Else == null) path = Join(path, other);
                                else
                                {
                                    pending.Push(frame with { InElse = true, Then = path });
                                    body = branch.Else.Statements;
                                    index = 0;
                                    path = other;
                                }
                                break;
                            case BranchSyntax:
                                path = Join(frame.Then, path);
                                break;
                            case RepeatSyntax or WhileSyntax:
                                path = frame.Entry;
                                break;
                        }
                        continue;
                    }

                    var item = body[index++];
                    switch (item)
                    {
                        case LetSyntax let:
                            path = at.Forget(let.Name.Text);
                            break;
                        case AssignmentSyntax write when write.Name.Text == name:
                            if (Peel(write.Expression) is not BinaryExpressionSyntax { Operator.Kind: TokenKind.Plus } add ||
                                Peel(add.Left) is not ReferenceExpressionSyntax { Reference.Port: null } old ||
                                old.Reference.Name.Text != name || !Positive(Peel(add.Right), at))
                                error = new("GV2139", $"Advance '{name}' with ++ or add a proven positive int.", write.Expression.Span);
                            path = at with { Advanced = true };
                            break;
                        case TransferSyntax exit:
                            if (!inner && !at.Advanced && exit.Kind == Transfer.Continue)
                                error = new("GV2139", $"Advance '{name}' before continuing this while loop.", exit.Name.Span);
                            path = null;
                            break;
                        case BlockSyntax block:
                            Enter(block.Statements, at);
                            break;
                        case RegionSyntax region:
                            Enter(region.Body, at);
                            break;
                        case BranchSyntax branch:
                            Enter(branch.Then.Statements, Assume(at, branch.Condition, true));
                            break;
                        case RepeatSyntax repeat:
                            Enter(repeat.Body.Statements, at.Forget(repeat.Name.Text));
                            inner = true;
                            break;
                        case WhileSyntax nested:
                            Enter(nested.Body.Statements, Assume(at, nested.Condition, true));
                            inner = true;
                            break;
                    }

                    void Enter(ImmutableArray<StatementSyntax> statements, Progress initial)
                    {
                        // A final block or region can pass its result straight to the parent.
                        if (index < body.Length || item is not (BlockSyntax or RegionSyntax))
                            pending.Push(new(body, index - 1, inner, at));
                        body = statements;
                        index = 0;
                        path = initial;
                    }
                }
                return path;

                static Progress? Join(Progress? yes, Progress? no) =>
                    yes == null ? no : no == null ? yes :
                    new(yes.Value.Advanced && no.Value.Advanced, yes.Value.Positive.Intersect(no.Value.Positive));
            }

            static bool Positive(ExpressionSyntax value, Progress at) => value switch
            {
                IntegerSyntax literal => TryInteger(literal, out var n, out var kind, out _) && kind == TextKind.Int && n > 0,
                ReferenceExpressionSyntax { Reference.Port: null } r => at.Positive.Contains(r.Reference.Name.Text),
                _ => false
            };

            // A positive test of one binding says nothing about another
            // invocation or a later assignment. Accept immutable names
            // only. All ordinary type and visibility checks still run.
            Progress Assume(Progress at, ConditionSyntax condition, bool truth)
            {
                if (condition.TestType != null) return at;
                var facts = at.Positive;
                var pending = new Stack<(ExpressionSyntax, bool)>();
                pending.Push((condition.AsExpression(), truth));
                while (pending.TryPop(out var test))
                {
                    var e = Peel(test.Item1);
                    bool holds = test.Item2;
                    if (e is UnaryExpressionSyntax { Operator.Kind: TokenKind.Not } negation)
                    {
                        pending.Push((negation.Operand, !holds));
                        continue;
                    }
                    if (e is not BinaryExpressionSyntax binary) continue;
                    var op = binary.Operator.Kind;
                    if (op == (holds ? TokenKind.AndAlso : TokenKind.OrElse))
                    {
                        pending.Push((binary.Left, holds));
                        pending.Push((binary.Right, holds));
                        continue;
                    }
                    var left = Peel(binary.Left);
                    var right = Peel(binary.Right);
                    if (left is IntegerSyntax)
                    {
                        (left, right) = (right, left);
                        op = op switch
                        {
                            TokenKind.Less => TokenKind.Greater, TokenKind.LessEqual => TokenKind.GreaterEqual,
                            TokenKind.Greater => TokenKind.Less, TokenKind.GreaterEqual => TokenKind.LessEqual,
                            _ => op
                        };
                    }
                    if (left is not ReferenceExpressionSyntax { Reference.Port: null } r ||
                        writes.Contains(r.Reference.Name.Text) || right is not IntegerSyntax limit ||
                        !TryInteger(limit, out var n, out var kind, out _) || kind != TextKind.Int) continue;
                    if ((op, holds) switch
                        {
                            (TokenKind.Greater, true) or (TokenKind.LessEqual, false) => n >= 0,
                            (TokenKind.GreaterEqual or TokenKind.EqualEqual, true) or
                            (TokenKind.Less or TokenKind.NotEqual, false) => n > 0,
                            _ => false
                        }) facts = facts.Add(r.Reference.Name.Text);
                }
                return at with { Positive = facts };
            }
        }

        // A branch resumes twice. A null then result denotes an exiting arm,
        // so it cannot also identify which arm is being scanned.
        private readonly record struct ProgressFrame(ImmutableArray<StatementSyntax> Body, int Index,
            bool Inner, Progress Entry, bool InElse = false, Progress? Then = null);

        private readonly record struct Progress(bool Advanced, ImmutableHashSet<string> Positive)
        {
            public Progress Forget(string name) => this with { Positive = Positive.Remove(name) };
        }

        private sealed partial class Blocks
        {
            private Flow Cursor(WhileSyntax loop, Context scope)
            {
                if (InspectCursor(loop, out var result) is { } error)
                {
                    owner.Error(error.Code, error.Span, error.Message);
                    return Next;
                }
                var bound = result!;
                if (!values.TryGetValue(bound.Name.Text, out var local) || local.Kind != TextKind.Int)
                {
                    owner.Error("GV2138", bound.Name.Span, "The cursor must be an int local in this function.");
                    return Next;
                }
                var body = GuardedBody(loop.Name, bound.Test, true, loop.Body, loop.Span);
                var tick = loop.Name with { Text = "$tick" + loop.Span.Start };
                var repeat = new RepeatSyntax(tick, loop.Name, null, null, bound.End, body, loop.Span)
                    { Initial = bound.First };
                return Loop(repeat, scope, bound.Name);
            }
        }
    }
}
