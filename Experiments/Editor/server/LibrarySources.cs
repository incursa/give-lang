// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

// Only the request owns these snapshots. Never publish them as document edits.
internal sealed class LibrarySources
{
    internal sealed record Snapshot(string Path, string Uri, int? Version);
    internal sealed record Site(string? Uri, TextSpan Span, object Range);
    private readonly SourceText[] files;
    private readonly int[] starts;
    private readonly int[] uriBytes;
    private int remainingUriBytes = 16 * 1024 * 1024;
    public Snapshot[] Sources { get; }
    public SyntaxTree? Tree { get; }
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    public LibrarySources(string[] paths, JsonElement sources, string activeUri, int activeVersion, SyntaxTree active)
    {
        if (sources.ValueKind != JsonValueKind.Array || sources.GetArrayLength() != paths.Length)
            throw new RpcError(-32602, "Provide one snapshot per manifest source.");

        var byPath = new Dictionary<string, (Snapshot Info, string Text)>(StringComparer.Ordinal);
        var uris = new HashSet<string>(StringComparer.Ordinal);
        int remaining = 1024 * 1024;
        foreach (var item in sources.EnumerateArray())
        {
            string path = item.GetProperty("path").GetString() ?? "";
            string uri = item.GetProperty("uri").GetString() ?? "";
            var v = item.GetProperty("version");
            int? version = v.ValueKind == JsonValueKind.Null ? null : v.GetInt32();
            string text = item.GetProperty("text").GetString() ?? throw new RpcError(-32602, "Expected source text.");
            if (string.IsNullOrWhiteSpace(uri) || !uris.Add(uri) || !byPath.TryAdd(path, (new(path, uri, version), text)))
                throw new RpcError(-32602, "Each source needs a distinct path and URI.");
            if (uri == activeUri && (version != activeVersion || text != active.SourceText.Text))
                throw new RpcError(-32801, "The active snapshot changed. Retry with the current version and text.");
            remaining -= Encoding.UTF8.GetByteCount(text);
            if (remaining < 0) throw new RpcError(-32602, "Library sources exceed 1 MiB of UTF-8.");
        }
        if (!uris.Contains(activeUri)) throw new RpcError(-32602, "Include the active document in sources.");

        Sources = new Snapshot[paths.Length];
        files = new SourceText[paths.Length];
        starts = new int[paths.Length];
        uriBytes = new int[paths.Length];
        var errors = ImmutableArray.CreateBuilder<Diagnostic>();
        int offset = 0;
        for (int i = 0; i < paths.Length; i++)
        {
            if (!byPath.Remove(paths[i], out var entry))
                throw new RpcError(-32602, "Snapshot paths must match the manifest exactly.");
            Sources[i] = entry.Info;
            uriBytes[i] = JsonEncodedText.Encode(entry.Info.Uri).EncodedUtf8Bytes.Length;
            // Match LibraryProject's independent parsing. An unfinished file
            // cannot consume a declaration or a comment terminator in its neighbor.
            var tree = entry.Info.Uri == activeUri ? active : SyntaxTree.ParseText(entry.Text, entry.Info.Uri);
            files[i] = tree.SourceText;
            starts[i] = offset;
            foreach (var d in tree.Diagnostics)
                errors.Add(d with { Span = new(offset + d.Span.Start, d.Span.Length) });
            offset += entry.Text.Length + 1;
        }
        Diagnostics = errors.ToImmutable();
        if (Diagnostics.IsEmpty)
            Tree = paths.Length == 1 ? active : SyntaxTree.ParseText(string.Join('\n', files.Select(f => f.Text)));
    }

    // The single pass over the response can repeat a URI at every use of
    // an inlined helper. Charge its escaped length before writing that site.
    // Each inserted LF maps to the preceding file's EOF, even after a CR.
    public Site Locate(TextSpan span)
    {
        int i = Array.BinarySearch(starts, span.Start);
        if (i < 0) i = ~i - 1;
        remainingUriBytes -= uriBytes[i];
        if (remainingUriBytes < 0)
            throw new RpcError(-32602, "Expanded library location URIs exceed 16 MiB.");
        var file = files[i];
        var local = new TextSpan(span.Start - starts[i], span.Length);
        if (local.End > file.Text.Length) throw new InvalidDataException("Library location crosses source files.");
        object Position(int offset)
        {
            var (line, character) = file.GetLinePosition(offset);
            return new { line, character };
        }
        return new(Sources[i].Uri, local, new { start = Position(local.Start), end = Position(local.End) });
    }

    // A successful bind guarantees unique names, disjoint from callbacks and
    // builtins. Count lexical uses once even when a helper is expanded repeatedly.
    public IEnumerable<object> Definitions()
    {
        if (Tree == null) yield break;
        var calls = Tree.Root.DescendantNodes().OfType<InvocationSyntax>().ToLookup(c => c.Name.Text);
        foreach (var fn in Tree.Root.Functions)
        {
            var site = Locate(fn.Name.Span);
            yield return new
            {
                name = fn.Name.Text, site.Uri, site.Span, site.Range,
                uses = calls[fn.Name.Text].Select(call => Locate(call.Name.Span))
            };
        }
    }
}
