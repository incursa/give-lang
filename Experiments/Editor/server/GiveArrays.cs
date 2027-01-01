// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    private static string? ArrayElement(string? type) =>
        type?.EndsWith("[]", StringComparison.Ordinal) == true ? type[..^2] : null;

    // A type slot spans the original name, trivia and brackets. Keep the
    // actual identifier for references and never treat a value index as a type.
    private SyntaxToken? ArraySlot(SyntaxToken token)
    {
        if (token.Kind is not (Identifier or OpenBracket or CloseBracket)) return null;
        int i = PreviousToken(token.Span.End);
        if (token.Kind == OpenBracket) i--;
        if (token.Kind == CloseBracket) i -= 2;
        if (i < 0 || Tree.Tokens.AsSpan()[i..] is not
            [{ Kind: Identifier } first, { Kind: OpenBracket }, { Kind: CloseBracket } last, ..]) return null;
        bool Here(SyntaxToken slot) => slot.Span.Start == first.Span.Start && slot.Span.End == last.Span.End;
        return Tree.FindNode(first.Span.Start) switch
        {
            FieldSyntax field when Here(field.Type) => field.Type,
            LetSyntax { DeclaredType: { } type } when Here(type) => type,
            InvocationSyntax call when Here(call.Name) => call.Name,
            FunctionSyntax fn when fn.ReturnType is { } result && Here(result) => result,
            FunctionSyntax fn => fn.ParameterTypes.FirstOrDefault(Here),
            LambdaSyntax fn => fn.ParameterTypes.FirstOrDefault(Here),
            _ => null
        };
    }

    private SymbolInfo? ArraySymbolAt(int offset)
    {
        var token = Tree.FindToken(offset);
        if (token.Kind != Identifier || token.Span.Start > offset) return null;
        if (ArraySlot(token) == null)
        {
            // An annotation is a use of the element declaration only after a
            // successful binding of this particular loop and its source.
            if (token.Text == "var" || !Statements.ItemTypes.TryGetValue(token.Span, out var header) ||
                IterationArray(header.Keyword) == null || LocalTypeAt(header.Item.Span) != token.Text) return null;
        }
        var variable = Tree.Root.Functions.FirstOrDefault(f => f.Span.Start <= offset && offset < f.Span.End)?.TypeParameter
            ?? Tree.Root.Types.FirstOrDefault(t => t.Span.Start <= offset && offset < t.Span.End)?.TypeParameter;
        if (variable?.Text == token.Text) return new(token.Text, SymbolKind.Type, variable.Span);
        var type = Tree.Root.Types.FirstOrDefault(t => t.Kind == DeclarationKind.Record && t.Name.Text == token.Text);
        return type == null ? null : Editor.GetSymbolInfo(type.Name.Span.Start);
    }

    // Compiler facts at the bracket denote the *receiver* for an array.
    // The old facts "int", "bit" and "char" describe non-array results.
    private string? IndexResult(TextSpan span)
    {
        var kind = IndexTypeAt(span);
        return ArrayElement(kind) ?? kind;
    }

    private bool InVerifiedTemplate(TextSpan span) => VerifiedGive && HasGenerics &&
        Tree.Root.Functions.Any(fn => fn.TypeParameter != null &&
            fn.Span.Start < span.Start && span.End <= fn.Span.End);

    private string? IndexDescriptionType(TextSpan span)
    {
        string? kind = IndexTypeAt(span);
        // An open library declaration can have no concrete instances or
        // several with different element types at this same source offset.
        if (!InVerifiedTemplate(span)) return kind;
        int previous = PreviousToken(span.Start);
        int open = previous >= 0 && Tree.Tokens[previous].Kind == OpenBracket
            ? Tree.Tokens[previous].Span.Start : span.Start;
        return Tree.FindNode(open) is IndexExpressionSyntax index
            ? ValueHint(index.Receiver, open).Array ?? kind : kind;
    }

    private static Signature ArrayOperation(string name, string array) => name switch
    {
        "Count" => new(name, [$"{array} items"], "int"),
        "Append" => new(name, [$"{array} items", $"{array[..^2]} value"], array),
        "ReplaceAt" => new(name, [$"{array} items", "int index", $"{array[..^2]} value"], array),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private bool ArrayIntrinsic(InvocationSyntax call) =>
        !call.IsMember && call.TypeArgument == null && call.Name.Text is "Append" or "ReplaceAt" or "Count" &&
        SymbolAt(call.Name.Span.Start) == null && !OtherSources().Any(s => s.Declaration is FunctionSyntax fn &&
            fn.Name.Text == call.Name.Text);

    private Signature? ArrayHint(InvocationSyntax call)
    {
        if (ArrayElement(call.Name.Text) != null) return VerifiedGive ? new(call.Name.Text, []) : null;
        if (!ArrayIntrinsic(call)) return null;
        if (!VerifiedGive || call.Arguments.IsEmpty)
            return call.Name.Text == "Count" ? new("Count", ["lines | T[] items"], "int") : null;
        // Source parameters stay open even when multiple callers specialize the same span.
        string? array = ValueHint(call.Arguments[0], call.Span.End).Array;
        if (array == null && LocalTypeAt(call.Name.Span) is { } result)
        {
            // Count on lines has no array binding. If the checked array
            // expression exceeds the hint budget, retain the generic signature.
            if (call.Name.Text == "Count" && result == "int") array = "T[]";
            else if (ArrayElement(result) != null) array = result;
        }
        return array == null ? null : ArrayOperation(call.Name.Text, array);
    }
}
