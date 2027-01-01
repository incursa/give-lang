// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        // "theorem" can still be a result type. Only the contextual word
        // after a typed parameter list selects the proof grammar.
        private bool AtTheorem()
        {
            if (!give || Kind != Identifier || Current.Text != "theorem" || Peek(1) != Identifier || Peek(2) != OpenParen) return false;
            int i = PeekIndex(2) + 1;
            // Parameter types can include arrays or nested generic applications.
            // Let the ordinary typed parameter parser validate their contents.
            while (tokens[i].Kind is not (CloseParen or OpenParen or OpenBrace or CloseBrace or Semicolon or EndOfFile)) i++;
            if (tokens[i].Kind != CloseParen) return false;
            do { i++; } while (tokens[i].Kind == Bad);
            return tokens[i].Text == "proves";
        }

        // The neutral expression language has no chained comparison.
        // Parse a well-formed generic call even with a missing import so
        // binding can identify the unresolved declaration at its name.
        private bool inTheorem;

        private TheoremSyntax ParseTheorem()
        {
            var keyword = Take();
            var name = Take();
            Take(); // '('
            bool previous = typed;
            typed = true;
            inTheorem = true;
            var outer = castNames;
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            var parameters = ParseList("a parameter type", () =>
            {
                types.Add(TakeType());
                return Expect(Identifier, "a parameter name after its type");
            });
            Expect(CloseParen, "')'");
            if (Current.Text == "proves") Take();
            else Insert(Identifier, "'proves'", "GV2110");
            castNames = ImmutableHashSet<string>.Empty;
            foreach (var parameter in parameters) ValueName(parameter);
            var conclusion = ParseExpression();
            Expect(OpenBrace, "'{' before the proof");

            var premises = ImmutableArray.CreateBuilder<ExpressionSyntax>();
            var steps = ImmutableArray.CreateBuilder<ExpressionSyntax>();
            while (Current.Text == "requires") Clause(premises);
            while (Current.Text == "by") Clause(steps);
            SyntaxToken? rewrite = null;
            if (Current.Text == "rewrite")
            {
                Take();
                rewrite = Current.Text == "forward" ? Take() : Insert(Identifier, "'forward' after 'rewrite'", "GV2110");
                Terminator();
            }
            if (Kind != CloseBrace)
            {
                Report("GV2110", "Expected '}' after premises, proof steps and optional 'rewrite forward;' in order.", Current.Span);
                while (Kind is not (CloseBrace or EndOfFile) && !AtType() &&
                    (Current.Text is "requires" or "by" or "rewrite" || !AtDeclaration())) Take();
            }
            Expect(CloseBrace, "'}' after the proof");
            castNames = outer;
            typed = previous;
            inTheorem = false;
            return new(keyword, name, types.DrainToImmutable(), parameters, conclusion,
                premises.DrainToImmutable(), steps.DrainToImmutable(), rewrite, SpanFrom(keyword.Span.Start));

            void Clause(ImmutableArray<ExpressionSyntax>.Builder items)
            {
                Take();
                items.Add(ParseExpression());
                Terminator();
            }

            void Terminator()
            {
                if (Kind == Semicolon) Take();
                else Insert(Semicolon, "';' after a theorem clause", "GV2110");
            }
        }
    }
}
