// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        private bool updateStatement;
        private int argumentDepth;

        // The marker is contextual and belongs to this occurrence. Ordinary
        // uses of a variable named mut remain ordinary references.
        private async Traversal<(ImmutableArray<ArgumentSyntax> Arguments, int? Position, SyntaxToken? Keyword)>
            ParseUpdateArguments(int first)
        {
            int ordinal = first;
            int? marked = null;
            SyntaxToken? marker = null;
            argumentDepth++;
            var arguments = await ParseItems<ArgumentSyntax>("an argument", null, Item, allowTrailingComma: true);
            argumentDepth--;
            return (arguments, marked, marker);

            async Traversal<ArgumentSyntax> Item()
            {
                int position = ordinal++;
                if (!give || !typed || Kind != Identifier || Current.Text != "mut" || Peek(1) != Identifier)
                    return await ParseArgument();
                var keyword = Take();
                var argument = await ParseArgument();
                if (argument is not ReferenceSyntax { Port: null } reference || reference.Name.IsMissing)
                {
                    Report("GV2100", "A writable argument must be one bare local name.", keyword.Span);
                    return argument;
                }
                if (marker != null)
                    Report("GV2100", "A call has one writable argument.", keyword.Span);
                else
                {
                    marked = position;
                    marker = keyword;
                }
                return reference;
            }
        }

        private StatementSyntax ParseMarkedReceiverStatement()
        {
            var marker = Take();
            int start = marker.Span.Start;
            var prior = updateStatement;
            updateStatement = true;
            ExpressionSyntax expression;
            try { expression = ParseExpression(); }
            finally { updateStatement = prior; }
            Expect(Semicolon, "';' after the update call");
            if (expression is not InvocationSyntax { IsMember: true, Arguments: [ReferenceSyntax { Port: null }, ..] } call)
            {
                Report("GV2100", "A writable receiver must be one local member call.", marker.Span);
                return new CallStatementSyntax(marker, expression, SpanFrom(start));
            }
            if (call.MutKeyword != null)
                Report("GV2100", "A call has one writable argument.", marker.Span);
            if (call.DescendantNodes().Any(n => n is InvocationSyntax { MutKeyword: not null }))
                Report("GV2100", "A writable call cannot contain another writable call.", call.Span);
            call = call with
            {
                MutParameter = 0, MutKeyword = marker,
                Span = TextSpan.FromBounds(start, call.Span.End)
            };
            return new AssignmentSyntax(((ReferenceSyntax)call.Arguments[0]).Name, call, SpanFrom(start));
        }

        private StatementSyntax ParseUpdateCallStatement()
        {
            var first = Current;
            int start = first.Span.Start;
            var prior = updateStatement;
            updateStatement = true;
            ExpressionSyntax expression;
            try { expression = ParseExpression(); }
            finally { updateStatement = prior; }
            Expect(Semicolon, "';' after the call");
            var span = SpanFrom(start);
            if (expression is InvocationSyntax { MutParameter: int position } call &&
                position < call.Arguments.Length &&
                call.Arguments[position] is ReferenceSyntax { Port: null } target)
            {
                if (call.DescendantNodes().Any(n => n is InvocationSyntax { MutKeyword: not null }))
                    Report("GV2100", "A writable call cannot contain another writable call.", call.Span);
                return new AssignmentSyntax(target.Name, call, span);
            }
            if (expression.DescendantNodes().Any(n => n is InvocationSyntax { MutKeyword: not null }))
                Report("GV2100", "A writable call must be a statement.", expression.Span);
            if (expression is InvocationSyntax { IsMember: true })
                return new CallStatementSyntax(first, expression, span);
            if (expression is InvocationSyntax free)
                Report("GV2100", "A helper call statement needs mut before one bare writable argument.", free.Name.Span);
            else Report("MS2003", "Expected a marked update call statement.", expression.Span);
            return new CallStatementSyntax(first, expression, span);
        }
    }
}
