// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;

namespace Monad.Apps;

internal sealed record FrameOrigin(string Path, int Line, int Column, int EndLine, int EndColumn);

/// <summary>Resolve the optional composition map once, from the exact compiled snapshot.
/// Any missing or inconsistent component degrades the entire map to generated coordinates.</summary>
internal sealed class DebugOrigins
{
    private sealed record Rename(int Start, int Length, string Replacement);
    private sealed record Composition(int Version, string GeneratedHash, string AppPath, string AppSource,
        string LibrarySource, Rename[] Edits);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public Dictionary<string, string> Documents { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, FrameOrigin[]> Origins { get; } = new(StringComparer.Ordinal);

    private DebugOrigins(SourceText generated, Dictionary<string, Site> sites, Func<TextSpan, FrameOrigin> map)
    {
        Documents.Add(generated.Path, generated.Text);
        foreach (var (id, site) in sites)
        {
            var origin = site.Origin ?? throw new InvalidDataException("Expected compiler origins.");
            Origins.Add(id, [.. origin.CallSites.Select(map), map(origin.Span)]);
        }
    }

    private static FrameOrigin Frame(SourceText text, TextSpan span)
    {
        var (line, column) = text.GetLinePosition(span.Start);
        var (endLine, endColumn) = text.GetLinePosition(span.End);
        return new(text.Path, line + 1, column + 1, endLine + 1, endColumn + 1);
    }

    public static DebugOrigins Create(string path, string source, Dictionary<string, Site> sites)
    {
        var generated = new SourceText(source, path);
        try
        {
            string sidecar = Path.ChangeExtension(path, ".origins.json");
            if (File.Exists(sidecar) && TryCompose(generated, sites, sidecar) is { } original)
                return original;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                   or ArgumentException or OverflowException or NotSupportedException)
        {
            // Source metadata cannot invalidate an otherwise executable program.
        }
        return new(generated, sites, span => Frame(generated, span));
    }

    private static bool LocalFile(string root, string file)
    {
        string relative = Path.GetRelativePath(root, file);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar,
            StringComparison.Ordinal)) return false;
        string current = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return File.Exists(current);
    }

    private static DebugOrigins? TryCompose(SourceText generated, Dictionary<string, Site> sites, string sidecar)
    {
        var dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir != null && (!File.Exists(Path.Combine(dir.FullName, "Monad.csproj")) ||
            !File.Exists(Path.Combine(dir.FullName, "Compiler", "Monad.Compiler.csproj")))) dir = dir.Parent;
        if (dir == null || !LocalFile(dir.FullName, sidecar) || !LocalFile(dir.FullName, generated.Path)) return null;

        var data = Format.Parse<Composition>(File.ReadAllText(sidecar, Utf8));
        string core = Path.Combine(dir.FullName, "Experiments", "Bcl", "Core.msf");
        if (data.Version != 1 || !Path.IsPathFullyQualified(data.AppPath) ||
            !GiveProject.IsSourcePath(data.AppPath) ||
            data.AppPath != Path.GetFullPath(data.AppPath) || data.AppPath == generated.Path || data.AppPath == core ||
            data.GeneratedHash != Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(generated.Text))) ||
            !LocalFile(dir.FullName, data.AppPath) || !LocalFile(dir.FullName, core) ||
            File.ReadAllText(core, Utf8) != data.LibrarySource || File.ReadAllText(data.AppPath, Utf8) != data.AppSource)
            return null;

        var app = new SourceText(data.AppSource, data.AppPath);
        var library = new SourceText(data.LibrarySource, core);
        var changes = new List<TextChange>();
        var names = Lexer.Lex(data.LibrarySource).Tokens.Where(t => t.Kind == TokenKind.Identifier)
            .ToDictionary(t => t.Span.Start);
        int end = 0;
        foreach (var edit in data.Edits)
        {
            if (edit == null || edit.Start < end || !names.TryGetValue(edit.Start, out var token) ||
                token.Span.Length != edit.Length || !SyntaxFacts.IsValidIdentifier(edit.Replacement)) return null;
            end = token.Span.End;
            changes.Add(new(token.Span, edit.Replacement));
        }
        if (generated.Text != data.AppSource + "\n\n" + library.WithChanges(changes).Text) return null;

        // App offsets are preserved. In the library, only whole identifier
        // tokens can change length. Rebase both ends of every span separately.
        int InLibrary(int offset)
        {
            int original = offset - app.Text.Length - 2;
            foreach (var edit in data.Edits)
            {
                if (original <= edit.Start) break;
                if (original < edit.Start + edit.Replacement.Length)
                    throw new InvalidDataException("Origin bisects a renamed identifier.");
                original += edit.Length - edit.Replacement.Length;
            }
            return original;
        }
        var result = new DebugOrigins(generated, sites, span => span.End <= app.Text.Length
            ? Frame(app, span)
            : Frame(library, TextSpan.FromBounds(InLibrary(span.Start), InLibrary(span.End))));
        result.Documents.Add(app.Path, app.Text);
        result.Documents.Add(library.Path, library.Text);
        return result;
    }
}
