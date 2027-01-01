// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // One direct self-call, in tail position. The bound is unchanged and
    // every continuing path moves the signed cursor toward it. A checked
    // overflow on the way to the next test is still a Give failure.
    private sealed record Tail(ConditionSyntax Condition, ExpressionSyntax? Test, bool ContinueOnTrue, ExpressionSyntax Finish,
        InvocationSyntax Call, int Position, ExpressionSyntax Limit, bool Increasing, bool UnitStep)
    {
        internal static ExpressionSyntax ValueOf(ArgumentSyntax a) => a is ComputedArgumentSyntax computed
            ? computed.Expression : new ReferenceExpressionSyntax((ReferenceSyntax)a, a.Span);

        private static ExpressionSyntax? ValueOf(ReturnArmSyntax arm) =>
            arm.Body.IsEmpty && arm.ConditionalReturn == null ?
                arm.Expression ?? (arm.Reference is { } r ? ValueOf(r) : null) : null;

        private static string? Name(ExpressionSyntax e) =>
            Peel(e) is ReferenceExpressionSyntax { Reference.Port: null } r ? r.Reference.Name.Text : null;

        internal static Tail? Recognize(FunctionSyntax f)
        {
            if (f.Parameters.IsEmpty || f.MutParameter != null || f.Requires != null || f.Ensures != null ||
                f.SerialKeyword != null || f.ConstantKeyword != null || f.DeclaringType != null ||
                f.TypeParameter != null || f.ClosedType != null || f.OperatorToken != null ||
                f.ParameterTypes.Length != f.Parameters.Length) return null;
            ConditionSyntax guard;
            ExpressionSyntax yes, no;
            if (f.Body is [BlockSyntax { Statements: var items }] &&
                items is [BranchSyntax { Then.Statements: [TransferSyntax { Kind: Transfer.Return, Value: { } first }] } test, ..])
            {
                guard = test.Condition;
                yes = first;
                if (items is [_, TransferSyntax { Kind: Transfer.Return, Value: { } second }] && test.Else == null)
                    no = second;
                else if (items.Length == 1 && test.Else?.Statements is
                         [TransferSyntax { Kind: Transfer.Return, Value: { } other }]) no = other;
                else return null;
            }
            else if (f.Body.IsEmpty && f.ConditionalReturn is { } branch &&
                     ValueOf(branch.Then) is { } then && ValueOf(branch.Else) is { } otherwise)
                (guard, yes, no) = (branch.Condition, then, otherwise);
            else if (f.Body.IsEmpty && f.ReturnExpression is ConditionalExpressionSyntax choice)
                (guard, yes, no) = (choice.Condition, choice.Then, choice.Else);
            else return null;

            bool Self(ExpressionSyntax e) => Peel(e) is InvocationSyntax c && c.Name.Text == f.Name.Text;
            bool truth = Self(yes);
            if (truth == Self(no) || guard.TestType != null) return null;
            var (head, residual) = SplitGuard(guard, truth ? TokenKind.AndAlso : TokenKind.OrElse);
            if (head is not BinaryExpressionSyntax comparison) return null;
            var call = (InvocationSyntax)Peel(truth ? yes : no);
            if (call.IsMember || call.MutParameter != null || call.TypeArgument != null ||
                call.FromEnd || call.IsCall || call.Arguments.Length != f.Parameters.Length) return null;
            // This syntax check is also used by the source profile, before the
            // binder can confirm the exact callee. Don't introduce a cycle in a
            // continuation or lift a closure across the new iteration boundary.
            foreach (var node in f.DescendantNodes())
                if (node is LambdaSyntax || node is InvocationSyntax nested && nested.Name.Text == f.Name.Text &&
                    nested.Span != call.Span) return null;

            bool? increasing = (comparison.Operator.Kind, truth) switch
            {
                (TokenKind.Less, true) or (TokenKind.GreaterEqual, false) => true,
                (TokenKind.Greater, true) or (TokenKind.LessEqual, false) => false,
                _ => null
            };
            if (increasing == null) return null;
            int Parameter(ExpressionSyntax e)
            {
                if (Name(e) is { } name)
                    for (int i = 0; i < f.Parameters.Length; i++)
                        if (f.Parameters[i].Text == name && f.ParameterTypes[i].Text == "int") return i;
                return -1;
            }
            int pos = Parameter(comparison.Left);
            if (pos < 0) return null;
            var limit = Peel(comparison.Right);
            if (Parameter(limit) is var index && index >= 0)
            {
                if (index == pos || Parameter(ValueOf(call.Arguments[index])) != index) return null;
            }
            else if (limit is not IntegerSyntax literal ||
                     !Analysis.TryInteger(literal, out _, out var kind, out _) || kind != TextKind.Int) return null;
            if (Peel(ValueOf(call.Arguments[pos])) is not BinaryExpressionSyntax update ||
                update.Operator.Kind != (increasing.Value ? TokenKind.Plus : TokenKind.Minus) ||
                Parameter(update.Left) != pos || Peel(update.Right) is not IntegerSyntax distance ||
                !Analysis.TryInteger(distance, out var stride, out var stepType, out _) ||
                stepType != TextKind.Int || stride <= 0) return null;
            if (residual != null) guard = LogicalTest(call.Name, comparison);
            return new(guard, residual, truth, truth ? no : yes, call, pos, limit, increasing.Value, stride == 1);
        }
    }

    internal static bool BoundedTailCall(FunctionSyntax function) => Tail.Recognize(function) != null;

    private sealed partial class Analysis
    {
        private sealed partial class Blocks
        {
            internal int TailLoop(Tail tail)
            {
                var fn = function.Syntax;
                var parameters = fn.Parameters;
                var counter = parameters[tail.Position];
                var call = tail.Call;
                var span = call.Span;
                SyntaxToken Token(string name) => call.Name with { Text = name };
                static ReferenceExpressionSyntax Reference(SyntaxToken name) =>
                    new(new(name, null, name.Span), name.Span);

                // Preserve the original comparison's first demanded operand
                // even when descending through a range with reversed bounds.
                Context guardScope = default;
                var guard = predicate(tail.Condition, ref guardScope);
                var bound = Token("$initial");
                values.Add(bound.Text, values[counter.Text]);
                var start = tail.Increasing ? Reference(bound) : tail.Limit;
                var end = tail.Increasing ? tail.Limit : Reference(bound);
                var lets = ImmutableArray.CreateBuilder<StatementSyntax>();
                var writes = ImmutableArray.CreateBuilder<StatementSyntax>();
                for (int i = 0; i < parameters.Length; i++)
                {
                    var arg = Tail.ValueOf(call.Arguments[i]);
                    if (arg is ReferenceExpressionSyntax { Reference.Port: null } same &&
                        same.Reference.Name.Text == parameters[i].Text) continue;
                    // Every argument sees the previous activation. Never
                    // overwrite a parameter before evaluating its siblings.
                    var name = Token("$next" + i) with { Span = arg.Span };
                    lets.Add(new LetSyntax(name, arg, arg.Span) { DeclaredType = fn.ParameterTypes[i] });
                    readOnly.Remove(parameters[i].Text);
                    writes.Add(new AssignmentSyntax(parameters[i] with { Span = arg.Span },
                        Reference(name), arg.Span));
                }
                lets.AddRange(writes);
                if (!tail.UnitStep)
                {
                    var quit = new TransferSyntax(call.Name, Transfer.Break, null, tail.Condition.Span);
                    var stop = new BlockSyntax(call.Name, [quit], tail.Condition.Span);
                    var next = new BlockSyntax(call.Name, [], tail.Condition.Span);
                    lets.Add(new BranchSyntax(call.Name, tail.Condition, tail.ContinueOnTrue ? next : stop,
                        tail.ContinueOnTrue ? stop : next, tail.Condition.Span));
                }
                var body = GuardedBody(call.Name, tail.Test, tail.ContinueOnTrue,
                    new(call.Name, lets.ToImmutable(), span), span);
                var loop = new RepeatSyntax(Token("$visit"), Token("for"), null, null, end,
                    body, span) { Initial = start };
                Loop(loop, default);

                // Demand the guard and the final cursor. Other carried
                // arguments stay lazy, including a failing unused argument.
                int from = function.Steps.Count;
                emit("Copy", TextKind.Int, [guard.Slot], tail.Condition.Span, default);
                emit("Copy", TextKind.Int, [values[counter.Text].Slot], span, new(from, from + 1));
                var finished = result(null, tail.Finish, default);
                return emit("Copy", function.Result, [finished.Slot], tail.Finish.Span, new(from + 1, from + 2)).Slot;
            }
        }
    }
}
