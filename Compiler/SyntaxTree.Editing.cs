// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public sealed partial class SyntaxTree
{
    /// <summary>
    /// Replace just this occurrence in a Give tree. Constructed trees stay constructed.
    /// Parsed trees keep every character outside the selected span, including leading trivia.
    /// </summary>
    public SyntaxTree ReplaceExpression(SyntaxOccurrence occurrence, GiveSyntax.Expression replacement)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(replacement);
        if (!ReferenceEquals(occurrence.Tree, this) || !IsGive)
            throw new ArgumentException("Expected an expression in this Give snapshot.", nameof(occurrence));
        // FindOccurrence returns the innermost node, while navigating from a call
        // first reaches an argument slot. Both can designate the same expression.
        if (occurrence is { Node: ReferenceSyntax, Parent.Node: ReferenceExpressionSyntax })
            occurrence = occurrence.Parent;
        else if (occurrence.Node is ComputedArgumentSyntax)
            occurrence = occurrence.Children().Single();
        if (!IsExpression(occurrence))
            throw new ArgumentException("Expected an expression in this Give snapshot.", nameof(occurrence));
        return RewriteExpressions(site => site.Equals(occurrence) ? replacement : null);
    }

    /// <summary>
    /// Visit expression slots in preorder. Return null to keep a slot and examine its children.
    /// A replacement owns its entire subtree. No edit is published until all replacements succeed.
    /// </summary>
    public SyntaxTree RewriteExpressions(Func<SyntaxOccurrence, GiveSyntax.Expression?> rewrite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rewrite);
        if (!IsGive) throw new InvalidOperationException("Expression construction requires a Give document.");
        var edits = new List<(SyntaxOccurrence Site, GiveSyntax.Expression Value)>();
        int end = 0;
        foreach (var site in RootOccurrence.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (site.Node.Span.Start < end || !IsExpression(site) || rewrite(site) is not { } value) continue;
            edits.Add((site, value));
            end = site.Node.Span.End;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (edits.Count == 0) return this;

        if (Construction != null)
        {
            // The writer records only supplied expressions. A group inserted by
            // the writer denotes the same input slot as its enclosed expression.
            var slots = ExpressionSpans.Select(item => item.Span).ToHashSet();
            var replacements = new Dictionary<TextSpan, GiveSyntax.Expression>();
            foreach (var (site, value) in edits)
            {
                var node = site.Node;
                while (!slots.Contains(node.Span) && node is ParenthesizedExpressionSyntax group) node = group.Expression;
                if (!slots.Contains(node.Span)) throw new ArgumentException("Expected a supplied expression.");
                replacements.Add(node.Span, value);
            }
            int i = 0;
            var revised = Construction.RewriteExpressions(node =>
            {
                var (span, triviaStart) = ExpressionSpans[i++];
                if (!replacements.TryGetValue(span, out var replacement) || ReferenceEquals(replacement, node))
                    return node;
                // A composite and its leftmost child can both contribute trivia
                // before the first token. A positioned edit starts at that token.
                if (triviaStart == span.Start) return replacement;
                ArgumentNullException.ThrowIfNull(replacement.LeadingTrivia);
                var prefix = SourceText.Text[triviaStart..span.Start];
                return replacement with { LeadingTrivia = prefix + replacement.LeadingTrivia };
            }, cancellationToken);
            var result = revised.ToSyntaxTree(SourceText.Path);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        var changes = new List<TextChange>(edits.Count);
        foreach (var (site, value) in edits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var span = site.Node.Span;
            var replacement = site.Parent?.Node is UnaryExpressionSyntax { Operator.Kind: TokenKind.Minus } &&
                value is GiveSyntax.Number ? new GiveSyntax.Group(value) : value;
            // Contextual operators are identifiers in cast lookahead, even
            // when the grouped name is a value in scope.
            bool CanStartCastOperand(int end) => FindToken(end) is
                { Kind: TokenKind.Plus or TokenKind.Minus } or
                { Kind: TokenKind.Identifier, Text: "is" or "switch" };
            if (replacement is GiveSyntax.Name && site.Parent?.Node is ParenthesizedExpressionSyntax group &&
                CanStartCastOperand(group.Span.End))
                replacement = new GiveSyntax.Group(replacement);
            var text = GiveSyntax.Render(replacement, MinimumPrecedence(site), CanStartCastOperand(span.End));
            // A value named bit can turn (bit)-1 into subtraction. Keep the
            // cast even when the sign follows comments on the replacement.
            if (site.Parent?.Node is UnaryExpressionSyntax { Operator.Kind: TokenKind.Identifier } &&
                Lexer.LexGive(text).Tokens[0].Kind is TokenKind.Plus or TokenKind.Minus)
                text = "(" + text + ")";
            // For example, replacing the entire group in return(n) with x must
            // introduce a boundary between return and x.
            var source = SourceText.Text;
            if (span.Start > 0 && Joins(source[span.Start - 1], text[0])) text = " " + text;
            if (span.End < source.Length && Joins(text[^1], source[span.End])) text += " ";
            changes.Add(new(span, text));
        }
        var changed = WithChanges(changes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (Diagnostics.IsEmpty && !changed.Diagnostics.IsEmpty)
            throw new ArgumentException("The replacement does not form valid Give syntax in this context.", nameof(rewrite));
        return changed;

        static bool Joins(char a, char b) =>
            SyntaxFacts.IsIdentifierPartCharacter(a) && SyntaxFacts.IsIdentifierPartCharacter(b) ||
            a == '/' && b is '/' or '*';
    }

    private static bool IsExpression(SyntaxOccurrence site) => site.Node.Span.Length != 0 && site.Node switch
    {
        TextLiteralSyntax { Token.Kind: TokenKind.TemplateText } or InterpolationSyntax => false,
        ExpressionSyntax => true,
        ReferenceSyntax => site.Parent?.Node is not ReferenceExpressionSyntax,
        _ => false
    };

    private static int MinimumPrecedence(SyntaxOccurrence site)
    {
        var parent = site.Parent;
        if (parent?.Node is ComputedArgumentSyntax) parent = parent.Parent;
        switch (parent?.Node)
        {
            case BinaryExpressionSyntax binary:
                int rank = SyntaxFacts.BinaryPrecedence(binary.Operator.Kind);
                return rank == 4 || site.Index == 1 ? rank + 1 : rank;
            case UnaryExpressionSyntax: return 11;
            case InvocationSyntax { IsMember: true } call when call.Arguments[0].Span == site.Node.Span:
            case FieldExpressionSyntax:
            case SwitchExpressionSyntax:
            case IndexExpressionSyntax index when index.Receiver.Span == site.Node.Span:
                return 12;
            case ConditionSyntax { Less: not null }:
            case TypeTestExpressionSyntax:
                return 5;
            default: return 1;
        }
    }
}
