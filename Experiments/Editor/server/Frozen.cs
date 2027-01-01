// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    internal const string FrozenRunMessage =
        "Frozen tables require an explicit build. Use give freeze followed by give frozen with an approved pin.";
    internal bool IsFrozen { get; }
    private readonly Dictionary<TextSpan, string> frozenSizes = [];
    internal int FrozenCount => frozenSizes.Count;
    private static readonly Signature FreezePages = new("FreezePages", ["int count", "int → bytes"], "FrozenBytes");
    private static bool IsPage(FunctionSyntax f) => f is
        { ConstantKeyword: null, ReturnType.Text: "bytes", ParameterTypes: [{ Text: "int" }] };

    // A producer argument names a function without invoking it. The ordinary
    // lexical model resolves only direct calls, so require a successful check.
    private object? FrozenProducerDefinition(SyntaxToken token)
    {
        if (IsFrozenCollection) return frozenCollections?.Producers.TryGetValue(token.Span, out var name) == true
            ? GiveLocation(Source, name) : null;
        if (FrozenCount == 0 || InvocationAt(PreviousToken(token.Span.Start)) is not
            ({ Name.Text: "FreezePages", Arguments: [_, var page] }, 1) ||
            page.Span.Start > token.Span.Start || page.Span.End < token.Span.End) return null;
        var helper = Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == token.Text && IsPage(f));
        return helper == null ? null : GiveLocation(Source, helper.Name);
    }

    // A new immutable snapshot drops every fact from the previous check.
    // Normal open, edit, project change and package detach never build pages.
    internal Document CheckFrozen() => new(uri, version, Source.Text, Selection, Manifest, checkFrozen: true);

    private ImmutableArray<Diagnostic> BindFrozen(bool requested)
    {
        if (!Tree.Diagnostics.IsEmpty) return Tree.Diagnostics;
        if (IsFrozenCollection) return BindCollections(requested);
        var tables = Tree.Root.Functions.Where(f => f.ConstantKeyword != null && f.ReturnType?.Text == "FrozenBytes").ToArray();
        if (!requested)
            return [new("GVFROZENCHECK", "Use Give: Check Frozen Tables to validate this snapshot.", tables[0].Name.Span)];

        var result = DataCompiler.FreezeGive(Tree, Stream.Null);
        if (!result.Diagnostics.IsEmpty) return result.Diagnostics;
        if (result.Index?.BindingCount != tables.Length || result.ReaderPlan == null)
            return [new("GVEDITOR", "Frozen check did not produce a verified index and reader.", default)];

        ApplyBinding(result.Binding);
        int index = 0;
        foreach (var table in tables)
        {
            var length = result.Index.LengthAt(index++);
            frozenSizes.Add(table.Name.Span, FormattableString.Invariant($"{length} frozen byte{(length == 1 ? "" : "s")}"));
        }
        return [];
    }
}
