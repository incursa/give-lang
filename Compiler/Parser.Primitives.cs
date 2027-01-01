// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        // A sign can start either an operand or a binary operator. Preserve
        // (bit) - 1 when bit is a value in scope, including captured names.
        // The binder, not this lookahead, checks types and writable locals.
        private ImmutableHashSet<string> castNames = ImmutableHashSet<string>.Empty;

        private static bool CastSpelling(string text) => text is "sbyte" or "byte" or "short" or "ushort"
            or "int" or "uint" or "long" or "ulong" or "char" or "bit";

        private void ValueName(SyntaxToken token)
        {
            if (CastSpelling(token.Text)) castNames = castNames.Add(token.Text);
        }

        private bool AtCast()
        {
            if (!give || Peek(1) != Identifier || Peek(2) != CloseParen) return false;
            string name = PeekToken(1).Text;
            if (!CastSpelling(name)) return false;
            return Peek(3) switch
            {
                Minus or Plus => !castNames.Contains(name),
                Identifier or Character or Number or QuotedText or TemplateStart or Not or Tilde or OpenParen or If => true,
                _ => false
            };
        }

        private AssignmentSyntax ParseIndexedAssignment()
        {
            var name = Take();
            var access = ParseIndex(new ReferenceExpressionSyntax(new(name, null, name.Span), name.Span)).Run();
            if (access.Range != null)
                Report("GV2075", "Assign one numeric bit at a time.", access.Range.Span);
            Expect(Equal, "'=' after the local bit index");
            var value = ParseExpression();
            var updated = access with { Replacement = value, Span = SpanFrom(name.Span.Start) };
            Expect(Semicolon, "';' after the assignment");
            return new(name, updated, SpanFrom(name.Span.Start));
        }

        private async Traversal<InvocationSyntax> MemberCall(SyntaxToken operation, ArgumentSyntax receiver, int start)
        {
            bool fromEnd = give && operation.Text == "WithBit" && Kind == Caret;
            if (fromEnd) Take();
            var (args, marked, marker) = await ParseUpdateArguments(1);
            Expect(CloseParen, "')'");
            if (marker != null && !updateStatement)
                Report("GV2100", "A writable call must be a statement.", marker.Span);
            return new(false, operation, [receiver, .. args], SpanFrom(start))
                { IsMember = true, FromEnd = fromEnd, MutParameter = marked, MutKeyword = marker };
        }
    }
}
