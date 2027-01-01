// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Edits are deliberately bounded and local. Imported and generated names,
    // proofs and explicit-build sources need other ownership checks.
    private bool OrdinaryGive => IsGive && VerifiedGive && package == null && !IsFrozen &&
        Tree.Root.Theorems.IsEmpty && !HasGenerics && Tree.Tokens.Length <= 8192;

    private SymbolInfo? RenameTarget(int offset)
    {
        if (!OrdinaryGive || Tree.FindToken(offset) is not { Kind: Identifier } token ||
            offset < token.Span.Start || OrdinarySymbol(token) is not { } symbol) return null;
        return Tree.FindNode(symbol.Definition.Start) switch
        {
            LetSyntax let when let.Name.Span == symbol.Definition => symbol,
            RepeatSyntax or LoopSyntax when symbol.Kind == SymbolKind.Local => symbol,
            LambdaSyntax when symbol.Kind == SymbolKind.Parameter => symbol,
            _ => null
        };
    }

    public object? PrepareRename(JsonElement position)
    {
        int offset = Offset(position);
        return RenameTarget(offset) is { } symbol
            ? new { range = Range(Tree.FindToken(offset).Span), placeholder = symbol.Name } : null;
    }

    public object Rename(JsonElement position, string name)
    {
        var symbol = RenameTarget(Offset(position)) ??
            throw new RpcError(-32803, "Choose a local, loop variable or local function in a checked standalone Give file.");
        if (name.Length > 64 || !SyntaxFacts.IsValidIdentifier(name) || name is "true" or "false" or "self")
            throw new RpcError(-32803, "Use a Give identifier of at most 64 characters.");
        if (name != symbol.Name && Tree.Tokens.Any(t => t.Kind == Identifier && t.Text == name))
            throw new RpcError(-32803, "Choose a fresh name. This identifier already occurs in the document.");

        // Match the declaration, not the spelling. This includes captured
        // reads and loop-header uses but excludes strings and sibling scopes.
        var changes = new List<TextChange>();
        var tokens = Tree.Tokens;
        var changed = new HashSet<int>();
        for (int i = 0; i < tokens.Length; ++i)
        {
            var token = tokens[i];
            if (token.Kind != Identifier || token.Text != symbol.Name || OrdinarySymbol(token) != symbol) continue;
            if (changes.Count >= 512) throw new RpcError(-32803, "Rename is limited to 512 occurrences.");
            changes.Add(new(token.Span, name));
            changed.Add(i);
        }
        // Recheck the exact candidate and its binding identities. A contextual
        // spelling can parse differently even when the new name is fresh.
        var candidate = new Document(uri, version, Source.WithChanges(changes).Text, Selection, Manifest);
        var next = candidate.Tree.Tokens;
        var invalid = new RpcError(-32803, "This rename would change binding or invalidate the program. Choose another name.");
        if (!candidate.OrdinaryGive || next.Length != tokens.Length || changes.Count == 0) throw invalid;
        if (!changes.Any(change => change.Span == symbol.Definition)) throw invalid;
        for (int i = 0; i < tokens.Length; ++i)
        {
            if (tokens[i].Kind != next[i].Kind || next[i].Text != (changed.Contains(i) ? name : tokens[i].Text))
                throw invalid;
            if (tokens[i].Kind != Identifier) continue;
            // A successful rebind can still redirect an untouched read. Compare
            // declaration tokens across snapshots, including unrelated scopes.
            var before = OrdinarySymbol(tokens[i]);
            var after = candidate.OrdinarySymbol(next[i]);
            if (before == null && after == null) continue;
            if (before == null || after == null || before.Kind != after.Kind ||
                after.Name != (changed.Contains(i) ? name : before.Name)) throw invalid;
            int declaration = PreviousToken(before.Definition.Start + 1);
            if (declaration < 0 || tokens[declaration].Span != before.Definition ||
                next[declaration].Span != after.Definition) throw invalid;
        }
        var edits = changes.Select(change => new { range = Range(change.Span), newText = name });
        return new { documentChanges = new[] { new { textDocument = new { uri, version }, edits } } };
    }

    // Indent lines only. Delimiters inside comments, character literals and
    // raw strings never influence depth. Leave template interiors untouched.
    public object[] FormatGive(JsonElement options)
    {
        if (!OrdinaryGive) return [];
        int width = options.GetProperty("tabSize").GetInt32();
        if (width is < 1 or > 16) return [];
        bool spaces = options.GetProperty("insertSpaces").GetBoolean();
        var edits = new List<object>();
        int line = -1, depth = 0, templates = 0;
        foreach (var token in Tree.Tokens)
        {
            if (token.Kind == EndOfFile) break;
            int row = Source.GetLinePosition(token.Span.Start).Line;
            if (templates == 0)
            {
                bool closing = token.Kind is CloseBrace or CloseParen or CloseBracket;
                if (closing) depth--;
                if (depth is < 0 or > 128) return [];
                if (row != line)
                {
                    int start = Source.GetOffset(row, 0);
                    var prefix = Source.Text.AsSpan(start, token.Span.Start - start);
                    if (prefix.Trim(" \t").IsEmpty)
                    {
                        string indent = spaces ? new string(' ', depth * width) : new string('\t', depth);
                        if (!prefix.SequenceEqual(indent))
                            edits.Add(new { range = Range(new TextSpan(start, prefix.Length)), newText = indent });
                    }
                }
                if (token.Kind is OpenBrace or OpenParen or OpenBracket) depth++;
            }
            if (token.Kind == TemplateStart) templates++;
            if (token.Kind == TemplateEnd) templates--;
            line = row;
        }
        return edits.ToArray();
    }
}
