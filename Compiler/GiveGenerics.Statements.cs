// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // Earlier unary helpers with return expressions, one guard, a predicate
    // or a foreach already have source profiles. Keep their original rules.
    internal static bool UsesGenericStatements(FunctionSyntax f) =>
        f.TypeParameter is { } parameter && !parameter.Text.Contains(',') &&
        !f.ParameterTypes.Any(t => t.Text == "bool(int)") && !TryGenericGuardTail(f, out _) &&
        (UsesGenericForeach(f) ? !CompactForeach(f) :
            CompilationUnitSyntax.ArrayPredicate(f) ? f.DescendantNodes().Any(n => n is LetSyntax or AssignmentSyntax or
                LoopSyntax or WhileSyntax or TransferSyntax { Kind: Transfer.Break or Transfer.Continue }) :
            !f.Body.IsEmpty || f.DescendantNodes().OfType<ReturnArmSyntax>().Any(a => !a.Body.IsEmpty));

    private sealed partial class Analysis
    {
        private static void CheckOpenCondition(SyntaxNode node, OpenType type)
        {
            if (type != OpenType.Boolean && (type.IsArray || !Word(type.Primitive)))
                throw new GenericError("GV2082", node.Span, "Use a bool or integer condition in a generic helper.");
        }

        // Share the control-flow rules. Each expression checker still owns
        // the type variables, private fields, callees and open obligations.
        private sealed class OpenFlow(OpenType result, Dictionary<string, OpenType> scope,
            Func<SyntaxToken, OpenType> declared, Func<SyntaxNode, OpenType, Value> operand, string? itemParameter = null)
        {
            private readonly HashSet<string> readOnly = new(scope.Keys, StringComparer.Ordinal);
            private readonly OpenIterations? iterations = itemParameter == null ? null : new();

            // Nested bodies may see the enclosing bindings but cannot hide them.
            // Undo only their new names, including any loop index, on exit.
            private readonly Stack<string> introduced = new();

            private void Exit(int mark)
            {
                while (introduced.Count > mark) scope.Remove(introduced.Pop());
            }

            // A local supplies a conversion context only for a concrete scalar.
            // Never use a future substitution to reconcile different open types.
            private bool FitsLocal(ExpressionSyntax expression, OpenType actual, OpenType target) =>
                actual == target ||
                !target.IsArray && !target.IsCallback && target.Primitive is { } kind &&
                !actual.IsArray && !actual.IsCallback && actual.Primitive != null &&
                Implicit(operand(expression, actual), kind);

            internal void Complete() => iterations?.Complete();

            internal async Traversal<OpenType> Arm(ReturnArmSyntax arm, Func<SyntaxNode, Traversal<OpenType>> infer)
            {
                int mark = introduced.Count;
                int iterationMark = iterations?.Mark ?? 0;
                var value = (SyntaxNode?)arm.Reference ?? (SyntaxNode?)arm.Expression ?? arm.ConditionalReturn ??
                    throw new GenericError("GV2082", arm.Span, "Expected a return value.");
                if (await Check(arm.Body, infer, value))
                    throw new GenericError("GV2082", arm.Span, "Unreachable return in generic helper.");
                var type = await infer(value);
                iterations?.Exit(iterationMark);
                Exit(mark);
                return type;
            }

            internal Traversal<bool> Check(IEnumerable<StatementSyntax> body, Func<SyntaxNode, Traversal<OpenType>> infer,
                SyntaxNode? final = null)
            {
                return Statements(body, 0, final);

                async Traversal<OpenType> Expect(SyntaxNode node, OpenType expected)
                {
                    if (await infer(node) != expected)
                        throw new GenericError("GV2082", node.Span, "Mismatched type in generic helper.");
                    return expected;
                }

                async Traversal<OpenType> CheckUpdate(ExpressionSyntax expression, OpenType target)
                {
                    if (!FitsLocal(expression, await infer(expression), target))
                        throw new GenericError("GV2082", expression.Span, "Mismatched type in generic helper.");
                    return target;
                }

                async Traversal<OpenType> Condition(ConditionSyntax condition)
                {
                    var test = condition.AsExpression();
                    var type = await infer(test);
                    CheckOpenCondition(test, type);
                    return type;
                }

                async Traversal<bool> Nested(IEnumerable<StatementSyntax> statements, int loop, bool conditional)
                {
                    int mark = introduced.Count;
                    bool terminal = await Statements(statements, loop, conditional: conditional);
                    Exit(mark);
                    return terminal;
                }

                async Traversal<bool> Loop(StatementSyntax statement, SyntaxToken keyword, SyntaxToken? annotation,
                    ExpressionSyntax? initial, ExpressionSyntax source, IEnumerable<StatementSyntax> steps, int loop)
                {
                    var name = statement.Name;
                    var item = OpenType.Integer;
                    SyntaxToken? accumulator = null;
                    if (keyword.Text == "foreach" && iterations != null)
                    {
                        var array = await infer(source);
                        if (!array.IsArray || array.Primitive != null)
                            throw new GenericError("GV2082", source.Span, "Iterate an open array or an array of applied records.");
                        item = array with { IsArray = false };
                        if (annotation != null && (item.Product != null || annotation.Text != itemParameter))
                            throw new GenericError("GV2082", annotation, "Use var or the open element type.");
                        accumulator = iterations.Begin(statement, source);
                    }
                    else if (keyword.Text == "for")
                    {
                        if (initial != null) await Expect(initial, OpenType.Integer);
                        await Expect(source, OpenType.Integer);
                    }
                    else throw new GenericError("GV2082", keyword, "Unsupported generic loop.");
                    if (scope.ContainsKey(name.Text))
                        throw new GenericError("GV2082", name, "Iteration binding hides an existing binding.");

                    int mark = introduced.Count;
                    bool ownsTarget = statement is LoopSyntax update && scope.ContainsKey(update.Target.Text) &&
                        !readOnly.Contains(update.Target.Text);
                    scope.Add(name.Text, item);
                    introduced.Push(name.Text);
                    readOnly.Add(name.Text);
                    await Statements(steps, loop + 1);
                    if (statement is LoopSyntax projected)
                    {
                        if (!ownsTarget)
                            throw new GenericError("GV2082", projected.Target, "Expected an owned loop accumulator.");
                        await CheckUpdate(projected.Update, scope[projected.Target.Text]);
                        iterations?.Assign(projected.Target, projected.Update, conditional: true);
                    }
                    readOnly.Remove(name.Text);
                    Exit(mark);
                    iterations?.End(accumulator);
                    return false;
                }

                async Traversal<bool> Statements(IEnumerable<StatementSyntax> body, int loop,
                    SyntaxNode? last = null, bool conditional = false)
                {
                    int mark = iterations?.Mark ?? 0;
                    bool terminal = false;
                    foreach (var statement in body)
                    {
                        if (terminal) throw new GenericError("GV2082", statement.Span, "Unreachable generic helper statement.");
                        switch (statement)
                        {
                            case LetSyntax let:
                                if (scope.ContainsKey(let.Name.Text))
                                    throw new GenericError("GV2082", let.Name, "Local hides a checked generic binding.");
                                var inferred = await infer(let.Expression);
                                var local = let.DeclaredType is { } type ? declared(type) : inferred;
                                if (!FitsLocal(let.Expression, inferred, local))
                                    throw new GenericError("GV2082", let.DeclaredType!, "The declared local type must match its initializer for every type argument.");
                                scope.Add(let.Name.Text, local);
                                introduced.Push(let.Name.Text);
                                iterations?.Declare(let);
                                break;
                            case AssignmentSyntax update:
                                if (!scope.TryGetValue(update.Name.Text, out var old) ||
                                    readOnly.Contains(update.Name.Text))
                                    throw new GenericError("GV2082", update.Name, "Expected an owned local assignment.");
                                await CheckUpdate(update.Expression, old);
                                iterations?.Assign(update.Name, update.Expression, conditional || loop > 0);
                                break;
                            case TransferSyntax transfer when transfer.Kind == Transfer.Return && transfer.Value != null:
                                await Expect(transfer.Value, result);
                                iterations?.Observe(transfer.Value);
                                terminal = true;
                                break;
                            case TransferSyntax transfer when transfer.Kind is Transfer.Break or Transfer.Continue && loop > 0:
                                terminal = true;
                                break;
                            case BranchSyntax branch when branch.Condition.TestType == null:
                                await Condition(branch.Condition);
                                if (iterations != null && branch.DescendantNodes().Any(n => n is TransferSyntax { Kind: Transfer.Return }))
                                    iterations.Observe(branch.Condition);
                                bool yes = await Nested(branch.Then.Statements, loop, conditional: true);
                                bool no = branch.Else != null &&
                                    await Nested(branch.Else.Statements, loop, conditional: true);
                                terminal = yes && no;
                                break;
                            case WhileSyntax whileLoop:
                                if (InspectCursor(whileLoop, out _) is { } problem)
                                    throw new GenericError(problem.Code, problem.Span, problem.Message);
                                await Expect(whileLoop.Condition.AsExpression(), OpenType.Boolean);
                                await Nested(whileLoop.Body.Statements, loop + 1, conditional: false);
                                break;
                            case RepeatSyntax repeat:
                                await Loop(repeat, repeat.Keyword, repeat.DeclaredType, repeat.Initial, repeat.Source,
                                    repeat.Body.Statements, loop);
                                break;
                            case LoopSyntax projected:
                                await Loop(projected, projected.Keyword, projected.DeclaredType, projected.Initial, projected.Source,
                                    projected.Body, loop);
                                break;
                            case LoopExitSyntax exit when loop > 0:
                                await Condition(exit.Condition);
                                break;
                            case BlockSyntax block:
                                terminal = await Nested(block.Statements, loop, conditional);
                                break;
                            default:
                                throw new GenericError("GV2082", statement.Span, "Unsupported statement in open generic helper.");
                        }
                    }
                    if (last != null) iterations?.Observe(last);
                    else iterations?.Exit(mark);
                    return terminal;
                }
            }
        }
    }
}
