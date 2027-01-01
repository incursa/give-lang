// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>
/// Replace Give expressions first, then edit token and trivia spellings on the resulting tape.
/// Return null to keep an item. Lexical edits produce a parsed snapshot and must preserve
/// token kinds and boundaries. Use WithChanges for unrestricted text or recovery edits.
/// </summary>
public abstract class SyntaxRewriter
{
    protected virtual GiveSyntax.Expression? RewriteExpression(SyntaxOccurrence site) => null;
    protected virtual string? RewriteToken(SyntaxToken token) => null;
    protected virtual string? RewriteTrivia(SyntaxTrivia trivia) => null;

    public SyntaxTree Rewrite(SyntaxTree tree, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        cancellationToken.ThrowIfCancellationRequested();
        var result = tree.IsGive ? tree.RewriteExpressions(RewriteExpression, cancellationToken) : tree;
        var changes = new List<TextChange>();
        var spellings = new Dictionary<int, string>();
        for (int i = 0; i < result.Tokens.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = result.Tokens[i];
            foreach (var trivia in token.LeadingTrivia)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RewriteTrivia(trivia) is { } text && text != trivia.Text)
                    changes.Add(new(trivia.Span, text));
            }
            if (RewriteToken(token) is { } spelling && spelling != token.Text)
            {
                changes.Add(new(token.Span, spelling));
                spellings.Add(i, spelling);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (changes.Count == 0) return result;
        var updated = result.WithChanges(changes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // Reject a changed tokenization even if the result would happen to parse.
        // A removed gap can join two names or turn two operators into a comment.
        if (updated.Tokens.Length != result.Tokens.Length) throw BoundaryError();
        for (int i = 0; i < updated.Tokens.Length; i++)
        {
            var original = result.Tokens[i];
            var token = updated.Tokens[i];
            if (token.Kind != original.Kind || token.Text != spellings.GetValueOrDefault(i, original.Text))
                throw BoundaryError();
        }
        if (result.Diagnostics.IsEmpty && !updated.Diagnostics.IsEmpty)
            throw new ArgumentException("The lexical rewrite introduced a syntax error.");
        // A contextual spelling can turn a group into a cast while every
        // token keeps its kind and the new program parses without errors.
        if (result.Diagnostics.IsEmpty && spellings.Count != 0 &&
            !Shape(result).SequenceEqual(Shape(updated)))
            throw new ArgumentException("The lexical rewrite changed the syntax structure.");
        return updated;

        IEnumerable<(Type, int)> Shape(SyntaxTree snapshot)
        {
            foreach (var site in snapshot.RootOccurrence.DescendantsAndSelf())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return (site.Node.GetType(), site.Index);
            }
        }

        static ArgumentException BoundaryError() => new("The rewrite changed token kinds or boundaries.");
    }
}
