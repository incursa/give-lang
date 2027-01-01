// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

namespace Monad;

/// <summary>CLI position lookup. Lines and columns are one-based, spans are zero-based UTF-16.</summary>
internal sealed record EditorQuery(
    int Line, int Column, int Offset,
    string NodeKind, TextSpan NodeSpan,
    string? TokenKind, TextSpan? TokenSpan,
    DefinitionSite? Definition, ImmutableArray<Diagnostic> Diagnostics)
{
    // A flat wire format avoids accepting computed Span.End as input.
    private sealed record Edit(int Start, int Length, string NewText);

    public static EditorQuery Read(string file, int line, int column, string? editPath)
    {
        var tree = SyntaxTree.ParseText(Input.ReadText(file));
        if (editPath is not null)
        {
            var edits = Format.Parse<Edit[]>(File.ReadAllText(editPath));
            tree = tree.WithChanges(edits.Select(e => e is null
                ? throw new InvalidDataException("Expected a text edit object.")
                : new TextChange(new TextSpan(e.Start, e.Length), e.NewText)));
        }
        return At(tree, line, column);
    }

    internal static EditorQuery At(SyntaxTree tree, int line, int column)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(line, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);
        var text = tree.SourceText;
        int offset = text.GetOffset(line - 1, column - 1);
        var node = tree.FindNode(offset);
        var token = tree.FindToken(offset);
        bool onToken = offset >= token.Span.Start && offset < token.Span.End;
        DefinitionSite? definition = null;
        var diagnostics = tree.Diagnostics;
        if (diagnostics.IsEmpty)
        {
            var model = SemanticModel.Create(tree);
            diagnostics = model.Diagnostics;
            if (model.GetSymbolInfo(offset) is { } symbol)
            {
                var position = text.GetLinePosition(symbol.Definition.Start);
                definition = new(symbol.Name, symbol.Kind.ToString(), symbol.Definition,
                    position.Line + 1, position.Column + 1);
            }
        }
        return new(line, column, offset, node.GetType().Name, node.Span,
            onToken ? token.Kind.ToString() : null, onToken ? token.Span : null,
            definition, diagnostics);
    }
}

internal sealed record DefinitionSite(string Name, string Kind, TextSpan Span, int Line, int Column);
