// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private bool ProofOnly => !Tree.Root.Theorems.IsEmpty && Tree.Root.Types.IsEmpty &&
        Tree.Root.Functions.All(f => f.TypeParameter != null);

    private ImmutableArray<Diagnostic> BindTheorems()
    {
        try
        {
            // Colocated template bodies must pass their ordinary checks too.
            if (Tree.Root.Functions.IsEmpty) _ = new GiveTheorems([Source]);
            else _ = new GivePackage([Source]);
            return [];
        }
        catch (InvalidDataException error) when (error.InnerException is GiveSourceError local)
        {
            return [local.Issue];
        }
        catch (InvalidDataException error)
        {
            return [new("GVEDITOR", error.Message, Tree.Root.Theorems[0].Name.Span)];
        }
    }

    private bool InTheorem(int offset) => IsGive && Tree.Root.Theorems.Any(t =>
        t.Span.Start <= offset && offset < t.Span.End);

    // A typed helper in a checked premise is an ordinary source call.
    // Use the same symbol, reference and import paths as in runtime code.
    private bool ProofSite(int offset)
    {
        if (!InTheorem(offset)) return false;
        if (!VerifiedTheorems || Tree.FindNode(offset) is not InvocationSyntax
            { TypeArgument: { } type, IsMember: false } call) return true;
        var token = Tree.FindToken(offset);
        return token.Span != call.Name.Span && token.Span != type.Span;
    }

    private bool VerifiedTheorems => !IsFrozen && !Tree.Root.Theorems.IsEmpty && VerifiedGive &&
        (package == null || package.BoundEntries(uri)?.HasTheorems == true);

    private sealed record ProofName(SourceText File, SyntaxToken Declaration, string Label, bool Theorem = false);

    private static ProofName DescribeTheorem(SourceText file, TheoremSyntax theorem)
    {
        var parameters = theorem.Parameters.Select((p, i) => $"{theorem.ParameterTypes[i].Text} {p.Text}");
        string mode = theorem.Rewrite == null ? "lemma" : "declares rewrite forward";
        if (theorem.Steps.IsEmpty) mode = "inferred proof · " + mode;
        string conditions = theorem.Premises.Length switch
        {
            0 => "", 1 => " · 1 premise", var n => $" · {n} premises"
        };
        var claim = theorem.Conclusion.Span;
        string preview = claim.Length <= 160 ? " proves " + file.Text[claim.Start..claim.End] : "";
        return new(file, theorem.Name,
            $"Give · checked theorem {theorem.Name.Text}({string.Join(", ", parameters)}){preview}{conditions} · {mode}", true);
    }

    // The compiler has already checked this snapshot. Project lexical positions
    // from the original tree, never generated terms or offsets from a past bind.
    private Dictionary<TextSpan, ProofName> ProofNames()
    {
        var names = new Dictionary<TextSpan, ProofName>();
        if (!VerifiedTheorems) return names;
        var visible = VisibleTheorems().GroupBy(t => t.Declaration.Text, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        foreach (var theorem in Tree.Root.Theorems)
        {
            names[theorem.Name.Span] = DescribeTheorem(Source, theorem);
            var parameters = new Dictionary<string, ProofName>(StringComparer.Ordinal);
            for (int i = 0; i < theorem.Parameters.Length; i++)
            {
                var p = theorem.Parameters[i];
                parameters[p.Text] = names[p.Span] = new(Source, p, $"{theorem.ParameterTypes[i].Text} {p.Text} · theorem parameter");
            }
            Visit(theorem);

            void Visit(SyntaxNode node)
            {
                switch (node)
                {
                    case InvocationSyntax { TypeArgument: null, Name.Text: "Use", Arguments: [ReferenceSyntax lemma, ..] } use:
                        if (visible.TryGetValue(lemma.Name.Text, out var target)) names[lemma.Name.Span] = target;
                        foreach (var arg in use.Arguments.Skip(1)) Visit(arg);
                        return;
                    case LambdaSyntax { Parameters: [var index], ParameterTypes: [var type] } lambda:
                        parameters[index.Text] = names[index.Span] = new(Source, index, $"{type.Text} {index.Text} · predicate parameter");
                        Visit(lambda.Body);
                        parameters.Remove(index.Text); // The binder requires a fresh slot.
                        return;
                    case ReferenceSyntax reference:
                        if (parameters.TryGetValue(reference.Name.Text, out var symbol))
                            names[reference.Name.Span] = symbol;
                        return;
                }
                foreach (var child in node.ChildNodes()) Visit(child);
            }
        }
        return names;
    }

    private IEnumerable<ProofName> VisibleTheorems()
    {
        foreach (var theorem in Tree.Root.Theorems) yield return DescribeTheorem(Source, theorem);
        foreach (var (file, declaration) in OtherSources())
            if (declaration is TheoremSyntax theorem) yield return DescribeTheorem(file, theorem);
    }

    private object? ProofLookup(int offset, bool definition)
    {
        var token = Tree.FindToken(offset);
        if (offset < token.Span.Start || !ProofNames().TryGetValue(token.Span, out var name)) return null;
        return definition ? GiveLocation(name.File, name.Declaration) : Hover(token, name.Label);
    }

    private IEnumerable<object> ProofReferences(int offset, bool includeDeclaration,
        IReadOnlyDictionary<string, Document> documents)
    {
        var token = Tree.FindToken(offset);
        if (offset < token.Span.Start || !ProofNames().TryGetValue(token.Span, out var symbol)) yield break;
        IEnumerable<Document> candidates = symbol.Theorem && package?.Valid == true
            ? package.Members.Select(path => documents[path]) : [this];
        foreach (var doc in candidates)
        foreach (var (span, other) in doc.ProofNames().OrderBy(item => item.Key.Start))
        {
            if (other.File.Path != symbol.File.Path || other.Declaration.Span != symbol.Declaration.Span ||
                !includeDeclaration && doc.uri == symbol.File.Path && span == symbol.Declaration.Span) continue;
            yield return GiveLocation(doc.Source, span);
        }
    }
}
