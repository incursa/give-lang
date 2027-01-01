// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>Zero identifies the consumer. The remaining indices follow the
/// verified module's physical source order. Spans are local UTF-16 offsets.</summary>
public readonly record struct GiveLinkSite(int Document, TextSpan Span);

/// <summary>Origins[slot - 1] contains the outermost spelled call first and
/// the operation last. These are lexical sites, not runtime activations.</summary>
public sealed record GiveLinkedScalar(string Entry, ScalarPlan Plan, ImmutableArray<SourceText> Sources,
    ImmutableArray<ImmutableArray<GiveLinkSite>> Origins);

public sealed partial class GiveModule
{
    /// <summary>Compile a single scoped, pure int-to-int link and retain the
    /// original call sites for its one scalar body. No program execution.</summary>
    public GiveLinkedScalar LinkForReplay(SyntaxTree consumer, CancellationToken cancellation = default) =>
        LinkWithOrigins(consumer, true, cancellation);

    /// <summary>Preserve source locations for a record-input binding without
    /// extending the int-to-int runtime replay profile.</summary>
    public static GiveLinkedScalar LinkForBinding(SyntaxTree consumer, GiveModule? library = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (library != null) return library.LinkWithOrigins(consumer, false, cancellation);
        DataGraph? graph = null;
        var result = DataCompiler.CaptureScalar(consumer, body => graph = body, cancellation);
        if (!result.Diagnostics.IsEmpty)
            throw new InvalidDataException(consumer.SourceText.Format(result.Diagnostics[0]));
        if (result.Scalar is not { InputLayout: not null, Functions.IsEmpty: true } plan)
            throw new InvalidDataException("Expected a pure main with one record input and one scalar body.");
        string name = consumer.Unit is { } unit ? unit.Name + ".main" : "main";
        return Origins(name, plan, [consumer.SourceText], graph, false, cancellation);
    }

    private GiveLinkedScalar LinkWithOrigins(SyntaxTree consumer, bool replay, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (scoped == null || !Dependencies.IsEmpty || IsTemplateLibrary || RequiresReadBindings)
            throw new InvalidDataException("Select one self-contained pure scoped module.");
        DataGraph? graph = null;
        var result = LinkScoped(consumer, [this], GiveTextMode.Inline, new(), cancellation, Name,
            body => graph = body).Plan();
        if (!result.Diagnostics.IsEmpty)
            throw new InvalidDataException(Format(consumer, result.Diagnostics[0]));
        if (result.Scalar is not { Functions.IsEmpty: true } plan || consumer.Unit is not { } unit ||
            (replay ? plan.Input != "int" || plan.Output != "int" || graph?.Nodes.Length != plan.Body.Steps.Length
                    : plan.InputLayout == null))
        {
            string message = replay ? "Use a pure int main(int) with one scalar body. Declare main public."
                : "Expected a pure public main with one record input and one scalar body.";
            var entry = consumer.Root.Functions.FirstOrDefault(f => f.Name.Text == "main");
            if (entry == null) throw new InvalidDataException(message);
            throw new InvalidDataException(consumer.SourceText.Format(new("MS5299", message, entry.Name.Span)));
        }

        return Origins(unit.Name + ".main", plan, [consumer.SourceText, .. scoped.Units.Select(u => u.Source)],
            graph, replay, cancellation);
    }

    private static GiveLinkedScalar Origins(string name, ScalarPlan plan, ImmutableArray<SourceText> sources,
        DataGraph? graph, bool requireSites, CancellationToken cancellation)
    {
        if (graph == null || graph.Nodes.Length != plan.Body.Steps.Length)
            return new(name, plan, sources, [.. plan.Body.Steps.Select(_ => ImmutableArray<GiveLinkSite>.Empty)]);

        // Merge places every file after the previous EOF, plus one separator
        // code unit. Never assume equal local spans identify equal files.
        var starts = new int[sources.Length];
        for (int i = 1; i < starts.Length; ++i)
            starts[i] = checked(starts[i - 1] + sources[i - 1].Text.Length + 1);
        GiveLinkSite? Locate(TextSpan span)
        {
            int at = Array.BinarySearch(starts, span.Start);
            if (at < 0) at = ~at - 1;
            if (at < 0 || span.Length <= 0 || span.Start - starts[at] > sources[at].Text.Length - span.Length)
                return null;
            return new(at, new(span.Start - starts[at], span.Length));
        }
        var paths = ImmutableArray.CreateBuilder<ImmutableArray<GiveLinkSite>>(graph.Nodes.Length);
        foreach (var node in graph.Nodes)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = node.CallSites.Append(node.Span).Select(Locate).ToArray();
            if (path.Any(site => site == null))
            {
                if (requireSites) throw new InvalidDataException("An operation has no unique linked source span.");
                paths.Add([]);
            }
            else paths.Add([.. path.Select(site => site!.Value)]);
        }
        return new(name, plan, sources, paths.MoveToImmutable());
    }
}

public static partial class DataCompiler
{
    internal static GiveAnalysis CaptureScalar(SyntaxTree tree, Action<DataGraph> capture, CancellationToken cancellation) =>
        BindGiveCore(tree, GiveTextMode.Inline, false, new(new(), cancellation), capture).Plan();
}
