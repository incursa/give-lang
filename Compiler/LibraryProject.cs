// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Monad.Compiler;

/// <summary>Root-relative file, zero-based UTF-16 range and one-based line and column.</summary>
public sealed record LibraryLocation(string File, int Start, int Length, int Line, int Column);

/// <summary>One snapshot of a local library and its source imports, in dependency-first order.</summary>
public sealed class LibraryProject
{
    private const string Extension = ".msproj.json";
    private const int MaxProjects = 64, MaxSources = 256, MaxManifestBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly SourceText[] files;
    private readonly int[] starts;

    public string Assembly { get; }
    public string Type { get; }
    public ImmutableArray<string> Exports { get; }
    /// <summary>Caller-supplied callbacks, in root manifest order. Source imports add no callbacks.</summary>
    public ImmutableArray<ClrImport> ClrImports { get; }
    /// <summary>The exact parsed snapshots in dependency order, with project-relative paths.</summary>
    public ImmutableArray<SourceText> Sources => [.. files];
    public SyntaxTree Tree { get; }
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    private LibraryProject(ValidatedManifest manifest, SourceText[] sources, string name)
    {
        Assembly = manifest.Assembly;
        Type = manifest.Type;
        Exports = manifest.Exports;
        ClrImports = manifest.ClrImports;
        files = sources;
        starts = new int[files.Length];

        // Parse independently so an unfinished declaration or comment cannot consume
        // the next file. A separator also terminates a final line comment without
        // changing any file-local offsets, including an insertion at EOF.
        var combined = new StringBuilder();
        var errors = ImmutableArray.CreateBuilder<Diagnostic>();
        for (int i = 0; i < files.Length; i++)
        {
            if (i > 0) combined.Append('\n');
            int start = starts[i] = combined.Length;
            var tree = SyntaxTree.ParseText(files[i]);
            foreach (var error in tree.Diagnostics)
                errors.Add(error with { Span = new(start + error.Span.Start, error.Span.Length) });
            combined.Append(files[i].Text);
        }
        Diagnostics = errors.ToImmutable();
        Tree = SyntaxTree.ParseText(combined.ToString(), name);
    }

    public LibraryLocation Locate(TextSpan span)
    {
        int i = Array.BinarySearch(starts, span.Start);
        if (i < 0) i = ~i - 1;
        int offset = span.Start - starts[i];
        var file = files[i];
        if (span.End - starts[i] > file.Text.Length)
            throw new InvalidDataException($"Span [{span.Start}, {span.End}) extends outside '{file.Path}'.");
        var (line, column) = file.GetLinePosition(offset);
        return new(file.Path, offset, span.Length, line + 1, column + 1);
    }

    /// <summary>Read the root callback contracts from a manifest snapshot without accessing the filesystem.</summary>
    /// <remarks>Checks the schema, UTF-8 budget and direct paths. Use Load to follow imports and check files.</remarks>
    public static ImmutableArray<ClrImport> ParseClrImports(string manifest)
    {
        try
        {
            if (manifest is null || manifest.Length > MaxManifestBytes || Utf8.GetByteCount(manifest) > MaxManifestBytes)
                throw new InvalidDataException($"Expected a project manifest of at most {MaxManifestBytes} UTF-8 bytes.");
            if (manifest.StartsWith('\uFEFF')) manifest = manifest[1..];
            var project = Format.Parse<Manifest>(manifest);
            var validated = project.Validate(root: true);
            if (project.Sources.Select(p => Resolve("root", p, ".msf")).Distinct(Paths).Count() > MaxSources)
                throw new InvalidDataException($"Library exceeds {MaxSources} source files.");
            if (project.Imports.Select(p => Resolve("root", p, Extension)).Distinct(Paths).Count() >= MaxProjects)
                throw new InvalidDataException($"Library exceeds {MaxProjects} projects.");
            return validated.ClrImports;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid library manifest. {error.Message}", error);
        }
    }

