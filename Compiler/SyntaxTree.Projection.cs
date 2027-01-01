// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public sealed partial class SyntaxTree
{
    // This is a projection of an existing parse, never another grammar. Restrict
    // reuse to ordinary direct returns whose tokens come from this exact tape.
    // A composite type, a synthesized token or an unknown node requires a full parse.
    private static FunctionSyntax? ProjectFunction(FunctionSyntax function,
        ImmutableArray<SyntaxToken> tape, int delta, ImmutableArray<SyntaxNode> reverseOrder = default)
    {
        if (function.ReturnType == null || function.ConstantKeyword != null || function.SerialKeyword != null ||
            function.MutKeyword != null || function.TypeParameter != null || function.AccessKeyword != null ||
            function.OperatorToken != null || function.Requires != null || function.Ensures != null ||
            !function.Body.IsEmpty || !function.Returns.IsEmpty || function.ConditionalReturn != null ||
            function.ReturnExpression == null && function.ScalarReturn == null) return null;

        bool valid = true;
        TextSpan Shift(TextSpan span) => new(span.Start + delta, span.Length);

        SyntaxToken At(SyntaxToken old)
        {
            int start = old.Span.Start + delta;
            int low = 0, high = tape.Length;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (tape[mid].Span.Start < start) low = mid + 1;
                else high = mid;
            }
            if (low < tape.Length && tape[low].Span == Shift(old.Span) &&
                old.Kind == tape[low].Kind && old.Text == tape[low].Text) return tape[low];
            valid = false;
            return old;
        }

        SyntaxToken? Optional(SyntaxToken? token) => token == null ? null : At(token);
        var nodes = new Stack<SyntaxNode>();
        ExpressionSyntax Operand() => (ExpressionSyntax)nodes.Pop();

        // Reverse preorder puts the first child on top and avoids host recursion.
        if (reverseOrder.IsDefault) reverseOrder = [.. function.DescendantNodes().Reverse()];
        foreach (var node in reverseOrder)
        {
            var span = Shift(node.Span);
            SyntaxNode? moved = node switch
            {
                IntegerSyntax n => new IntegerSyntax(Optional(n.Minus), At(n.Number), span),
                TextLiteralSyntax t => new TextLiteralSyntax(At(t.Token), span),
                ReferenceSyntax r => new ReferenceSyntax(At(r.Name), Optional(r.Port), span),
                ReferenceExpressionSyntax => new ReferenceExpressionSyntax((ReferenceSyntax)nodes.Pop(), span),
                ParenthesizedExpressionSyntax => new ParenthesizedExpressionSyntax(Operand(), span),
                UnaryExpressionSyntax u => new UnaryExpressionSyntax(At(u.Operator), Operand(), span),
                BinaryExpressionSyntax { UpdateSuffix: null } b => new BinaryExpressionSyntax(Operand(), At(b.Operator), Operand(), span),
                FieldExpressionSyntax field => new FieldExpressionSyntax(Operand(), At(field.Field), span),
                ComputedArgumentSyntax arg => new ComputedArgumentSyntax(At(arg.Name), Operand()),
                InvocationSyntax { TypeArgument: null, MutKeyword: null } call => new InvocationSyntax(call.IsCall, At(call.Name),
                    [.. call.Arguments.Select(_ => (ArgumentSyntax)nodes.Pop())], span)
                {
                    IsMember = call.IsMember, FromEnd = call.FromEnd
                },
                IndexEndpointSyntax endpoint => new IndexEndpointSyntax(Optional(endpoint.FromEnd), Operand(), span),
                IndexExpressionSyntax { Replacement: null } index => new IndexExpressionSyntax(Operand(), At(index.Open),
                    index.Start == null ? null : (IndexEndpointSyntax)nodes.Pop(), Optional(index.Range),
                    index.End == null ? null : (IndexEndpointSyntax)nodes.Pop(), At(index.Close), span),
                _ => null
            };
            if (!valid || moved == null) return null;
            nodes.Push(moved);
        }
        if (nodes.Count != 1) return null;
        var result = nodes.Pop();
        var projected = new FunctionSyntax(At(function.Name), [.. function.Parameters.Select(At)], [], [], Shift(function.Span))
        {
            ReturnType = At(function.ReturnType), ParameterTypes = [.. function.ParameterTypes.Select(At)],
            ReturnExpression = result as ExpressionSyntax, ScalarReturn = result as ReferenceSyntax
        };
        return valid ? projected : null;
    }
}
