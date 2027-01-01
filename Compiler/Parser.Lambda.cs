// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        // Only recognize a callback type at a parameter type position.
        // Leave ordinary bool(...) invocations and casts on their existing path.
        private SyntaxToken TakeParameterType()
        {
            if (!give || Current.Text != "bool" || Peek(1) != OpenParen ||
                PeekToken(2).Text != "int" || Peek(3) != CloseParen) return TakeType();
            var result = Take();
            Take(); // '('
            Take(); // int
            Take(); // ')'
            return result with { Text = "bool(int)", Span = SpanFrom(result.Span.Start) };
        }

        // Only at the start of a Give local initializer or invocation argument.
        // Two identifiers alone also start a grouped test such as (x is T).
        // Require the first typed parameter to end at a list delimiter.
        private bool AtLambda() => Kind == OpenParen &&
            (Peek(1) == CloseParen || Peek(1) == Identifier &&
                (Peek(2) == Identifier && Peek(3) is Comma or CloseParen ||
                 AtArrayType(1) && Peek(4) == Identifier && Peek(5) is Comma or CloseParen ||
                 Peek(2) == CloseParen && Peek(3) == Equal && Peek(4) == Greater));

        private async Traversal<LambdaSyntax> ParseLambda(bool argument = false)
        {
            int start = Take().Span.Start;
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            var parameters = ParseList("a typed lambda parameter", () =>
            {
                types.Add(TakeSimpleType());
                return Kind == Identifier ? Take() :
                    Insert(Identifier, "a parameter name after its type, as in (int price) => price", "GV2036");
            }, allowTrailingComma: true, lambdaParameters: true);
            Expect(CloseParen, "')' after the lambda parameters");
            var equals = Expect(Equal, "'=>' before the lambda body");
            var greater = Expect(Greater, "'=>' before the lambda body");
            if (!equals.IsMissing && !greater.IsMissing && equals.Span.End != greater.Span.Start)
                Report("GV2036", "Write the arrow as '=>' without a gap.", TextSpan.FromBounds(equals.Span.Start, greater.Span.End));
            var arrow = TextSpan.FromBounds(equals.Span.Start, greater.Span.End);
            if (argument && (types.Count != 1 || types[0].Text != "int" || Kind == OpenBrace))
                Report("GV2036", "Expected a callback argument of the form (int index) => expression.", SpanFrom(start));
            var outer = castNames;
            foreach (var parameter in parameters) ValueName(parameter);
            var block = !argument && Kind == OpenBrace ? await ParseGiveBlock() : null;
            var expression = argument ? await ParseArithmetic() : block == null ? ParseExpression() : null;
            castNames = outer;
            return new(types.DrainToImmutable(), parameters, arrow, expression, block, SpanFrom(start));
        }
    }
}
