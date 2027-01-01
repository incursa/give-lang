// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>A declaration in an editable document or a verified source module.</summary>
public sealed record GiveFunctionSymbol(SourceText Document, string Namespace, string? DeclaringType,
    FunctionSyntax Declaration, bool Pinned);

/// <summary>One source occurrence. Arguments are the original nodes in Syntax,
/// with positions in its own file. Compiler-created functions may have no declaration.</summary>
public sealed record GiveCallSite(InvocationSyntax Syntax, GiveCallInfo Binding, GiveFunctionSymbol? Symbol);

/// <summary>Immutable answers for one document in one compilation. A node from
/// another revision cannot acquire an answer just by sharing its coordinates.</summary>
public sealed class GiveSemanticModel
{
    private readonly Dictionary<InvocationSyntax, GiveCallSite> calls = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FunctionSyntax, GiveFunctionSymbol> declarations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FunctionSyntax, GiveConstantInfo> constants = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BinaryExpressionSyntax, GiveOperator> operators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IndexExpressionSyntax, string> indexes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LetSyntax, string> locals = new(ReferenceEqualityComparer.Instance);
    public SyntaxTree Tree { get; }
    /// <summary>Issues attributed to this file. Project-wide failures remain on GiveCompilation.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }
    public bool HasBinding { get; }

    internal GiveSemanticModel(SyntaxTree tree, GiveCompilation compilation, GiveSymbolTable symbols,
        CancellationToken cancellationToken)
    {
        Tree = tree;
        Diagnostics = [.. compilation.Diagnostics.Where(d => ReferenceEquals(d.Document, tree.SourceText)).Select(d => d.Diagnostic)];
        var package = compilation.Package;
        if (package == null) return;
        HasBinding = true;
        string path = tree.SourceText.Path;
        foreach (var declaration in tree.Root.Functions.Concat(tree.Root.Types.SelectMany(t => t.Members)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (symbols.Find(tree.Namespace!, declaration.DeclaringType, declaration.Name.Text) is { } symbol &&
                ReferenceEquals(symbol.Declaration, declaration))
                declarations.Add(declaration, symbol);
            if (declaration.ConstantKeyword != null && package.ConstantAt(path, declaration.Name.Span) is { } fact)
                constants.Add(declaration, fact);
        }

        // Index facts the binder already produced. Never infer missing answers
        // from a spelling or keep the whole compilation alive through a view.
        foreach (var node in tree.Root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case TypeDeclarationSyntax typeDeclaration:
                    foreach (var method in typeDeclaration.Methods)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var operationSymbol = symbols.Find(tree.Namespace!, typeDeclaration.Name.Text, method.Signature.Name.Text);
                        if (operationSymbol != null && ReferenceEquals(operationSymbol.Declaration, method.Signature))
                            declarations.Add(method.Signature, operationSymbol);
                    }
                    break;
                case InvocationSyntax call when package.CallAt(path, call.Name.Span) is { Namespace: { } owner } fact &&
                    call.Name.Text == fact.Name:
                    var contract = call.IsMember && fact.DeclaringType == null
                        ? package.OperationContractAt(path, call.Name.Span) : null;
                    calls.TryAdd(call, new(call, fact, symbols.Find(owner, fact.DeclaringType, fact.Name, contract)));
                    break;
                case BinaryExpressionSyntax binary when package.OperatorAt(path, binary.Operator.Span) is { } operation:
                    operators.TryAdd(binary, operation);
                    break;
                case IndexExpressionSyntax index when package.IndexTypeAt(path, index.Open.Span) is { } kind:
                    indexes.TryAdd(index, kind);
                    break;
                case LetSyntax local when package.LocalTypeAt(path, local.Name.Span) is { } type:
                    locals.TryAdd(local, type);
                    break;
            }
        }
    }

    public GiveCallSite? GetCall(InvocationSyntax occurrence) => calls.GetValueOrDefault(occurrence);
    public GiveFunctionSymbol? GetDeclaredSymbol(FunctionSyntax declaration) => declarations.GetValueOrDefault(declaration);
    public GiveCallSite? GetCall(SyntaxOccurrence site) => Lookup(site, calls);
    public GiveFunctionSymbol? GetDeclaredSymbol(SyntaxOccurrence site) => Lookup(site, declarations);
    /// <summary>The checked value summary of a named constant declaration.</summary>
    public GiveConstantInfo? GetConstant(SyntaxOccurrence site) => Lookup(site, constants);
    /// <summary>The selected user-defined operator, if the binder recorded one.</summary>
    public GiveOperator? GetOperator(SyntaxOccurrence site) => Lookup(site, operators);
    public string? GetIndexType(SyntaxOccurrence site) => Lookup(site, indexes);
    public string? GetLocalType(SyntaxOccurrence site) => Lookup(site, locals);

    private TValue? Lookup<TNode, TValue>(SyntaxOccurrence site, Dictionary<TNode, TValue> answers)
        where TNode : SyntaxNode where TValue : class
    {
        ArgumentNullException.ThrowIfNull(site);
        return ReferenceEquals(site.Tree, Tree) && site.Node is TNode node ? answers.GetValueOrDefault(node) : null;
    }
}

// Keep source references in the compilation, never in a verified model. A
// warm consumer can reuse a signature while the declaration moves in its file.
internal sealed class GiveSymbolTable
{
    private readonly Dictionary<(string Owner, string? Type, string Name), GiveFunctionSymbol?> symbols = [];

    internal GiveSymbolTable(ImmutableArray<SyntaxTree> documents, GivePackage? package, CancellationToken cancellationToken)
    {
        if (package == null) return;
        foreach (var tree in documents) Add(tree.Namespace!, tree.SourceText, tree.Root, false, cancellationToken);
        foreach (var file in package.PinnedSources()) Add(file.Name, file.Source, file.Root, true, cancellationToken);
    }

    private void Add(string owner, SourceText source, CompilationUnitSyntax root, bool pinned, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var function in root.Functions) Index(null, function);
        foreach (var type in root.Types)
        {
            foreach (var method in type.Members) Index(type.Name.Text, method);
            foreach (var operation in type.Methods) Index(type.Name.Text, operation.Signature);
        }

        void Index(string? type, FunctionSyntax declaration)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (owner, type, declaration.Name.Text);
            if (!symbols.TryAdd(key, new(source, owner, type, declaration, pinned))) symbols[key] = null;
        }
    }

    internal GiveFunctionSymbol? Find(string owner, string? type, string name, string? contract = null)
    {
        // A typed operation names the contract signature, even for a concrete
        // override. Only shorthand has no signature and uses its provider.
        if (contract != null && symbols.TryGetValue((owner, contract, name), out var operation))
            return operation;
        return symbols.GetValueOrDefault((owner, type, name));
    }
}
