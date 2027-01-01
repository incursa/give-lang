// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>One immutable project snapshot. File I/O is confined to Load.
/// V3 has one binding contract. V1 and v2 require explicit compatibility profiles.</summary>
public sealed record GiveProject(string Profile, SyntaxTree Tree)
{
    public bool CheckedCollections { get; init; }

    /// <summary>Shared by the CLI, console application and source composer.</summary>
    public static bool IsSourcePath(string path) =>
        path.EndsWith(".gv", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".give", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".msf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Count bytes in a source snapshot, preserving the first bad
    /// UTF-16 position when a package or an editor contains an unpaired surrogate.</summary>
    public static int SourceByteCount(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try { return new UTF8Encoding(false, true).GetByteCount(source.Text); }
        catch (EncoderFallbackException error)
        {
            throw new GiveSourceError(source,
                new("MS5114", "Unpaired surrogate in source.", new(error.Index, 1))).Invalid();
        }
    }

    private sealed record UnifiedManifest(string Schema, string Source);
    private sealed record Manifest(string Schema, string Profile, string Source);

    // Reuse the v3 manifest contract for unsaved editor snapshots. A caller
    // supplies the sibling name. No paths from the buffer are followed.
    public static void CheckUnifiedManifest(string manifest, string sourceName)
    {
        if (Encoding.UTF8.GetByteCount(manifest) > 16384)
            throw new InvalidDataException("Expected a manifest up to 16 KiB.");
        var header = Format.Parse<UnifiedManifest>(manifest);
        if (header.Schema != "give.project.v3" || header.Source != sourceName)
            throw new InvalidDataException("Expected give.project.v3 naming this source.");
        CheckSibling(sourceName);
    }

    private static void CheckSibling(string source)
    {
        if (!(source.EndsWith(".gv", StringComparison.Ordinal) || source.EndsWith(".give", StringComparison.Ordinal)) ||
            Path.GetFileNameWithoutExtension(source).Length == 0 ||
            source.IndexOfAny(['/', '\\', ':']) >= 0 || source.Any(char.IsControl))
            throw new InvalidDataException("Expected a sibling .gv file.");
    }

    /// <summary>The explicit frozen build accepts a standalone .gv file. Any
    /// adjacent project still controls the source profile and sibling name.</summary>
    public static SyntaxTree LoadFrozen(string path) => LoadStandalone(path, "Frozen tables require a Give v3 source.");

    /// <summary>Read explicit Give syntax, honoring any adjacent project selection.</summary>
    public static SyntaxTree LoadStandalone(string path) => LoadStandalone(path, "Expected a Give v3 source.");

    private static SyntaxTree LoadStandalone(string path, string profileError)
    {
        if ((path.EndsWith(".gv", StringComparison.Ordinal) || path.EndsWith(".give", StringComparison.Ordinal))
            && !Path.Exists(path + ".json"))
        {
            CheckSibling(Path.GetFileName(path));
            return SyntaxTree.ParseGiveText(new SourceText(Read(path, 1 << 20), Path.GetFileName(path)));
        }
        var project = Load(path);
        if (project.Profile != "give") throw new InvalidDataException(profileError);
        return project.Tree;
    }

    public static GiveProject LoadForCheck(string path)
    {
        if ((path.EndsWith(".gv", StringComparison.Ordinal) || path.EndsWith(".give", StringComparison.Ordinal))
            && !Path.Exists(path + ".json"))
        {
            var source = LoadFrozen(path);
            if (DataCompiler.IsFrozenSource(source) || DataCompiler.IsCollectionSource(source)) return new("give", source);
        }
        return Load(path);
    }

    public static GiveProject Load(string path) => Load(path, out _);

    /// <summary>Reconstruct the serial and array rules of a v6–v26 bundle.
    /// The verifier compares the entire rebuilt archive with the original.
    /// The v1–v5 reader already uses the original expansion rules.</summary>
    public GiveProject ForBundleReplay(string schema)
    {
        if (Tree.Root.UsesFieldEquality)
            throw new InvalidDataException("GV2131: Use a scoped module for field equality. Source bundles cannot carry this declaration.");
        if (Tree.Root.UsesBoundedTailCalls)
            throw new InvalidDataException("Bounded tail calls require give.bundle.v39.");
        if (DataCompiler.UsesPrivateCollections(Tree.Root))
            throw new InvalidDataException("Private collection fields in arrays require give.bundle.v38.");
        if (Tree.Root.UsesCursorLoops)
            throw new InvalidDataException("Cursor loops require give.bundle.v37.");
        if (Tree.Root.UsesUnions)
            throw new InvalidDataException("Closed unions require give.bundle.v36.");
        if (Tree.Root.UsesCountedStart)
            throw new InvalidDataException("Explicit loop starts require give.bundle.v35.");
        if (Tree.Root.UsesGenericStatements)
            throw new InvalidDataException("Generic statements require give.bundle.v34.");
        if (Tree.Root.RequiresRecordSyntax)
            throw new InvalidDataException("Constructed record fields and fixed type arguments require give.bundle.v33.");
        if (DataCompiler.UsesInferredCalls(Tree.Root))
            throw new InvalidDataException("Inferred generic calls require give.bundle.v32.");
        if (Tree.Root.UsesExtendedCollections)
            throw new InvalidDataException("Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require give.bundle.v31.");
        if (Tree.Root.UsesForeachProjection)
            throw new InvalidDataException("Projected generic foreach requires give.bundle.v30.");
        if (Tree.Root.UsesTrailingCommaOrGenericForeach)
            throw new InvalidDataException("Trailing commas and generic foreach require give.bundle.v28.");
        if (Profile != "give" || !Enumerable.Range(6, 26 - 6 + 1).Any(i => schema == $"give.bundle.v{i}") ||
            Tree.Root.UsesArrays && schema is not ("give.bundle.v21" or "give.bundle.v22" or "give.bundle.v23"
                or "give.bundle.v24" or "give.bundle.v25" or "give.bundle.v26"))
            throw new InvalidDataException("Expected a Give v3 bundle v6 through v26. Arrays require v21 or later.");
        return this with { Tree = Tree.WithArchivedBinding() };
    }

    public static GiveProject Load(string path, out string manifest)
    {
        string? requested = null;
        if (path.EndsWith(".gv", StringComparison.Ordinal) || path.EndsWith(".give", StringComparison.Ordinal))
        {
            requested = Path.GetFileName(path);
            path += ".json";
        }
        if (!path.EndsWith(".gv.json", StringComparison.Ordinal) && !path.EndsWith(".give.json", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a .gv.json project.");
        var file = Path.GetFullPath(path);
        manifest = Read(file, 16384);
        var root = Format.Parse<JsonElement>(manifest);
        var project = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schema", out var version)
            && version.ValueKind == JsonValueKind.String && version.ValueEquals("give.project.v3")
            ? new Manifest("give.project.v3", "give", Format.Parse<UnifiedManifest>(manifest).Source)
            : Format.Parse<Manifest>(manifest);
        if (project is not ({ Schema: "give.project.v3", Profile: "give" } or
            { Schema: "give.project.v2", Profile: "records" or "segments" } or
            { Schema: "give.project.v1", Profile: "integer" or "text" or "data" or "records" or "segments" }))
            throw new InvalidDataException("Expected give.project.v3 or a supported v1 or v2 profile.");
        string source = project.Source;
        if (requested != null && requested != source)
            throw new InvalidDataException("The adjacent project names a different source file.");
        CheckSibling(source);
        string text = Read(Path.Combine(Path.GetDirectoryName(file)!, source), 1 << 20);
        var input = new SourceText(text, source);
        var tree = project.Profile == "give" ? SyntaxTree.ParseGiveText(input) : SyntaxTree.ParseText(input);
        return new(project.Profile, tree) { CheckedCollections = project.Schema == "give.project.v2" };
    }

    private static string Read(string path, int limit)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Project and source files must not be links.");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit)
            throw new InvalidDataException($"{Path.GetFileName(path)} has {stream.Length} bytes, exceeding {limit} allowed bytes.");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw new InvalidDataException("File changed while loading.");
        string text;
        try { text = new UTF8Encoding(false, true).GetString(data); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} has invalid UTF-8 at byte offset {error.Index}.", error);
        }
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    public GiveAnalysis Analyze() => Analyze(GiveTextMode.Inline);

    public GiveAnalysis Analyze(GiveTextMode textMode)
    {
        if (Profile == "give") return DataCompiler.BindGive(Tree, textMode).Plan();
        if (textMode != GiveTextMode.Inline)
            throw new InvalidDataException("Legacy text expansion only applies to Give v3 projects.");
        if (Profile == "segments") return DataCompiler.AnalyzeSegments(Tree, CheckedCollections);
        if (Profile == "records") return DataCompiler.AnalyzeRecords(Tree, CheckedCollections);
        var bound = SourceProfile.Analyze(Tree, Profile);
        return bound.Give?.Plan() ?? new(null, bound.Diagnostics);
    }
}

public sealed record GiveAnalysis(PipelinePlan? Pipeline, ImmutableArray<Diagnostic> Diagnostics,
    SegmentPlan? Segments = null)
{
    public ImmutableDictionary<string, ImmutableArray<TextSpan>> Locations { get; init; } = ImmutableDictionary<string, ImmutableArray<TextSpan>>.Empty;
    public ScalarPlan? Scalar { get; init; }
    public TransformPlan? Transform { get; init; }
    public EntryPackage? Entries { get; init; }
}
