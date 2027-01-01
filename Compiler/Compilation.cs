// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Compile one snapshot. Every emission owns its v0 arrays and dictionaries.</summary>
public sealed class Compilation(SyntaxTree syntaxTree)
{
    public SyntaxTree SyntaxTree { get; } = syntaxTree ?? throw new ArgumentNullException(nameof(syntaxTree));

    public EmitResult Emit()
    {
        if (!SyntaxTree.Diagnostics.IsEmpty)
            return new(null, null, ImmutableDictionary<string, TextSpan>.Empty, SyntaxTree.Diagnostics);

        var binding = Binder.Bind(SyntaxTree.Root);
        if (binding.Source is null || !binding.Diagnostics.IsEmpty)
            return new(null, null, binding.Locations, [.. binding.Diagnostics.OrderBy(d => d.Span.Start)]);

        try
        {
            var origins = ImmutableDictionary.CreateBuilder<string, NodeOrigin>(StringComparer.Ordinal);
            var graph = Frontend.Lower(binding.Source, (node, calls) =>
            {
                var sites = ImmutableArray.CreateRange(calls,
                    static (path, locations) => locations[path], binding.Locations);
                origins.Add(node.Id, new(binding.Locations[node.Location], sites));
            });
            return new(binding.Source, graph, binding.Locations, []) { Origins = origins.ToImmutable() };
        }
        catch (InvalidDataException error)
        {
            var pointer = error.Data["SourcePointer"] as string;
            var span = pointer != null && binding.Locations.TryGetValue(pointer, out var location)
                ? location : SyntaxTree.Root.Span;
            return new(null, null, binding.Locations, [new("MS4001", error.Message, span)]);
        }
    }
}

/// <summary>The emitted operation's span and its enclosing call-name spans, outermost first.</summary>
public sealed record NodeOrigin(TextSpan Span, ImmutableArray<TextSpan> CallSites);

public sealed record EmitResult(Source? Source, Flow? Graph, ImmutableDictionary<string, TextSpan> Locations,
    ImmutableArray<Diagnostic> Diagnostics)
{
    public ImmutableDictionary<string, NodeOrigin> Origins { get; init; } = ImmutableDictionary<string, NodeOrigin>.Empty;
    public bool Success => Source != null && Graph != null && Diagnostics.IsEmpty;
}
