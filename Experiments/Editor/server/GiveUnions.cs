// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Source declarations have the original alternative names and fields.
    // Physical layouts and case ordinals must never drive navigation.
    private sealed record UnionSite(SourceText File, TypeDeclarationSyntax Type, UnionCaseSyntax? Case)
    {
        internal SymbolInfo Symbol => Case == null
            ? new(Type.Name.Text, SymbolKind.Type, Type.Name.Span)
            : new(Case.Name.Text, SymbolKind.Function, Case.Name.Span);
    }

    private static Signature AlternativeSignature(TypeDeclarationSyntax owner, UnionCaseSyntax option) =>
        new(owner.Name.Text + "." + option.Name.Text,
            [.. option.Parameters.Select(p => p.Type.Text + " " + p.Name.Text)], owner.Name.Text);

    private sealed record UnionIndex(GivePackage? Binding, SyntaxTree Syntax,
        Dictionary<TextSpan, UnionSite> Sites, HashSet<TextSpan> Keywords);
    private UnionIndex? unionIndex;

    private UnionIndex? Alternatives()
    {
        if (!IsGive || !VerifiedGive) return null;
        if (unionIndex != null && ReferenceEquals(unionIndex.Binding, package?.Current) &&
            ReferenceEquals(unionIndex.Syntax, Tree)) return unionIndex;

        var sites = new Dictionary<TextSpan, UnionSite>();
        var keywords = new HashSet<TextSpan>();
        var types = new Dictionary<string, UnionSite?>(StringComparer.Ordinal);
        // Reuse each declaration across all its constructor calls and switch arms.
        // Only a unique, verified owner can supply a case at a use site.
        var cases = new Dictionary<(string Owner, string Name), UnionSite>();
        foreach (var item in Tree.Root.Types)
        {
            if (!item.IsUnion) continue;
            var site = new UnionSite(Source, item, null);
            types[item.Name.Text] = site;
            sites[item.Name.Span] = site;
            keywords.Add(Tree.FindToken(item.Span.Start).Span);
            IndexCases(site, local: true);
        }
        foreach (var (file, node) in OtherSources())
        {
            if (node is not TypeDeclarationSyntax { IsUnion: true } type) continue;
            var site = new UnionSite(file, type, null);
            if (types.TryAdd(type.Name.Text, site)) IndexCases(site, local: false);
            else types[type.Name.Text] = null;
        }

        if (types.Count != 0)
        {
            foreach (var node in Tree.Root.DescendantNodes())
            {
                if (node is SwitchExpressionSyntax select) keywords.Add(select.Keyword.Span);
                if (node is SwitchArmSyntax arm) Use(arm.Case, null);
                if (node is InvocationSyntax { IsMember: true, Arguments: [ReferenceSyntax { Port: null } owner, ..] } call)
                    Use(call.Name, owner.Name);
            }
        }
        return unionIndex = new(package?.Current, Tree, sites, keywords);

        void IndexCases(UnionSite owner, bool local)
        {
            foreach (var option in owner.Type.Cases)
            {
                var site = owner with { Case = option };
                cases[(owner.Type.Name.Text, option.Name.Text)] = site;
                if (local) sites[option.Name.Span] = site;
            }
        }

        void Use(SyntaxToken label, SyntaxToken? qualifier)
        {
            if (LocalTypeAt(label.Span) is not { } name ||
                types.GetValueOrDefault(name) is not { } site ||
                !cases.TryGetValue((name, label.Text), out var option)) return;
            if (qualifier != null)
            {
                if (qualifier.Text != name || LocalTypeAt(qualifier.Span) != name) return;
                sites[qualifier.Span] = site;
            }
            sites[label.Span] = option;
        }
    }

    private UnionSite? AlternativeAt(SyntaxToken token) => Alternatives()?.Sites.GetValueOrDefault(token.Span);

    // A syntactic case label can only denote an alternative. During an
    // edit there may be no verified owner. Do not consult free functions
    // or imported declarations that happen to have the same spelling.
    private bool CaseLabel(SyntaxToken token) => Tree.FindNode(token.Span.Start) switch
    {
        SwitchArmSyntax arm => arm.Case.Span == token.Span,
        UnionCaseSyntax option => option.Name.Span == token.Span,
        _ => false
    };

    private object? AlternativeLookup(SyntaxToken token, bool definition)
    {
        if (AlternativeAt(token) is not { } site) return null;
        if (definition) return GiveLocation(site.File, site.Symbol.Definition);
        string label = site.Case != null ? AlternativeSignature(site.Type, site.Case).Label :
            "union " + site.Type.Name.Text + " { " + string.Join(", ", site.Type.Cases.Select(c => c.Name.Text)) + " }";
        return Hover(token, "Give · " + label);
    }

    private TypeDeclarationSyntax? CaseQualifier(SyntaxToken token)
    {
        // During editing the unfinished dot can prevent binding. A unique
        // local declaration is sufficient to offer its named constructors.
        if (token.Kind != TokenKind.Identifier || package is { Valid: false }) return null;
        var choices = AllRecords().Where(t => t.Name.Text == token.Text).Take(2).ToArray();
        if (choices is not [{ IsUnion: true } type]) return null;
        return Editor.GetVisibleSymbols(token.Span.Start).Any(s => s.Name == token.Text &&
            s.Kind != SymbolKind.Type) ? null : type;
    }
}
