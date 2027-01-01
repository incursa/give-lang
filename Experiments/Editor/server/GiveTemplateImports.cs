// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    // The package resolves visibility and the angle grammar together. Keep
    // foreign declarations separate from this file's token and span indexes.
    private sealed record Template(SourceText File, SyntaxNode Declaration, SyntaxToken Name);
    private Dictionary<string, Template>? templates;

    internal Document WithImports(PackageSession session)
    {
        var checkedPackage = session.BoundEntries(uri);
        Dictionary<string, Template>? selected = null;
        if (checkedPackage != null)
            foreach (var (file, declaration) in checkedPackage.VisibleFrom(uri))
            {
                var name = declaration switch
                {
                    FunctionSyntax { TypeParameter: not null } fn => fn.Name,
                    TypeDeclarationSyntax { TypeParameter: not null } type => type.Name,
                    _ => null
                };
                if (name != null && (session.Members.Contains(file.Path) || session.Run?.IsModuleSource(file.Path) == true))
                    (selected ??= new(StringComparer.Ordinal)).Add(name.Text, new(file, declaration, name));
            }

        // A library edit can move a field without changing the consumer
        // version. Replace the view and its caches even on a failed rebind.
        // A public template-only library can also require a package parse.
        var tree = selected != null || !InputTree.Diagnostics.IsEmpty ? checkedPackage?.SourceTree(uri) : null;
        return new Document(uri, version, Source.Text, Selection, Manifest, session, inputTree: InputTree)
            { Tree = tree ?? InputTree, templates = tree == null ? null : selected, notices = notices };
    }

    private Template? ImportedUse(SyntaxToken token)
    {
        if (templates?.GetValueOrDefault(token.Text) is not { } item) return null;
        if (item.Declaration is TypeDeclarationSyntax && recordSlots.ContainsKey(token.Span)) return item;
        return Tree.FindNode(token.Span.Start) is InvocationSyntax { IsMember: false } call &&
            call.Name.Span == token.Span && (call.TypeArgument != null ||
                item.Declaration is FunctionSyntax && InferredArgumentAt(token.Span) != null) ? item : null;
    }

    private IEnumerable<TypeDeclarationSyntax> TemplateTypes() =>
        templates?.Values.Select(t => t.Declaration).OfType<TypeDeclarationSyntax>() ?? [];

    private string TemplateAccess(SyntaxNode declaration)
    {
        int prior = PreviousToken(declaration.Span.Start);
        return prior >= 0 && Tree.Tokens[prior].Text == "public" ? "public" : "private";
    }

    private SourceText? TemplateOwner(TypeDeclarationSyntax record)
    {
        string name = record.Name.Text;
        int angle = name.IndexOf('<');
        return angle < 0 ? null : templates?.GetValueOrDefault(name[..angle])?.File;
    }
}