    public static LibraryProject Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(Extension, StringComparison.Ordinal))
            throw new InvalidDataException($"Expected a {Extension} project path.");
        try
        {
            string full = Path.GetFullPath(path);
            return new Loader(Path.GetDirectoryName(full)!).Load(Path.GetFileName(full));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or InvalidOperationException)
        {
            throw new InvalidDataException($"Cannot load library project '{path}'. {error.Message}", error);
        }
    }

    private sealed record ValidatedManifest(string Assembly, string Type, ImmutableArray<string> Exports,
        ImmutableArray<ClrImport> ClrImports);

    // Require the literal wire spellings. Enum parsing would also accept numeric values.
    private sealed record ClrDeclaration(string Name, string Input, string Output, string Effect)
    {
        // Format.Parse honors setter nullability. Omission selects unary, explicit null is invalid.
        [DisallowNull]
        public string? SecondInput { get; init; }

        [DisallowNull]
        public string? Resource { get; init; }

        public ImmutableArray<string> Groups { get; init; }

        public ClrImport Parse()
        {
            TextKind Kind(string field, string value) => value switch
            {
                "int" => TextKind.Int,
                "text" => TextKind.Text,
                "bytes" => TextKind.Bytes,
                "lines" => TextKind.Lines,
                _ => throw new InvalidDataException(
                    $"CLR import '{Name}' requires {field} 'int', 'text', 'bytes' or 'lines'.")
            };

            return new(Name, Kind("input", Input), Kind("output", Output), Effect switch
            {
                "pure" => ClrEffect.Pure,
                "read" => ClrEffect.Read,
                "ordered" => ClrEffect.Ordered,
                _ => throw new InvalidDataException($"CLR import '{Name}' requires effect 'pure', 'read' or 'ordered'.")
            }, SecondInput is null ? null : Kind("secondInput", SecondInput)) { Resource = Resource, Groups = Groups };
        }
    }

    private sealed record Manifest(string Assembly, string Type, string[] Sources, string[] Exports)
    {
        public string[] Imports { get; init; } = [];

        // Default means absent. Even an empty array is a root-only declaration.
        public ImmutableArray<ClrDeclaration?> ClrImports { get; init; }

        public ValidatedManifest Validate(bool root)
        {
            // CLR identifiers do not reserve the source language's keywords.
            static bool Qualified(string name) => name.Length <= 200 && name.Split('.').All(part =>
                part.Length != 0 && SyntaxFacts.IsIdentifierStartCharacter(part[0]) &&
                part.All(SyntaxFacts.IsIdentifierPartCharacter));

            if (!Qualified(Assembly) || Assembly.Equals("Monad.Runtime", StringComparison.OrdinalIgnoreCase) ||
                Assembly.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
                Assembly.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid or reserved assembly name.");
            if (!Qualified(Type))
                throw new InvalidDataException("Expected a qualified type name of at most 200 characters.");
            if (Sources.Length == 0 && Imports.Length == 0)
                throw new InvalidDataException("Expected sources or imported projects.");
            if (Exports.Length > 64 || (root && Exports.Length == 0))
                throw new InvalidDataException("Expected at most 64 exports and at least one in the root project.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var export in Exports)
                if (export is not { Length: <= 200 } || !SyntaxFacts.IsValidIdentifier(export) || !names.Add(export))
                    throw new InvalidDataException($"Invalid or duplicate export '{export}'.");

            if (ClrImports.IsDefault) return new(Assembly, Type, [.. Exports], []);
            if (!root) throw new InvalidDataException("Only the root project can declare clrImports.");
            ImmutableArray<ClrImport> callbacks = [.. ClrImports.Select(item =>
                item?.Parse() ?? throw new InvalidDataException("Expected a declaration in clrImports."))];
            ClrImport.ValidateAll(callbacks);
            foreach (var callback in callbacks)
                if (names.Contains(callback.Name))
                    throw new InvalidDataException($"CLR import '{callback.Name}' conflicts with an export.");
            return new(Assembly, Type, [.. Exports], callbacks);
        }
    }

    private static string Resolve(string owner, string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path) || (!path.EndsWith(extension, StringComparison.Ordinal) &&
            !(extension == ".msf" && (path.EndsWith(".gv", StringComparison.Ordinal) || path.EndsWith(".give", StringComparison.Ordinal)))) ||
            Path.IsPathRooted(path) || path.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            path.Any(char.IsControl))
            throw new InvalidDataException($"Expected a relative {extension} path in '{owner}', got '{path}'.");

        // Normalize relative to the declaring manifest, including for unsaved projects.
        var parts = new List<string>(owner.Split('/'));
        parts.RemoveAt(parts.Count - 1);
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else throw new InvalidDataException($"Path '{path}' in '{owner}' leaves the library root.");
        }
        return string.Join('/', parts);
    }

    private sealed class Loader(string root)
    {
        private readonly Dictionary<string, ValidatedManifest?> projects = new(Paths);
        private readonly HashSet<string> seen = new(Paths);
        private readonly List<SourceText> files = [];
        private int remaining = 1024 * 1024;

        public LibraryProject Load(string file)
        {
            var manifest = Visit(file);
            return new(manifest, files.ToArray(), file);
        }

        private ValidatedManifest Visit(string file)
        {
            // Null is a project on the current DFS stack. A completed project
            // reached through another import path contributes no more sources.
            if (projects.TryGetValue(file, out var previous))
                return previous ?? throw new InvalidDataException($"Import cycle at '{file}'.");
            if (projects.Count >= MaxProjects)
                throw new InvalidDataException($"Library exceeds {MaxProjects} projects.");
            projects.Add(file, null);
            var json = Read(file, MaxManifestBytes, out _);
            Manifest manifest;
            ValidatedManifest validated;
            try
            {
                manifest = Format.Parse<Manifest>(json);
                validated = manifest.Validate(projects.Count == 1);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"Invalid project '{file}'. {error.Message}", error);
            }

            foreach (var import in manifest.Imports)
                Visit(Resolve(file, import, Extension));
            foreach (var source in manifest.Sources)
            {
                string path = Resolve(file, source, ".msf");
                if (!seen.Add(path)) continue;
                if (seen.Count > MaxSources)
                    throw new InvalidDataException($"Library exceeds {MaxSources} source files.");
                string text = Read(path, remaining, out int bytes);
                remaining -= bytes;
                files.Add(new SourceText(text, path));
            }
            projects[file] = validated;
            return validated;
        }

        private string Read(string file, int budget, out int count)
        {
            string path = root;
            foreach (string part in file.Split('/'))
            {
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Links are not allowed in library path '{file}'.");
            }

            using var stream = File.OpenRead(path);
            long length = stream.Length;
            if (length > budget)
                throw new InvalidDataException($"'{file}' exceeds the remaining library budget of {budget} bytes.");
            count = (int)length;
            var bytes = new byte[count];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException($"'{file}' changed while loading.");
            var content = bytes.AsSpan();
            if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
            try { return Utf8.GetString(content); }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException($"'{file}' is not valid UTF-8.", error);
            }
        }
    }
}
