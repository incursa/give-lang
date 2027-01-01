// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    private bool? usesUpdates;
    private bool HasUpdates => IsGive && (usesUpdates ??= Tree.Root.UsesUpdates);

    // Keep source slots on the original snapshot. The implicit return in the
    // executable representation is never an editor result or a completion.
    private sealed class UpdateSites
    {
        public Dictionary<TextSpan, FunctionSyntax> Declarations { get; } = [];
        public Dictionary<TextSpan, InvocationSyntax> Calls { get; } = [];
        public Dictionary<TextSpan, SymbolInfo> Writes { get; } = [];
        public SortedDictionary<int, (TextSpan Span, bool Write)> Tokens { get; } = [];
        public void Mark(SyntaxToken token, bool write = false) => Tokens[token.Span.Start] = (token.Span, write);
    }

    private UpdateSites? updateSites;
    private UpdateSites Updates => updateSites ??= IndexUpdates();

    private UpdateSites IndexUpdates()
    {
        var sites = new UpdateSites();
        foreach (var fn in Tree.Root.Functions.Concat(Tree.Root.Types.SelectMany(t => t.Members)))
        {
            SyntaxToken? place = null;
            if (fn.MutKeyword is { } marker && fn.MutParameter is int p && (uint)p < (uint)fn.Parameters.Length)
            {
                place = fn.Parameters[p];
                sites.Declarations[fn.Name.Span] = sites.Declarations[marker.Span] = fn;
                sites.Mark(marker);
                if (fn.ReturnType is { } result)
                {
                    sites.Declarations[result.Span] = fn;
                    sites.Mark(result);
                }
            }
            foreach (var node in fn.DescendantNodes())
            {
                if (node is InvocationSyntax { MutKeyword: { } keyword } call)
                {
                    sites.Calls[keyword.Span] = call;
                    sites.Mark(keyword);
                }
                var write = node switch { AssignmentSyntax a => a.Name, LoopSyntax l => l.Target, _ => null };
                if (write == null) continue;
                // The lexical model indexes ordinary writes only for locals.
                // A verified update body can also reassign its marked parameter.
                if (VerifiedGive && place != null && place.Text == write.Text &&
                    Editor.GetSymbolInfo(place.Span.Start) is { Kind: SymbolKind.Parameter } parameter &&
                    parameter.Definition == place.Span && Editor.GetSymbolInfo(write.Span.Start) is not { Kind: SymbolKind.Local })
                    sites.Writes[write.Span] = parameter;
                if (node is AssignmentSyntax { Expression: InvocationSyntax { MutKeyword: not null } } or
                    LoopSyntax { Update: InvocationSyntax { MutKeyword: not null } } || sites.Writes.ContainsKey(write.Span))
                    sites.Mark(write, write: true);
            }
        }
        return sites;
    }

    private SymbolInfo? UpdateSymbol(int offset)
    {
        if (!HasUpdates || !VerifiedGive) return null;
        var token = Tree.FindToken(offset);
        if (offset < token.Span.Start || token.Kind != Identifier) return null;
        if (Updates.Writes.TryGetValue(token.Span, out var written)) return written;
        if (Updates.Declarations.TryGetValue(token.Span, out var declaration) && declaration.Name.Span == token.Span)
            return new(token.Text, SymbolKind.Function, token.Span);
        if (Tree.FindNode(offset) is InvocationSyntax { IsMember: true, MutParameter: not null } call &&
            token.Span == call.Name.Span && GiveReceiver(PreviousToken(token.Span.Start)) is { } owner &&
            Tree.Root.Types.Any(t => ReferenceEquals(t, owner)) && GiveMethod(owner, token) is { } method)
            return new(method.Name.Text, SymbolKind.Function, method.Name.Span);
        return null;
    }

    private object? UpdateLookup(SyntaxToken token, bool definition)
    {
        if (!HasUpdates || !VerifiedGive) return null;
        if (Updates.Declarations.TryGetValue(token.Span, out var fn))
            return definition ? GiveLocation(Source, fn.Name) : Hover(token, "Give · " + MemberSignature(fn).Label);
        if (Updates.Calls.GetValueOrDefault(token.Span) is not { MutParameter: int p } call ||
            (uint)p >= (uint)call.Arguments.Length || call.Arguments[p] is not ReferenceSyntax place) return null;
        if (definition)
            return SymbolAt(place.Name.Span.Start) is { } target ? GiveLocation(Source, target.Definition) : null;
        return Hover(token, $"Give · mut {place.Name.Text} · Replace this binding. Other arguments read the previous value.");
    }

    private bool WritableParameter(SymbolInfo symbol) =>
        HasUpdates && symbol.Kind == SymbolKind.Parameter && Tree.FindNode(symbol.Definition.Start) is FunctionSyntax { MutParameter: int i } fn &&
        (uint)i < (uint)fn.Parameters.Length && fn.Parameters[i].Span == symbol.Definition;

    private IEnumerable<Suggestion> WritablePlaces(InvocationSyntax call, int offset)
    {
        // Writable arguments do not convert. Narrow by the checked place
        // only when that exact source snapshot and both types are known.
        string? TypeOf(SymbolInfo s) => s.Kind == SymbolKind.Local ? LocalTypeAt(s.Definition) : GiveDetail(s);
        string? expected = null;
        if (VerifiedGive && call.MutParameter is int p && (uint)p < (uint)call.Arguments.Length)
        {
            if (CallBinding(call) is { } fact && fact.Arguments.Length == call.Arguments.Length)
                expected = fact.Arguments[p].ParameterType;
            else if (call.Arguments[p] is ReferenceSyntax place && SymbolAt(place.Name.Span.Start) is { } bound)
                expected = TypeOf(bound);
        }
        bool alias = StringIsAlias;
        string Canonical(string type) => alias ? type switch { "string" => "text", "string[]" => "text[]", _ => type } : type;

        foreach (var symbol in Editor.GetVisibleSymbols(offset))
        {
            if (!WritableParameter(symbol) &&
                !(symbol.Kind == SymbolKind.Local && Tree.FindNode(symbol.Definition.Start) is LetSyntax)) continue;
            if (expected != null && TypeOf(symbol) is { } actual && Canonical(actual) != Canonical(expected)) continue;
            string type = GiveDetail(symbol);
            if (type != "view") yield return new(symbol.Name, ItemKind.Variable, type);
        }
    }
}
