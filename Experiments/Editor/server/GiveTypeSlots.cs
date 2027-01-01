// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Generic syntax nodes carry a single canonical token. The lexical tape
    // still owns each identifier, including trivia around the separating comma.
    private IEnumerable<SyntaxToken> TypeNames(SyntaxToken slot)
    {
        for (int i = PreviousToken(slot.Span.Start) + 1; i < Tree.Tokens.Length; i++)
        {
            var token = Tree.Tokens[i];
            if (token.Span.Start >= slot.Span.End) break;
            if (token.Kind == Identifier) yield return token;
        }
    }

    private Dictionary<string, SymbolInfo> DeclareParameters(SyntaxToken slot, Dictionary<TextSpan, SymbolInfo> symbols)
    {
        var parameters = new Dictionary<string, SymbolInfo>(StringComparer.Ordinal);
        foreach (var name in TypeNames(slot))
        {
            var parameter = new SymbolInfo(name.Text, SymbolKind.Type, name.Span);
            symbols[name.Span] = parameter;
            if (!parameters.TryAdd(name.Text, parameter)) parameters.Remove(name.Text);
        }
        return parameters;
    }

    private static bool OwnsParameter(SyntaxToken? slot, TextSpan span) =>
        slot != null && slot.Span.Start <= span.Start && span.End <= slot.Span.End;

    private void IndexOpenSlot(SyntaxToken slot, Dictionary<string, SymbolInfo> parameters,
        Dictionary<TextSpan, SymbolInfo> symbols, SyntaxToken? call = null)
    {
        foreach (var name in TypeNames(slot))
        {
            if (!parameters.TryGetValue(name.Text, out var variable)) continue;
            symbols[name.Span] = variable;
            if (call != null) openProducts.Add(call.Span);
            else if (name.Span.Start != slot.Span.Start)
                openProducts.Add(Tree.FindToken(slot.Span.Start).Span);
        }
    }

    // Return the exclusive end of one canonical type, preserving any nested
    // applications. The comma separating siblings is outside this range.
    private static int TypeEnd(string text, int start)
    {
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '<') depth++;
            if (depth == 0 && ch is ',' or '>') return i;
            if (ch == '>') depth--;
        }
        return text.Length;
    }

    // The previous comma might also separate value arguments. Walk only a
    // named first type and its balanced angles, including shared >> and >>>.
    private (string Name, SyntaxToken Parameters, int Position)? TypePosition(int previous)
    {
        if (previous < 1) return null;
        int angle = previous;
        int position = 0;
        if (Tree.Tokens[previous].Kind == Comma)
        {
            position = 1;
            int depth = 0;
            for (angle--; angle >= 1; angle--)
            {
                var kind = Tree.Tokens[angle].Kind;
                if (kind == Less && depth == 0) break;
                if (kind == Identifier && (depth > 0 || angle == previous - 1 || Tree.Tokens[angle+1].Kind == Less)) continue;
                if (kind == Comma && depth > 0) continue;
                if (kind == Less) depth--;
                else if (kind is Greater or ShiftRight or UnsignedShiftRight) depth += Tree.Tokens[angle].Text.Length;
                else return null;
            }
        }
        if (angle < 1 || Tree.Tokens[angle].Kind != Less || angle >= 2 && Tree.Tokens[angle-2].Kind == Dot) return null;
        string name = Tree.Tokens[angle-1].Text;
        var slot = templates?.GetValueOrDefault(name)?.Declaration switch
        {
            FunctionSyntax fn => fn.TypeParameter,
            TypeDeclarationSyntax type => type.TypeParameter,
            _ => Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == name)?.TypeParameter ??
                 Tree.Root.Types.FirstOrDefault(t => t.Name.Text == name)?.TypeParameter
        };
        return slot != null && (position == 0 || slot.Text.Contains(',')) ? (name, slot, position) : null;
    }
}
