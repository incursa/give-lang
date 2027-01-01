// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // A key clause references a field on its own declaration. Neither identifier
    // is an ordinary call or a global lookup. Cache only parse facts here, since
    // an unchanged document can outlive a failed edit to another package member.
    private sealed record KeyClause(TypeDeclarationSyntax Owner, SyntaxToken Keyword, SyntaxToken Argument);
    private Dictionary<TextSpan, KeyClause>? keyClauses;

    private Dictionary<TextSpan, KeyClause> IndexKeyClauses()
    {
        var result = new Dictionary<TextSpan, KeyClause>();
        foreach (var owner in Tree.Root.Types)
        {
            Add(owner, "equality", owner.EqualityField);
            Add(owner, "ordinal", owner.OrdinalField);
        }
        return result;

        void Add(TypeDeclarationSyntax owner, string name, SyntaxToken? key)
        {
            if (key == null) return;
            int open = PreviousToken(key.Span.Start);
            if (open < 1 || Tree.Tokens[open].Kind != OpenParen ||
                Tree.Tokens[open - 1] is not { Kind: Identifier } keyword || keyword.Text != name) return;
            var clause = new KeyClause(owner, keyword, key);
            result[keyword.Span] = result[Tree.Tokens[open].Span] = clause;
            if (!key.IsMissing) result[key.Span] = clause;
        }
    }

    private KeyClause? KeyAt(TextSpan span) =>
        (keyClauses ??= IndexKeyClauses()).GetValueOrDefault(span);

    private FieldSyntax? KeyField(KeyClause clause) =>
        VerifiedGive && clause.Owner.Fields is [{ IsPrivate: false } field] &&
        field.Name.Text == clause.Argument.Text ? field : null;

    private object? KeyLookup(KeyClause clause, SyntaxToken token, bool definition)
    {
        if (KeyField(clause) is not { } field) return null;
        bool keyword = token.Span == clause.Keyword.Span;
        if (definition) return keyword ? null : new { uri, range = Range(field.Name.Span) };
        var owner = clause.Owner.Name.Text;
        string name = $"{owner}.{field.Name.Text}";
        if (!keyword) return Hover(token, $"Give · {field.Type.Text} {name} · {clause.Keyword.Text} field");
        return Hover(token, clause.Keyword.Text == "ordinal"
            ? $"Give · Use {name} as a lossless int code for {owner}."
            : $"Give · Compare two {owner} values with == or != using {name}.");
    }

    // Test just the declared field in the user's current source set. A partial
    // argument cannot authorize suggestions from the previous valid package.
    private IEnumerable<Suggestion> KeySuggestions(KeyClause clause, TextSpan word,
        IReadOnlyDictionary<string, Document> documents)
    {
        if (clause.Owner.Fields is not [{ IsPrivate: false } field] ||
            (clause.Argument.IsMissing ? word.Length != 0 : word != clause.Argument.Span)) yield break;
        if (KeyField(clause) == null)
        {
            if (Tree.Tokens.Length > 8192 || Source.Text.Length > 65536) yield break;
            string text = Source.Text[..word.Start] + field.Name.Text + Source.Text[word.End..];
            var candidate = CompletionPreview(text, documents);
            if (candidate == null || candidate.KeyAt(clause.Keyword.Span) is not { } repaired ||
                candidate.KeyField(repaired) == null || repaired.Argument.Span.Start != word.Start) yield break;
        }
        yield return new(field.Name.Text, ItemKind.Field, $"{field.Type.Text} · {clause.Owner.Name.Text} field");
    }
}
