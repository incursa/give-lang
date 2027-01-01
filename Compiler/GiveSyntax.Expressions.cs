// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class GiveSyntax
{
    internal static string Render(Expression expression, int minimum, bool protectName) =>
        new Writer().Render(expression, minimum, protectName);

    private sealed partial class Writer
    {
        internal string Render(Expression expression, int minimum, bool protectName)
        {
            WriteExpression(expression, minimum, protectName);
            return text.ToString();
        }

        // Emit a real occurrence for each edge of the supplied tree. The
        // work stack also handles a deeply grouped expression without using
        // one host call frame per node.
        private ExpressionSyntax WriteExpression(Expression root, int context = 1, bool protectTrailingName = false)
        {
            var work = new Stack<Action>();
            ExpressionSyntax value = null!;
            work.Push(() => Visit(root, context, protectName: protectTrailingName));
            while (work.TryPop(out var step)) step();
            return value;

            void Visit(Expression node, int minimum = 1, bool forceGroup = false, bool protectName = false)
            {
                ArgumentNullException.ThrowIfNull(node);
                // A group inserted for precedence has no additional input slot.
                // Record each supplied expression after its children.
                int triviaStart = text.Length;
                void RecordPosition() => expressionSpans.Add((value.Span, triviaStart));

                bool needsGroup = forceGroup ||
                    node is Binary b && SyntaxFacts.BinaryPrecedence(b.Operator) is int rank && rank > 0 && rank < minimum ||
                    minimum > 11 && node is Unary or Text;
                if (!needsGroup) AuthoredTrivia(node.LeadingTrivia);
                int start = text.Length;
                if (needsGroup || node is Group)
                {
                    if (node is Group) work.Push(RecordPosition);
                    Token(OpenParen);
                    work.Push(() =>
                    {
                        Token(CloseParen);
                        value = new ParenthesizedExpressionSyntax(value, Span(start));
                    });
                    // A sign or contextual operator after (bit) can start a cast
                    // operand. Protect the group without guessing which names are types.
                    work.Push(() => Visit(node is Group group ? group.Value : node,
                        forceGroup: protectName && node is Group { Value: Name }));
                    return;
                }
                work.Push(RecordPosition);
                switch (node)
                {
                    case Name name:
                        var id = Id(name.Text);
                        value = new ReferenceExpressionSyntax(new(id, null, id.Span), id.Span);
                        break;
                    case Number number:
                        var minus = number.Value < 0 ? Token(Minus) : null;
                        var literal = Token(TokenKind.Number, Math.Abs((long)number.Value).ToString(CultureInfo.InvariantCulture));
                        value = new IntegerSyntax(minus, literal, Span(start));
                        break;
                    case Text quoted:
                        ArgumentNullException.ThrowIfNull(quoted.Value);
                        // The JSON encoder would otherwise silently replace an isolated surrogate.
                        for (int i = 0; i < quoted.Value.Length; i++)
                        {
                            if (!char.IsSurrogate(quoted.Value[i])) continue;
                            if (!char.IsSurrogatePair(quoted.Value, i))
                                throw new ArgumentException("Expected valid Unicode in a text literal.");
                            i++;
                        }
                        var token = Token(QuotedText, JsonSerializer.Serialize(quoted.Value));
                        value = new TextLiteralSyntax(token, token.Span);
                        break;
                    case Unary unary:
                        if (unary.Operator is not (Plus or Minus or Not or Tilde))
                            throw new ArgumentException("Expected a unary operator.");
                        var prefix = Token(unary.Operator, unary.Operator == Tilde ? "~" : null);
                        work.Push(() => value = new UnaryExpressionSyntax(prefix, value, Span(start)));
                        // A minus followed by a number is a signed literal in the parser.
                        work.Push(() => Visit(unary.Operand, 11, unary is { Operator: Minus, Operand: Number }, protectName));
                        break;
                    case Binary binary:
                        int precedence = SyntaxFacts.BinaryPrecedence(binary.Operator);
                        if (precedence == 0) throw new ArgumentException("Expected a binary operator.");
                        work.Push(() =>
                        {
                            var left = value;
                            Space();
                            var op = Token(binary.Operator);
                            Space();
                            work.Push(() => value = new BinaryExpressionSyntax(left, op, value, Span(left.Span.Start)));
                            work.Push(() => Visit(binary.Right, precedence + 1, protectName: protectName));
                        });
                        // A comparison cannot be chained without a group.
                        work.Push(() => Visit(binary.Left, precedence == 4 ? precedence + 1 : precedence,
                            protectName: binary.Operator is Plus or Minus));
                        break;
                    case Field field:
                        work.Push(() =>
                        {
                            Token(Dot);
                            var name = Id(field.Member);
                            var span = Span(value.Span.Start);
                            value = value is ReferenceExpressionSyntax { Reference.Port: null } variable
                                ? new ReferenceExpressionSyntax(new(variable.Reference.Name, name, span), span)
                                : new FieldExpressionSyntax(value, name, span);
                        });
                        work.Push(() => Visit(field.Receiver, 12));
                        break;
                    case Element element:
                        work.Push(() =>
                        {
                            var receiver = value;
                            var open = Token(OpenBracket, "[");
                            var caret = element.FromEnd ? Token(Caret) : null;
                            work.Push(() =>
                            {
                                var endpoint = new IndexEndpointSyntax(caret, value, Span(caret?.Span.Start ?? value.Span.Start));
                                var close = Token(CloseBracket, "]");
                                value = new IndexExpressionSyntax(receiver, open, endpoint, null, null, close, Span(receiver.Span.Start));
                            });
                            work.Push(() => Visit(element.Index));
                        });
                        work.Push(() => Visit(element.Receiver, 12));
                        break;
                    case Call call:
                        if (call.Arguments.IsDefault || call.Receiver != null && call.TypeArgument != null)
                            throw new ArgumentException("Expected ordinary arguments and a supported call form.");
                        int first = tokens.Count;
                        work.Push(() => StartCall(call, first));
                        if (call.Receiver != null) work.Push(() => Visit(call.Receiver, 12));
                        break;
                    default:
                        throw new ArgumentException("Expected a Give expression.");
                }
            }

            ArgumentSyntax Argument(int first) => value is ReferenceExpressionSyntax r ? r.Reference :
                new ComputedArgumentSyntax(tokens[first], value);

            void StartCall(Call call, int first)
            {
                var arguments = ImmutableArray.CreateBuilder<ArgumentSyntax>();
                if (call.Receiver != null)
                {
                    // Only a bare name is the short receiver form. For a.b.F()
                    // the parser wraps the whole a.b in a computed argument.
                    arguments.Add(value is ReferenceExpressionSyntax { Reference.Port: null } nameReceiver
                        ? nameReceiver.Reference : new ComputedArgumentSyntax(tokens[first], value));
                    Token(Dot);
                }
                var name = Id(call.Function);
                SyntaxToken? type = null;
                if (call.TypeArgument != null)
                {
                    Token(Less);
                    type = Id(call.TypeArgument);
                    Token(Greater);
                }
                Token(OpenParen);
                work.Push(() =>
                {
                    Token(CloseParen);
                    value = new InvocationSyntax(false, name, arguments.DrainToImmutable(), Span(tokens[first].Span.Start))
                        { IsMember = call.Receiver != null, TypeArgument = type };
                });
                for (int i = call.Arguments.Length - 1; i >= 0; --i)
                {
                    int position = i;
                    work.Push(() =>
                    {
                        if (position > 0) { Token(Comma); Space(); }
                        int token = tokens.Count;
                        work.Push(() => arguments.Add(Argument(token)));
                        Visit(call.Arguments[position]);
                    });
                }
            }
        }
    }
}
