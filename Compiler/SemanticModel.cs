// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Monad.Compiler;

public enum SymbolKind { Function, Parameter, Local, ResultPort, Block, Type, Field, Constant }

/// <summary>A declaration in one source snapshot. Definition covers its name token.</summary>
public sealed record SymbolInfo(string Name, SymbolKind Kind, TextSpan Definition);

/// <summary>Source-level bindings for a single immutable tree, before call expansion.</summary>
public sealed class SemanticModel
{
    // Only the single-tree binder has this key. Give project facts must always
    // be scoped to a compilation, even if the caller tree is identical.
    private static readonly ConditionalWeakTable<SyntaxTree, SemanticSlot<SemanticModel>> views = new();
    private readonly ImmutableDictionary<int, SymbolInfo> symbols;

    public SyntaxTree SyntaxTree { get; }
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    private SemanticModel(SyntaxTree tree, ImmutableArray<Diagnostic> diagnostics,
        ImmutableDictionary<int, SymbolInfo> symbols)
    {
        SyntaxTree = tree;
        Diagnostics = diagnostics;
        this.symbols = symbols;
    }

    /// <summary>Preserves syntax or binding diagnostics. Only clean snapshots expose symbols.</summary>
    public static SemanticModel Create(SyntaxTree tree) => Create(tree, default);

    /// <summary>Reuse the standalone binding for this exact snapshot while it is available.</summary>
    public static SemanticModel Create(SyntaxTree tree, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        cancellationToken.ThrowIfCancellationRequested();
        return views.GetValue(tree, static _ => new()).Get(tree, static (source, _) => Bind(source), cancellationToken);
    }

    /// <summary>Drop the cached standalone view. Existing readers remain valid.</summary>
    public static void Release(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        views.Remove(tree);
    }

    private static SemanticModel Bind(SyntaxTree tree)
    {
        if (!tree.Diagnostics.IsEmpty)
            return new(tree, tree.Diagnostics, ImmutableDictionary<int, SymbolInfo>.Empty);

        var index = ImmutableDictionary.CreateBuilder<int, SymbolInfo>();
        var binding = Binder.Bind(tree.Root, index);
        return new(tree, binding.Diagnostics,
            binding.Diagnostics.IsEmpty ? index.ToImmutable() : ImmutableDictionary<int, SymbolInfo>.Empty);
    }

    /// <summary>
    /// Resolve a declaration or use at a zero-based UTF-16 offset. Trivia, EOF and
    /// tokens without a source declaration (including resource literals) return null.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The offset lies outside [0, text length].</exception>
    public SymbolInfo? GetSymbolInfo(int offset)
    {
        // FindToken also owns leading trivia. Only the significant token can be a use.
        var span = SyntaxTree.FindToken(offset).Span;
        return offset >= span.Start && offset < span.End ? symbols.GetValueOrDefault(span.Start) : null;
    }

    /// <summary>Resolve the name represented by a declaration, reference or invocation in this tree.</summary>
    public SymbolInfo? GetSymbolInfo(SyntaxOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        if (!ReferenceEquals(occurrence.Tree, SyntaxTree)) return null;
        var name = occurrence.Node switch
        {
            FunctionSyntax function => function.Name,
            TypeDeclarationSyntax type => type.Name,
            FieldSyntax field => field.Name,
            InvocationSyntax call => call.Name,
            ReferenceSyntax reference => reference.Port ?? reference.Name,
            ReferenceExpressionSyntax expression => expression.Reference.Port ?? expression.Reference.Name,
            LetSyntax local => local.Name,
            PortSyntax port => port.Name,
            _ => null
        };
        return name == null || name.IsMissing ? null : symbols.GetValueOrDefault(name.Span.Start);
    }
}

// Build a complete answer once. A canceled or failed request never becomes the
// cached result. Readers of a published value do not take the creation lock.
internal sealed class SemanticSlot<T> where T : class
{
    private readonly Lock gate = new();
    private T? value;

    internal T Get<TState>(TState state, Func<TState, CancellationToken, T> create, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref value) is { } available) return available;
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value != null) return value;
            var result = create(state, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref value, result);
            return result;
        }
    }
}
