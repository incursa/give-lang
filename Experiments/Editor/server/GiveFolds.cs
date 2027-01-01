// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private Signature? FoldHint(InvocationSyntax call)
    {
        if (call.IsMember || call.Name.Text is not ("Fold" or "FoldBytes") ||
            !VerifiedGive || LocalTypeAt(call.Name.Span) is not { } state) return null;
        return new(call.Name.Text, [call.Name.Text == "Fold" ? "int count" : "bytes input",
            $"{state} seed", $"({state}, int) → {state} step"], state);
    }

    // A step is a function reference without call parentheses. Index only
    // the third argument. A peer edit can invalidate the call without
    // changing these syntax sites, so recheck the binding on every lookup.
    private Dictionary<TextSpan, InvocationSyntax>? foldSteps;
    private Dictionary<TextSpan, InvocationSyntax> IndexFoldSteps()
    {
        var result = new Dictionary<TextSpan, InvocationSyntax>();
        if (Source.Text.Contains("Fold", StringComparison.Ordinal))
            foreach (var node in Tree.Root.DescendantNodes())
                if (node is InvocationSyntax { IsMember: false, Name.Text: "Fold" or "FoldBytes",
                    Arguments: [_, _, ReferenceSyntax { Port: null } step] } call)
                    result[step.Name.Span] = call;
        return result;
    }

    private bool TryFoldStep(int offset, out SymbolInfo? symbol)
    {
        symbol = null;
        if (!VerifiedGive || (foldSteps ??= IndexFoldSteps()).Count == 0) return false;
        var token = Tree.FindToken(offset);
        if (token.Span.Start > offset || !foldSteps.TryGetValue(token.Span, out var call) ||
            LocalTypeAt(call.Name.Span) == null) return false;
        // Imported functions have foreign offsets. Leave them to ImportAt.
        var fn = Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == token.Text);
        if (fn != null) symbol = new(token.Text, SymbolKind.Function, fn.Name.Span);
        return true;
    }
}
