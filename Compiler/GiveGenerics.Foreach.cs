// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // Source feature even when no call causes the helper to be closed.
    internal static bool UsesGenericForeach(FunctionSyntax f) =>
        f.TypeParameter != null && f.DescendantNodes().Any(n => n is
            RepeatSyntax { Keyword.Text: "foreach" } or LoopSyntax { Keyword.Text: "foreach" });

    // Older source profiles describe specific encodings. Keep this decision
    // separate from checking the meaning of an open body.
    internal static bool UsesGuardedForeach(FunctionSyntax f) =>
        f.TypeParameter is { } variable && !variable.Text.Contains(',') &&
        f.Body is [BlockSyntax block] && block.Statements is
            [LetSyntax, .., RepeatSyntax { Keyword.Text: "foreach", Body.Statements:
                [BranchSyntax { Then.Statements: [AssignmentSyntax], Else: null or { Statements: [AssignmentSyntax] } }] },
                TransferSyntax { Kind: Transfer.Return }] &&
        (block.Statements.Length == 3 || block.Statements is [_, LetSyntax, _, _]);

    private static bool CompactForeach(FunctionSyntax f) =>
        f.Body is [LetSyntax, LoopSyntax { Keyword.Text: "foreach", Body.IsEmpty: true }] or
            [LetSyntax, LetSyntax, LoopSyntax { Keyword.Text: "foreach", Body.IsEmpty: true }] ||
        f.Body is [BlockSyntax block] && block.Statements is
            [.., RepeatSyntax { Keyword.Text: "foreach", Body.Statements: [TransferSyntax { Kind: Transfer.Return }] },
                TransferSyntax { Kind: Transfer.Return }] &&
            (block.Statements.Length == 2 || block.Statements is [LetSyntax, _, _]) ||
        UsesGuardedForeach(f);

    // Classify the source of the loop, not every field in a helper. In
    // particular an accumulator initialized from a field was already legal.
    internal static bool UsesForeachProjection(FunctionSyntax f)
    {
        if (f.TypeParameter == null || f.TypeParameter.Text.Contains(',')) return false;
        // v23 and v24 required the bare accumulator as the terminal
        // result. An early-return loop has a different (block) shape.
        if (f.Body is [.., LoopSyntax { Keyword.Text: "foreach" }] &&
            (f.ReturnExpression != null || f.ConditionalReturn != null || f.ScalarReturn?.Port != null)) return true;
        var body = f.Body is [BlockSyntax block] ? block.Statements : f.Body;
        var source = body switch
        {
            [.., LoopSyntax { Keyword.Text: "foreach" } loop] => loop.Source,
            [.., RepeatSyntax { Keyword.Text: "foreach" } repeat, TransferSyntax] => repeat.Source,
            _ => null
        };
        if (source == null) return false;
        // The list-only source profile represents a direct array or a
        // local bound to it. Grouping alone never needs another profile.
        // Inspect the actual loop source, independently of the seed.
        static string? DirectName(ExpressionSyntax value)
        {
            while (value is ParenthesizedExpressionSyntax group) value = group.Expression;
            return value is ReferenceExpressionSyntax { Reference: { Port: null } name }
                ? name.Name.Text : null;
        }
        if (DirectName(source) is not { } name) return true;
        return body.OfType<LetSyntax>().Any(local =>
            local.Name.Text == name && DirectName(local.Expression) == null);
    }

    private sealed partial class Analysis
    {
        // Track identities in the same lexical scopes as OpenFlow. A binding
        // captured before a loop is distinct from its value after that loop.
        private sealed class OpenIterations
        {
            private sealed class Local
            {
                internal readonly HashSet<Local> Sources = [];
                internal readonly HashSet<SyntaxToken> Results = [];
                internal SyntaxToken? Write;
                internal bool Stable;
            }

            private readonly Dictionary<string, Local> locals = new(StringComparer.Ordinal);
            private readonly Stack<string> scope = [];
            private readonly HashSet<SyntaxToken> required = [];

            internal int Mark => scope.Count;
            internal void Exit(int mark)
            {
                while (scope.Count > mark) locals.Remove(scope.Pop());
            }

            private IEnumerable<Local> Reads(SyntaxNode node)
            {
                if (node is ReferenceSyntax direct)
                {
                    if (locals.TryGetValue(direct.Name.Text, out var found)) yield return found;
                    yield break;
                }
                foreach (var read in node.DescendantNodes().OfType<ReferenceSyntax>())
                    if (locals.TryGetValue(read.Name.Text, out var value)) yield return value;
            }

            internal void Declare(LetSyntax let)
            {
                var local = new Local();
                foreach (var input in Reads(let.Expression))
                {
                    local.Sources.Add(input);
                    local.Results.UnionWith(input.Results);
                }
                locals.Add(let.Name.Text, local);
                scope.Push(let.Name.Text);
            }

            internal void Assign(SyntaxToken name, ExpressionSyntax value, bool conditional)
            {
                if (!locals.TryGetValue(name.Text, out var local)) return;
                if (local.Stable)
                    throw new GenericError("GV2082", name, "An iteration source must be immutable.");
                local.Write = name;
                var inputs = Reads(value).SelectMany(input => input.Results).ToArray();
                if (!conditional) local.Results.Clear();
                local.Results.UnionWith(inputs);
            }

            internal SyntaxToken? Begin(StatementSyntax loop, ExpressionSyntax source)
            {
                var dependencies = new HashSet<Local>();
                var pending = new Stack<Local>(Reads(source));
                while (pending.TryPop(out var input))
                {
                    if (!dependencies.Add(input)) continue;
                    foreach (var prior in input.Sources) pending.Push(prior);
                }
                foreach (var local in dependencies)
                {
                    if (local.Write != null)
                        throw new GenericError("GV2082", local.Write, "An iteration source must be immutable.");
                    local.Stable = true;
                }

                // The loop may declare and update its own locals. Only writes
                // to a binding visible at the header carry state across visits.
                SyntaxToken? target = null;
                void Write(SyntaxToken name)
                {
                    if (!locals.TryGetValue(name.Text, out var local)) return;
                    if (dependencies.Contains(local))
                        throw new GenericError("GV2082", source.Span,
                            "The iteration source cannot depend on the changing accumulator.");
                    if (target != null && target.Text != name.Text)
                        throw new GenericError("GV2082", name, "Update only one outer accumulator.");
                    target = name;
                }
                if (loop is LoopSyntax projected) Write(projected.Target);
                foreach (var statement in loop.DescendantNodes().OfType<StatementSyntax>())
                {
                    if (statement is AssignmentSyntax update) Write(update.Name);
                    if (statement is LoopSyntax inner) Write(inner.Target);
                }
                return target;
            }

            internal void End(SyntaxToken? target)
            {
                if (target == null) return;
                required.Add(target);
                locals[target.Text].Results.Add(target);
            }

            internal void Observe(SyntaxNode value)
            {
                // Each arm checks its own result with its own local bindings.
                // Merely naming the accumulator in an unused local is not a use
                // of that value by the result.
                if (value is ConditionalReturnSyntax choice) value = choice.Condition;
                foreach (var input in Reads(value)) required.ExceptWith(input.Results);
            }

            internal void Complete()
            {
                if (required.Count != 0)
                    throw new GenericError("GV2082", required.First(), "Use the accumulator in the return value after the loop.");
            }
        }

        // After checking the annotation, infer the closed item from the array.
        // Keep the original source and its type parameter out of client scope.
        private static FunctionSyntax InferredItem(FunctionSyntax f)
        {
            if (!f.DescendantNodes().Any(n => n is LoopSyntax { Keyword.Text: "foreach", DeclaredType: not null } or
                RepeatSyntax { Keyword.Text: "foreach", DeclaredType: not null })) return f;
            return f with { Body = Body(f.Body).Run(), ConditionalReturn = Choice(f.ConditionalReturn).Run() };

            static async Traversal<ConditionalReturnSyntax?> Choice(ConditionalReturnSyntax? choice) =>
                choice == null ? null : choice with { Then = await Arm(choice.Then), Else = await Arm(choice.Else) };
            static async Traversal<ReturnArmSyntax> Arm(ReturnArmSyntax arm) =>
                arm with { Body = await Body(arm.Body), ConditionalReturn = await Choice(arm.ConditionalReturn) };
            static async Traversal<BlockSyntax> Block(BlockSyntax block) =>
                block with { Statements = await Body(block.Statements) };

            static async Traversal<ImmutableArray<StatementSyntax>> Body(ImmutableArray<StatementSyntax> body)
            {
                if (body.IsEmpty) return body;
                var result = ImmutableArray.CreateBuilder<StatementSyntax>(body.Length);
                foreach (var statement in body)
                    result.Add(statement switch
                    {
                        LoopSyntax loop => loop with
                        {
                            DeclaredType = loop.Keyword.Text == "foreach" ? null : loop.DeclaredType,
                            Body = await Body(loop.Body)
                        },
                        RepeatSyntax loop => loop with
                        {
                            DeclaredType = loop.Keyword.Text == "foreach" ? null : loop.DeclaredType,
                            Body = await Block(loop.Body)
                        },
                        BlockSyntax block => await Block(block),
                        BranchSyntax branch => branch with
                        {
                            Then = await Block(branch.Then),
                            Else = branch.Else == null ? null : await Block(branch.Else)
                        },
                        WhileSyntax test => test with { Body = await Block(test.Body) },
                        _ => statement
                    });
                return result.MoveToImmutable();
            }
        }
    }
}
