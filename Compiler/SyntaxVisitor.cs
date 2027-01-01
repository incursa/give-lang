// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>
/// Walk a snapshot in source order. The node events follow the structural tree.
/// The lexical events follow the original token tape, including skipped input,
/// header tokens and EOF. Missing tokens have their own zero-width events.
/// </summary>
public abstract class SyntaxVisitor
{
    protected virtual void EnterNode(SyntaxOccurrence occurrence) { }
    protected virtual void LeaveNode(SyntaxOccurrence occurrence) { }
    protected virtual void VisitToken(SyntaxToken token) { }
    protected virtual void VisitTrivia(SyntaxTrivia trivia) { }
    protected virtual void VisitMissingToken(SyntaxToken token) { }

    public void Visit(SyntaxTree tree, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        int tokenIndex = 0, triviaIndex = 0, missingIndex = 0;
        SyntaxOccurrence? open = null;
        foreach (var occurrence in tree.RootOccurrence.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (!ReferenceEquals(open, occurrence.Parent)) Close();
            EmitBefore(occurrence.Node.Span.Start);
            EnterNode(occurrence);
            open = occurrence;
        }
        while (open != null) Close();
        cancellationToken.ThrowIfCancellationRequested();

        void Close()
        {
            var current = open!;
            EmitBefore(current.Node.Span.End, includeEnd: current.Parent == null);
            LeaveNode(current);
            open = current.Parent;
        }

        // A missing delimiter can precede the next token's leading line break.
        // Merge the three sequences without manufacturing text for a missing token.
        void EmitBefore(int position, bool includeEnd = false)
        {
            while (tokenIndex < tree.Tokens.Length || missingIndex < tree.MissingTokens.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var token = tokenIndex < tree.Tokens.Length ? tree.Tokens[tokenIndex] : null;
                var trivia = token != null && triviaIndex < token.LeadingTrivia.Length
                    ? token.LeadingTrivia[triviaIndex] : null;
                int next = trivia?.Span.Start ?? token?.Span.Start ?? int.MaxValue;
                if (missingIndex < tree.MissingTokens.Length && tree.MissingTokens[missingIndex].Span.Start <= next)
                {
                    int at = tree.MissingTokens[missingIndex].Span.Start;
                    if (at > position || at == position && !includeEnd) return;
                    VisitMissingToken(tree.MissingTokens[missingIndex++]);
                }
                else if (next > position || next == position && !includeEnd) return;
                else if (trivia != null)
                {
                    VisitTrivia(trivia);
                    triviaIndex++;
                }
                else
                {
                    VisitToken(token!);
                    tokenIndex++;
                    triviaIndex = 0;
                }
            }
        }
    }
}
