// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        private TypeDeclarationSyntax ParseUnion(SyntaxToken keyword)
        {
            var name = Expect(Identifier, "a union name");
            Expect(OpenBrace, "'{' before the alternatives");
            var cases = ImmutableArray.CreateBuilder<UnionCaseSyntax>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int count = 0;
            while (Kind == Identifier && !AtOuterHeader())
            {
                var label = Take();
                if (!seen.Add(label.Text)) Report("GV2134", $"Repeated alternative '{label.Text}'.", label.Span);
                Expect(OpenParen, "'(' after the alternative");
                var names = new HashSet<string>(StringComparer.Ordinal);
                var parameters = ParseList("a payload type", () =>
                {
                    var type = TakeSimpleType();
                    var field = Expect(Identifier, "a name after the payload type");
                    if (!field.IsMissing && !names.Add(field.Text))
                        Report("GV2134", $"Duplicate field '{field.Text}' in '{label.Text}'.", field.Span);
                    return new FieldSyntax(type, field, SpanFrom(type.Span.Start));
                }, allowTrailingComma: true);
                Expect(CloseParen, "')' after the alternative's fields");
                Expect(Semicolon, "';' after the alternative");
                cases.Add(new(label, parameters, SpanFrom(label.Span.Start)));
                count += parameters.Length;
            }
            Expect(CloseBrace, "'}' after the alternatives");
            if (cases.Count is < 1 or > 32 || count > 31)
                Report("GV2134", "Declare 1..32 alternatives with at most 31 payload fields in total.", name.Span);
            return new(name, null, SpanFrom(keyword.Span.Start))
            {
                Kind = DeclarationKind.Record, UnionAlternatives = cases.DrainToImmutable()
            };
        }

        private async Traversal<ExpressionSyntax> ParseSwitch(ExpressionSyntax subject)
        {
            var keyword = Take();
            Take(); // opening brace
            var arms = ImmutableArray.CreateBuilder<SwitchArmSyntax>();
            while (Kind == Identifier && !AtOuterHeader())
            {
                var label = Take();
                Expect(OpenParen, "'(' after the case name");
                var names = ParseList("a binding name", Take, allowTrailingComma: true, lambdaParameters: true);
                Expect(CloseParen, "')' after the bindings");
                var equals = Expect(Equal, "'=>' before the arm value");
                var greater = Expect(Greater, "'=>' before the arm value");
                if (!equals.IsMissing && !greater.IsMissing && equals.Span.End != greater.Span.Start)
                    Report("GV2135", "Write the arrow as '=>' without a gap.",
                        TextSpan.FromBounds(equals.Span.Start, greater.Span.End));
                var outer = castNames;
                foreach (var name in names) ValueName(name);
                var value = await ParseArithmetic();
                castNames = outer;
                arms.Add(new(label, names, value, SpanFrom(label.Span.Start)));
                if (Kind != Comma) break;
                Take();
                if (Kind == CloseBrace) usesTrailingComma = true;
            }
            Expect(CloseBrace, "'}' after the switch arms");
            return new SwitchExpressionSyntax(subject, keyword, arms.DrainToImmutable(), SpanFrom(subject.Span.Start));
        }
    }
}
