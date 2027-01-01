// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    private IEnumerable<Suggestion> RecordMembers(TypeDeclarationSyntax owner, int offset, SyntaxToken next,
        FunctionSyntax? fn = null, bool self = false, bool receiverUpdate = false, bool statement = false)
    {
        if (owner.IsUnion) yield break;
        if (!receiverUpdate)
            foreach (var declaration in Lineage(owner))
            foreach (var field in declaration.Fields)
                yield return new(field.Name.Text, ItemKind.Field, $"{field.Type.Text.TrimStart('#')} · {declaration.Name.Text} field");
        foreach (var method in GiveMethods(owner, offset).Where(m => !self || m != fn))
            if (receiverUpdate ? method.MutParameter == 0 : method.MutParameter == null ||
                method.MutParameter > 0 && statement)
                yield return new(method.Name.Text, ItemKind.Function, MemberSignature(method).Label);
        if (!receiverUpdate)
            foreach (var item in ContractSuggestions(owner, next)) yield return item;
    }

    private const string CaptureName = "giveCompletionReceiver";
    private const string ReceiverCapture = "var " + CaptureName + " =";
    private static string Placeholder(string? type) => type switch
    {
        "bool" => "false", "char" => "'a'", "text" or "string" => "\"\"", _ => "0"
    };

    // One speculative check per completion, never a search through
    // candidate names. Bind the receiver in the current scope without the
    // unfinished selector. The temporary binding publishes no diagnostics,
    // definitions, Run entry or changes to the actual package.
    private IEnumerable<Suggestion> UnfinishedMembers(int dot, TextSpan word,
        IReadOnlyDictionary<string, Document> documents)
    {
        var tokens = Tree.Tokens;
        if (IsFrozen || tokens[dot - 1].Kind is not (CloseParen or CloseBracket or Identifier) ||
            tokens.Length > 8192 || Source.Text.Length > 65536) return [];
        int next = dot + 1 + (word.Length == 0 ? 0 : 1);
        if (next >= tokens.Length) return [];
        if (tokens[dot - 1].Kind == Identifier &&
            (OpenProjection(dot, word, tokens[next].Kind) ?? ImportedProjection(dot, tokens[next].Kind)) is { } field)
            return CheckReceiver(Source.Text[..word.Start] + field + Source.Text[word.End..],
                tokens[dot - 1].Span.End, documents, new TextSpan(word.Start, field.Length));
        if (tokens[next].Kind is not (Semicolon or CloseBrace or EndOfFile or Comma or CloseParen)) return [];

        int start = dot - 1;
        while (start > 0 && tokens[start].Kind is not (Equal or Return or Semicolon or OpenBrace or CloseBrace))
            start--;
        if (tokens[start].Kind is not (Return or Equal)) return [];
        if (tokens[next].Kind is Comma or CloseParen)
            return UnfinishedArgument(start, dot, word, documents);
        int end = tokens[dot - 1].Span.End;
        string text = Source.Text;
        string tail = tokens[next].Kind switch { EndOfFile => ";}", CloseBrace => ";", _ => "" };
        // For an annotated initializer or return, check the receiver in a
        // fresh local first. A neutral scalar keeps the declared type and
        // all subsequent statements in the check. No edit is returned.
        var head = tokens[start].Span;
        string? expected = null;
        if (tokens[start].Kind == Return)
            expected = Tree.Root.Functions.FirstOrDefault(f =>
                f.Span.Start <= head.Start && head.Start < f.Span.End)?.ReturnType?.Text;
        else if (start > 0 && Tree.FindNode(tokens[start - 1].Span.Start) is LetSyntax { DeclaredType: { } type } let &&
            let.Name.Span == tokens[start - 1].Span)
        {
            expected = type.Text;
            head = new(type.Span.Start, head.End - type.Span.Start);
        }
        if (expected != null)
        {
            if (tokens.Any(t => t.Text == CaptureName)) return [];
            string result = Placeholder(expected);
            tail = "; " + text[head.Start..head.End] + " " + result + tail;
            text = text[..head.Start] + ReceiverCapture + text[head.End..tokens[dot].Span.Start] + tail + text[word.End..];
            end += ReceiverCapture.Length - head.Length;
        }
        else text = text[..tokens[dot].Span.Start] + tail + text[word.End..];
        return CheckReceiver(text, end, documents);
    }

    // Open helpers cannot take the temporary let used for ordinary expressions.
    // Fill one selector in place, keeping the guard, receiver and both branches.
    // This only builds a probe. The checked receiver owns the actual suggestions.
    private string? OpenProjection(int dot, TextSpan word, TokenKind next)
    {
        var name = Tree.Tokens[dot - 1];
        if (!HasGenerics || dot < 2 ||
            Tree.Root.Functions.FirstOrDefault(f => f.TypeParameter != null &&
                f.Span.Start < name.Span.Start && word.End <= f.Span.End) is not { TypeParameter: { } variable } fn ||
            variable.Text.Contains(',') || SymbolAt(name.Span.Start) is not { } symbol) return null;
        var product = Tree.FindNode(symbol.Definition.Start) switch
        {
            FunctionSyntax when symbol.Kind == SymbolKind.Parameter => GiveDetail(symbol),
            LetSyntax { Expression: InvocationSyntax { TypeArgument: { } arg } call } => $"{call.Name.Text}<{arg.Text}>",
            _ => null
        };
        if (product == null) return null;
        var owner = Tree.Root.Types.FirstOrDefault(t => t.TypeParameter != null &&
            product == $"{t.Name.Text}<{variable.Text}>");
        if (owner?.TypeParameter == null) return null;

        var before = Tree.Tokens[dot - 2];
        string? expected = next switch
        {
            CloseBracket or Plus or Minus => "int",
            CloseParen when before.Text == "in" => variable.Text + "[]",
            Semicolon when before.Kind == Return => fn.ReturnType?.Text,
            _ => null
        };
        if (next is Comma or CloseParen && before.Kind is OpenParen or Comma &&
            InvocationAt(dot - 2) is ({ TypeArgument: { } argument } ctor, var index) &&
            Tree.Root.Types.FirstOrDefault(t => t.Name.Text == ctor.Name.Text) is { TypeParameter: { } param } target &&
            index < target.Fields.Length)
            expected = ApplyArgument(target.Fields[index].Type.Text, param.Text, argument.Text);

        if (word.Length == 0 && expected == null && next != OpenBracket) return null;
        var source = Source.Text;
        string prefix = source[word.Start..word.End];
        var field = owner.Fields.FirstOrDefault(f => f.Name.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            (next != OpenBracket || ArrayElement(f.Type.Text) != null) &&
            (expected == null || ApplyArgument(f.Type.Text, owner.TypeParameter.Text, variable.Text) == expected));
        return field?.Name.Text;
    }

    // The parser may not recognize the enclosing helper until imports bind.
    // A single other array projection in this buffer can supply the missing
    // token for the check. Never consult stale bindings or enumerate guesses.
    private string? ImportedProjection(int dot, TokenKind next)
    {
        var tape = Tree.Tokens;
        bool ArraySite(int i) => i >= 2 && (tape[i - 2].Text == "in" ||
            i >= 3 && tape[i - 2].Kind == OpenParen && tape[i - 3].Text == "Count");
        if (package == null || Tree.Diagnostics.IsEmpty || next != CloseParen || !ArraySite(dot) ||
            Tree.Root.Functions.Any(f => f.TypeParameter == null &&
                f.Span.Start < tape[dot].Span.Start && tape[dot].Span.End <= f.Span.End)) return null;
        string? field = null;
        for (int i = 2; i + 2 < tape.Length; i++)
        {
            if (i == dot || tape[i].Kind != Dot || tape[i - 1].Kind != Identifier ||
                tape[i + 1].Kind != Identifier || tape[i + 2].Kind != CloseParen || !ArraySite(i)) continue;
            if (field != null && field != tape[i + 1].Text) return null;
            field = tape[i + 1].Text;
        }
        return field;
    }

    private Document? CompletionPreview(string text, IReadOnlyDictionary<string, Document> documents)
    {
        var preview = package?.CompletionCopy();
        if (package != null && preview == null) return null;
        var candidate = new Document(uri, version, text, Selection, Manifest, preview);
        if (preview != null)
        {
            var copies = preview.Members.ToDictionary(path => path, path => documents[path]);
            copies[uri] = candidate;
            if (copies.Values.Sum(d => d.Source.Text.Length) > 131072) return null;
            preview.Check(copies, uri);
            candidate = copies[uri];
        }
        return candidate.VerifiedGive && !candidate.IsFrozen ? candidate : null;
    }

    private IEnumerable<Suggestion> CheckReceiver(string text, int end, IReadOnlyDictionary<string, Document> documents,
        TextSpan? projection = null)
    {
        if (CompletionPreview(text, documents) is not { } candidate) return [];
        var tree = candidate.Tree;
        var last = tree.FindToken(end - 1);
        if (last.Span.End != end) return [];
        var node = tree.FindNode(end - 1);
        if (projection is { } slot && (node is not ReferenceSyntax { Port: { } field } use ||
            use.Name.Span != last.Span || field.Span != slot || !candidate.InVerifiedTemplate(slot))) return [];
        var receiver = candidate.ValueHint(node, last.Span.Start);
        if (receiver.Word is { } word) return [new("WithBit", ItemKind.Function, WithBitHint(word).Label)];
        return receiver.Owner is { } owner ? candidate.RecordMembers(owner, end, tree.FindToken(end)) : [];
    }
}
