// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation.Frozen;

namespace Monad.Editor;

internal sealed partial class Document
{
    private bool IsFrozenCollection { get; }
    private sealed record TableHint(FrozenKind Kind, string First, string? Second)
    {
        internal string Description => Kind switch
        {
            FrozenKind.Map => $"key {First} → {Second}",
            FrozenKind.Set => $"key {First}",
            _ => $"element {First}"
        };
    }

    // Allocate only during an explicit check. Publish all hints together.
    private sealed class CollectionFacts
    {
        internal Dictionary<TextSpan, TableHint> Tables { get; } = [];
        internal Dictionary<TextSpan, Signature> Builders { get; } = [];
        internal Dictionary<TextSpan, SyntaxToken> Producers { get; } = [];
    }
    private CollectionFacts? frozenCollections;

    private static SyntaxNode Direct(SyntaxNode node)
    {
        if (node is ComputedArgumentSyntax arg) node = arg.Expression;
        while (node is ParenthesizedExpressionSyntax group) node = group.Expression;
        return node is ReferenceExpressionSyntax reference ? reference.Reference : node;
    }

    private ImmutableArray<Diagnostic> BindCollections(bool requested)
    {
        var declared = Tree.Root.Types.Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
        var entries = Tree.Root.Functions.Where(f => f.ConstantKeyword != null &&
            f.ReturnType?.Text is "FrozenArray" or "FrozenSet" or "FrozenMap" &&
            !declared.Contains(f.ReturnType.Text)).ToArray();
        if (!requested)
            return [new("GVFROZENCHECK", "Use Give: Check Frozen Tables to validate this snapshot.", entries[0].Name.Span)];

        var result = DataCompiler.FreezeCollections(Tree, Stream.Null);
        if (!result.Diagnostics.IsEmpty) return result.Diagnostics;
        var schemas = result.Query?.Schemas ?? [];
        static ImmutableArray<Diagnostic> Missing() =>
            [new("GVEDITOR", "Frozen check did not produce matching table and query facts.", default)];
        if (schemas.Length != entries.Length || result.Index?.BindingCount != entries.Length) return Missing();

        // The query slots follow declaration order, including aliases. Take
        // public spelling from the verified producer, never a storage port.
        var facts = new CollectionFacts();
        var sizes = new Dictionary<TextSpan, string>();
        for (int i = 0; i < entries.Length; i++)
        {
            var table = entries[i];
            var span = table.Name.Span;
            if (result.Binding.Constants.GetValueOrDefault(span)?.ItemCount is not int rows ||
                table.ReturnExpression == null || Direct(table.ReturnExpression) is not InvocationSyntax call)
                return Missing();
            string? Producer(int index)
            {
                if (index >= call.Arguments.Length || Direct(call.Arguments[index]) is not ReferenceSyntax reference)
                    return null;
                var token = reference.Name;
                var fn = Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == token.Text && f.ConstantKeyword == null);
                if (fn?.ReturnType?.Text is not string type) return null;
                facts.Producers[token.Span] = fn.Name;
                return type.Length <= 64 ? type : type[..63] + "…";
            }

            var kind = schemas[i].Kind;
            if (Producer(1) is not string first) return Missing();
            var hint = new TableHint(kind, first, kind == FrozenKind.Map ? Producer(2) : null);
            if (kind == FrozenKind.Map && hint.Second == null) return Missing();
            facts.Tables.Add(span, hint);
            facts.Builders.Add(call.Name.Span, new(call.Name.Text, hint.Second == null
                ? ["int count", $"int → {hint.First}"]
                : ["int count", $"int → {hint.First} key", $"int → {hint.Second} value"], table.ReturnType!.Text));
            long length = result.Index.LengthAt(i);
            sizes.Add(span, FormattableString.Invariant(
                $"{rows} row{(rows == 1 ? "" : "s")} · {hint.Description} · {length} encoded bytes"));
        }
        ApplyBinding(result.Binding);
        frozenCollections = facts;
        foreach (var (span, summary) in sizes) frozenSizes.Add(span, summary);
        return [];
    }

    private TableHint? TableAt(SyntaxNode receiver) =>
        frozenCollections != null && Direct(receiver) is ReferenceSyntax { Port: null } reference &&
        SymbolAt(reference.Name.Span.Start) is { Kind: SymbolKind.Constant } symbol
            ? frozenCollections.Tables.GetValueOrDefault(symbol.Definition) : null;

    private Signature? CollectionHint(InvocationSyntax call)
    {
        if (frozenCollections == null) return ArrayHint(call);
        if (frozenCollections.Builders.TryGetValue(call.Name.Span, out var builder)) return builder;
        if (call.IsMember || call.Name.Text is not ("Count" or "Contains") || call.Arguments.IsEmpty ||
            TableAt(call.Arguments[0]) is not { } hint) return ArrayHint(call);
        string type = $"Frozen{hint.Kind} table";
        return call.Name.Text == "Count" ? new("Count", [type], "int") :
            new("Contains", [type, $"{hint.First} key"], "bool");
    }
}
