// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>A diagnostic on one document, or on the compilation as a whole.</summary>
public sealed record GiveCompilationIssue(SourceText? Document, Diagnostic Diagnostic);

/// <summary>
/// One immutable compilation of scoped Give trees. Dependencies and budgets
/// are supplied by the project. Trees never supply a plan, a grant or a type
/// answer. A completed package owns both the model and the source facts.
/// </summary>
public sealed class GiveCompilation
{
    private readonly Dictionary<SyntaxTree, int> documentIndex = new(ReferenceEqualityComparer.Instance);
    private SemanticViews? views;

    public GiveSemanticModel GetSemanticModel(SyntaxTree document) => GetSemanticModel(document, default);

    /// <summary>Get this compilation's view of an exact document snapshot.</summary>
    public GiveSemanticModel GetSemanticModel(SyntaxTree document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        if (!documentIndex.TryGetValue(document, out int index))
            throw new ArgumentException("The tree does not belong to this compilation.", nameof(document));
        var current = Volatile.Read(ref views);
        if (current == null)
        {
            var candidate = new SemanticViews(Documents.Length);
            current = Interlocked.CompareExchange(ref views, candidate, null) ?? candidate;
        }
        return current.Get(this, index, cancellationToken);
    }

    /// <summary>
    /// Release the query indexes together. A subsequent request can recreate them
    /// from the same package without rebinding or repeating constant evaluation.
    /// Previously returned views and in-flight readers remain usable.
    /// </summary>
    public void ReleaseSemanticModels() => Interlocked.Exchange(ref views, null);

    private sealed class SemanticViews(int count)
    {
        private readonly SemanticSlot<GiveSymbolTable> symbols = new();
        private readonly SemanticSlot<GiveSemanticModel>?[] documents = new SemanticSlot<GiveSemanticModel>?[count];

        internal GiveSemanticModel Get(GiveCompilation compilation, int index, CancellationToken cancellationToken)
        {
            var slot = LazyInitializer.EnsureInitialized(ref documents[index], static () => new());
            return slot.Get((compilation, index, symbols), static (request, token) =>
            {
                var (owner, position, table) = request;
                var declarations = table.Get(owner, static (c, ct) => new(c.Documents, c.Package, ct), token);
                return new(owner.Documents[position], owner, declarations, token);
            }, cancellationToken);
        }
    }

    public ImmutableArray<SyntaxTree> Documents { get; }
    public ImmutableArray<GiveCompilationIssue> Diagnostics { get; }
    public GivePackage? Package { get; }
    public EntryPackage? Model => Package is { HasEntries: true } package ? package.Model : null;

    public GiveCompilation(ImmutableArray<SyntaxTree> documents, ImmutableArray<GiveModule> modules = default,
        ImmutableArray<string> entries = default, GiveBuildBudget? budget = null, GiveCompilation? previous = null)
    {
        if (documents.IsDefaultOrEmpty) throw new ArgumentException("Supply at least one Give tree.", nameof(documents));
        budget ??= GiveBuildBudget.Local;
        budget.Validate();
        Documents = documents;
        var sources = ImmutableArray.CreateBuilder<SourceText>();
        var trees = new Dictionary<SourceText, SyntaxTree>(ReferenceEqualityComparer.Instance);
        var issues = ImmutableArray.CreateBuilder<GiveCompilationIssue>();
        foreach (var tree in documents)
        {
            budget.Cancellation.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(tree);
            if (!trees.TryAdd(tree.SourceText, tree)) throw new ArgumentException("Duplicate document.", nameof(documents));
            documentIndex.Add(tree, documentIndex.Count);
            sources.Add(tree.SourceText);
            if (!tree.Diagnostics.IsEmpty)
            {
                foreach (var issue in tree.Diagnostics) issues.Add(new(tree.SourceText, issue));
            }
            else if (tree.Unit == null)
                issues.Add(new(tree.SourceText, new("GV4001", "Expected a scoped Give file with its namespace.", tree.Tokens[0].Span)));
        }
        if (issues.Count == 0)
        {
            try
            {
                var package = GivePackage.FromTrees(sources.DrainToImmutable(), previous?.Package, modules, entries, budget, trees);
                budget.Cancellation.ThrowIfCancellationRequested();
                Package = package;
            }
            catch (InvalidDataException e) when (e.InnerException is GiveSourceError source)
            {
                issues.Add(new(source.File, source.Issue));
            }
            catch (InvalidDataException e)
            {
                issues.Add(new(null, new("MS5299", e.Message, default)));
            }
        }
        Diagnostics = issues.DrainToImmutable();
    }
}
