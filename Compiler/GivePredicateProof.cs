// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

// Only for diagnostics-free, resolved open Give definitions. The binder supplies
// primitive types, lexical parameter bindings and exact array operation identity.
// The result characterizes a predicate on valid values. It grants no permission
// to reorder, skip or eagerly execute an argument or callback.
internal static class GivePredicateProof
{
    // For any valid array length L >= 0 these disjoint regions cover every int.
    private const int Below = 1, Inside = 2, Above = 4, All = Below | Inside | Above;

    internal static string? Classify(FunctionSyntax definition, Func<InvocationSyntax, bool> isArrayCount)
    {
        if (definition is not
            {
                TypeParameter: { IsMissing: false } type, ClosedType: null,
                ReturnType.Text: "bool", ParameterTypes: [var column, var other],
                Parameters: [var values, var parameter], Returns: [], Requires: null, Ensures: null,
                OperatorToken: null, ConstantKeyword: null, SerialKeyword: null, DeclaringType: null,
                ScalarReturn: null, ConditionalReturn: null
            } || type.Text.Contains(',') || column.Text != type.Text + "[]" ||
            !Name(values) || !Name(parameter) || values.Text == parameter.Text) return null;

        int budget = 96;
        if (other.Text == "bool(int)" && definition.ReturnExpression == null &&
            definition.Body is [BlockSyntax { Statements: [RepeatSyntax loop, TransferSyntax end] }])
        {
            // Only the original zero-based traversal checks every element.
            // A suffix, including a possibly empty one, proves no such fact.
            var j = loop.Name;
            if (loop.Keyword.Text == "for" && loop.Initial == null && Name(j) && j.Text != values.Text && j.Text != parameter.Text &&
                loop.TestName?.Text == j.Text && loop.IncrementName?.Text == j.Text &&
                Count(Strip(loop.Source)) && Returns(end, "true") &&
                loop.Body.Statements is [BranchSyntax { Else: null, Condition.TestType: null,
                    Then.Statements: [TransferSyntax failed] } branch] && Returns(failed, "false") &&
                Strip(branch.Condition.AsExpression()) is UnaryExpressionSyntax { Operator.Kind: Not } negated &&
                Call(Strip(negated.Operand), j.Text) is { } call && call.Name.Text == parameter.Text)
                return "ForAll";
            return null;
        }
        if (other.Text != "int") return null;
        if (definition.Body.IsEmpty && definition.ReturnExpression is { } expression)
            return Mask(expression) == Inside ? "InBounds" : null;
        if (definition.ReturnExpression == null && definition.Body is [BlockSyntax
            { Statements: [BranchSyntax { Else: null, Condition.TestType: null,
                Then.Statements: [TransferSyntax stop] } test, TransferSyntax last] }] &&
            Returns(stop, "false") && last is { Kind: Transfer.Return, Value: { } rest } &&
            Mask(test.Condition.AsExpression()) is int exclude && Mask(rest) is int keep &&
            ((All ^ exclude) & keep) == Inside) return "InBounds";
        return null;

        static bool Name(SyntaxToken token) => token is { Kind: Identifier, IsMissing: false } &&
            token.Text is not ("true" or "false" or "");

        ExpressionSyntax? Strip(ExpressionSyntax node)
        {
            while (--budget >= 0)
            {
                if (node is not ParenthesizedExpressionSyntax wrapper) return node;
                node = wrapper.Expression;
            }
            return null;
        }
        static bool Ref(ExpressionSyntax? node, string name) =>
            node is ReferenceExpressionSyntax { Reference.Port: null } r && r.Reference.Name.Text == name;
        bool Returns(TransferSyntax exit, string value) =>
            exit is { Kind: Transfer.Return, Value: { } result } && Ref(Strip(result), value);

        InvocationSyntax? Call(ExpressionSyntax? node, string argument)
        {
            if (node is not InvocationSyntax { IsCall: false, IsMember: false, FromEnd: false,
                TypeArgument: null, Arguments: [var arg] } call) return null;
            return arg switch
            {
                ReferenceSyntax { Port: null } r when r.Name.Text == argument => call,
                ComputedArgumentSyntax c when Ref(Strip(c.Expression), argument) => call,
                _ => null
            };
        }
        bool Count(ExpressionSyntax? node) => Call(node, values.Text) is { } call && isArrayCount(call);

        int? Mask(ExpressionSyntax expression)
        {
            var node = Strip(expression);
            if (node is UnaryExpressionSyntax { Operator.Kind: Not } negated)
                return All ^ Mask(negated.Operand);
            if (node is not BinaryExpressionSyntax binary) return null;
            // Inspect both subtrees even for a logically redundant arm. An
            // unsupported call or fault must never be hidden by normalization.
            var op = binary.Operator.Kind;
            if (op == AndAlso) return Mask(binary.Left) & Mask(binary.Right);
            if (op == OrElse) return Mask(binary.Left) | Mask(binary.Right);
            var left = Strip(binary.Left);
            var right = Strip(binary.Right);
            if (Ref(right, parameter.Text))
            {
                (left, right) = (right, left);
                op = op switch { Less => Greater, Greater => Less, LessEqual => GreaterEqual,
                    GreaterEqual => LessEqual, _ => Bad };
            }
            if (!Ref(left, parameter.Text)) return null;
            if (Count(right)) return op switch { Less => Below | Inside, GreaterEqual => Above, _ => null };
            return (op, right) switch
            {
                (Less, IntegerSyntax { Minus: null, Number.Text: "0" }) or
                (LessEqual, IntegerSyntax { Minus.Kind: Minus, Number.Text: "1" }) => Below,
                (GreaterEqual, IntegerSyntax { Minus: null, Number.Text: "0" }) or
                (Greater, IntegerSyntax { Minus.Kind: Minus, Number.Text: "1" }) => Inside | Above,
                _ => null
            };
        }
    }
}
