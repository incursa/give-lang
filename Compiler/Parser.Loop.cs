// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        // These spellings are contextual. Existing functions and variables
        // named for, foreach, in, break and continue keep their ordinary uses.
        private (SyntaxToken Keyword, SyntaxToken? DeclaredType, SyntaxToken Item, SyntaxToken? Test,
            SyntaxToken? Increment, ExpressionSyntax Source, ExpressionSyntax? Initial)
            ParseLoopHeader()
        {
            var keyword = Take();
            Expect(OpenParen, "'(' before the loop header");
            if (give && keyword.Text == "foreach")
            {
                var (type, name, sequence) = ParseForeach(keyword);
                Expect(CloseParen, "')' after the loop header");
                return (keyword, type, name, null, null, sequence, null);
            }
            SyntaxToken? declaredType = null;
            if (Kind == Identifier && Current.Text == "var") Take();
            else if (Kind == Identifier && Current.Text == "int")
            {
                var annotation = Take();
                if (give) declaredType = annotation;
            }
            else Insert(Identifier, "'var' or 'int' before the loop variable", "GV2033");
            var item = Kind == Identifier ? Take() : Insert(Identifier, "a loop variable", "GV2033");
            SyntaxToken? test = null, increment = null;
            ExpressionSyntax? initial = null;
            ExpressionSyntax source;
            if (keyword.Text == "foreach")
            {
                if (Kind == Identifier && Current.Text == "in") Take();
                else Insert(Identifier, "'in' before the sequence", "GV2033");
                source = ParseExpression();
            }
            else
            {
                Expect(Equal, "'=' before the initial index");
                if (Kind == Number && Current.Text == "0" && (!give || Peek(1) == Semicolon)) Take();
                else if (give && Kind != Semicolon) initial = ParseExpression();
                else
                {
                    Insert(Number, give ? "a starting index" : "a starting index of 0", "GV2033");
                    if (Kind == Minus) Take();
                    if (Kind == Number) Take();
                }
                Expect(Semicolon, "';' before the test");
                test = IndexName();
                Expect(Less, "'<' before the exclusive bound");
                source = ParseExpression();
                Expect(Semicolon, "';' before the increment");
                increment = IndexName();
                Expect(Plus, "'++' after the index");
                Expect(Plus, "the second '+' of '++'");
            }
            Expect(CloseParen, "')' after the loop header");
            return (keyword, declaredType, item, test, increment, source, initial);

            SyntaxToken IndexName()
            {
                var name = Expect(Identifier, "the loop index");
                if (!name.IsMissing && name.Text != item.Text)
                    Report("GV2033", $"Use the loop index '{item.Text}' here.", name.Span);
                return name;
            }
        }

        // Give only. A two-name binding can be recovered even when 'in'
        // was deleted. The separator itself is still mandatory.
        private (SyntaxToken? Type, SyntaxToken Item, ExpressionSyntax Source) ParseForeach(SyntaxToken keyword)
        {
            SyntaxToken? type = null;
            bool binding = Kind == Identifier && Peek(1) == Identifier && PeekToken(2).Text == "in";
            bool boundary = !binding && AtNextStatement();
            int invalidLength = boundary ? 0 : InvalidAnnotationLength();
            if (invalidLength > 0)
            {
                Report("GV2033", "Use 'var' or a simple element type before the loop variable.", Current.Span);
                while (invalidLength-- > 0) Take();
            }
            else if (!boundary && Kind == Identifier && Current.Text == "var") Take();
            else if (!boundary && Kind == Identifier && (binding || Current.Text is "int" or "char" ||
                Peek(1) == Identifier && PeekToken(1).Text != "in"))
            {
                var annotation = Take();
                // Through give.module.v20, foreach(int ...) inferred the item from the sequence.
                if (!(keyword.LegacyForeach && annotation.Text == "int")) type = annotation;
            }
            else Insert(Identifier, "'var' or an element type before the loop variable", "GV2033");

            var item = !boundary && Kind == Identifier && (PeekToken(1).Text == "in" || !AtNextStatement())
                ? Take() : Insert(Identifier, "a loop variable", "GV2033");
            if (Kind == Comma) UnexpectedComma();
            if (!boundary && Kind == Identifier && Current.Text == "in") Take();
            else Insert(Identifier, "'in' before the sequence", "GV2033");

            if (AtNextStatement())
            {
                var missing = Insert(Number, "a sequence before the next statement", "GV2033");
                return (type, item, new IntegerSyntax(null, missing, missing.Span));
            }
            var source = ParseExpression();
            if (Kind == Comma && Peek(1) == CloseParen) UnexpectedComma();
            return (type, item, source);

            // Arrays and applied types are not legal foreach annotations.
            // Skip only their tokens, including a partial suffix if the
            // following 'name in' confirms where the binding resumes.
            int InvalidAnnotationLength()
            {
                if (Kind != Identifier) return 0;
                int length;
                if (Peek(1) == OpenBracket)
                {
                    if (Peek(2) == CloseBracket) return 3;
                    length = 2;
                }
                else if (Peek(1) == Less)
                {
                    if (ScanAngles(PeekIndex(1), out int count, out var interrupted) != null) return 1 + count;
                    if (interrupted.Tokens == 0) return 0;
                    length = 1 + interrupted.Tokens;
                }
                else return 0;
                return Peek(length) == Identifier && PeekToken(length + 1).Text == "in" ? length : 0;
            }

            void UnexpectedComma()
            {
                Report("GV2033", "Unexpected ',' in a foreach header.", Current.Span);
                Take();
            }
        }

        // Retained for the earlier parser profile and its diagnostics.
        private LoopSyntax ParseLoop()
        {
            var (keyword, declaredType, item, test, increment, source, initial) = ParseLoopHeader();
            int bodyStart = Expect(OpenBrace, "'{' before the loop body").Span.End;
            var body = ImmutableArray.CreateBuilder<StatementSyntax>();
            while (true)
            {
                if (Kind == If)
                {
                    int start = Take().Span.Start;
                    Expect(OpenParen, "'(' before the test");
                    var condition = ParseCondition();
                    Expect(CloseParen, "')' after the test");
                    bool block = Kind == OpenBrace;
                    if (block) Take();
                    var exit = Kind == Identifier && Current.Text is "break" or "continue" ? Take()
                        : Insert(Identifier, "'break' or 'continue' in the loop guard", "GV2033");
                    Expect(Semicolon, "';' after the loop exit");
                    if (block) Expect(CloseBrace, "'}' after the loop exit");
                    body.Add(new LoopExitSyntax(exit, condition, SpanFrom(start)));
                }
                else if (AtVar() && !AtDeclaration()) body.Add(ParseStatement(mergedBinding: false).Run());
                else if (Kind == Identifier && Peek(1) == Dot && Peek(2) == Identifier && Peek(3) == OpenParen)
                {
                    var start = Current;
                    var expression = ParseExpression();
                    Expect(Semicolon, "';' after the call");
                    body.Add(new CallStatementSyntax(start, expression, SpanFrom(start.Span.Start)));
                }
                else break;
            }

            var target = Kind == Identifier && !AtDeclaration() ? Take()
                : Insert(Identifier, "an assignment to the accumulator before '}'", "GV2033");
            Expect(Equal, "'=' in the accumulator update");
            var previous = updateStatement;
            updateStatement = true;
            ExpressionSyntax next;
            try { next = ParseExpression(); }
            finally { updateStatement = previous; }
            if ((next is InvocationSyntax { MutKeyword: not null } ||
                 next.DescendantNodes().Any(n => n is InvocationSyntax { MutKeyword: not null })) &&
                (next is not InvocationSyntax { MutParameter: int position } call ||
                 position >= call.Arguments.Length ||
                 call.Arguments[position] is not ReferenceSyntax { Port: null } reference ||
                 reference.Name.Text != target.Text ||
                 call.DescendantNodes().Any(n => n is InvocationSyntax { MutKeyword: not null })))
                Report("GV2100", "A loop update must replace its marked accumulator.", next.Span);
            Expect(Semicolon, "';' after the accumulator update");
            Expect(CloseBrace, "'}' after one accumulator update");
            return new(item, keyword, test, increment, source, bodyStart, body.DrainToImmutable(), target, next,
                SpanFrom(keyword.Span.Start)) { DeclaredType = declaredType, Initial = initial };
        }
    }
}
