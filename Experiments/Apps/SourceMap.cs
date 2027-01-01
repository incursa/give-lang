// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Apps;

/// <summary>One-based UTF-16 coordinates with an exclusive end, in the compiled source snapshot.</summary>
public sealed record Site(int Line, int Column, int EndLine, int EndColumn, string Function, string[] Calls)
{
    /// <summary>CallLines[i] locates the invocation of Calls[i + 1] inside Calls[i].</summary>
    public int[] CallLines { get; init; } = [];

    // Keep the existing portable package format. The live compiler supplies the
    // exact spans when debugging from source, including two calls on one line.
    internal NodeOrigin? Origin { get; init; }

    public static Dictionary<string, Site> Create(EmitResult emit, SourceText text)
    {
        if (!emit.Success || emit.Graph is not { } graph || emit.Origins.Count != graph.Nodes.Length)
            throw new InvalidDataException("A source map requires a complete compilation.");
        var sites = new Dictionary<string, Site>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (!emit.Origins.TryGetValue(node.Id, out var origin) ||
                !emit.Locations.TryGetValue(node.Location, out var span) || origin.Span != span || span.End > text.Text.Length)
                throw new InvalidDataException($"Missing or inconsistent origin for '{node.Id}'.");
            var calls = new List<string> { "main" };
            var lines = new List<int>();
            foreach (var call in origin.CallSites)
            {
                if (call.End > text.Text.Length) throw new InvalidDataException($"Bad call span for '{node.Id}'.");
                calls.Add(text.Text[call.Start..call.End]);
                lines.Add(text.GetLinePosition(call.Start).Line + 1);
            }
            if (calls[^1] != node.Function) throw new InvalidDataException($"Wrong function for '{node.Id}'.");
            var start = text.GetLinePosition(span.Start);
            var end = text.GetLinePosition(span.End);
            sites.Add(node.Id, new(start.Line + 1, start.Column + 1, end.Line + 1, end.Column + 1,
                node.Function, [.. calls]) { CallLines = [.. lines], Origin = origin });
        }
        return sites;
    }
}
