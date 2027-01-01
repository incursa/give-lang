// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

// Read each selected document once. The raw digest covers a possible
// UTF-8 BOM. The compiler and the editor use the decoded text for spans.
internal static class ReplayFiles
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static byte[] ReadSnapshot(string path, int limit)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Project and source files must not be links.");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException($"File exceeds {limit} bytes.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("File changed while loading.");
        return bytes;
    }

    private static string Read(string path, int limit, out string digest)
    {
        var bytes = ReadSnapshot(path, limit);
        digest = Hash(bytes);
        var text = Utf8.GetString(bytes);
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    internal static SourceText Saved(string path, bool required, out string digest, out string? project,
        string? diagnosticRole = null)
    {
        // Portable replay identities use the basename. The local publisher
        // must distinguish two selected files even when their names coincide.
        string name = Path.GetFileName(path);
        string label = diagnosticRole == null ? name : $"{diagnosticRole} {Path.GetFullPath(path)}";
        bool checkingProject = false;
        try
        {
            if (!name.EndsWith(".gv", StringComparison.Ordinal))
                throw new InvalidDataException("Select a saved .gv file.");
            project = null;
            if (required || Path.Exists(path + ".json"))
            {
                checkingProject = true;
                string manifest = Read(path + ".json", 16384, out project);
                GiveProject.CheckUnifiedManifest(manifest, name);
                checkingProject = false;
            }
            return new(Read(path, 1 << 20, out digest), label);
        }
        catch (Exception error) when (diagnosticRole != null && error is IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException(checkingProject
                ? $"{label}.json: Expected a give.project.v3 project naming '{name}'. Check the adjacent project file."
                : $"{label}: {error.Message}", error);
        }
    }

    internal sealed record FolderPair(SourceText Caller, GiveModule Library, GiveLinkedScalar Link,
        string SourceSha256, string? ManifestSha256, string LibrarySha256, string? LibraryManifestSha256,
        string PlanSha256);

    internal sealed record FolderSource(SourceText Text, string SourceSha256, string? ManifestSha256);

    internal static FolderSource ReadFolderSource(string path, bool caller)
    {
        var source = Saved(path, caller, out var digest, out var manifest, caller ? "Caller" : "Library");
        return new(source, digest, manifest);
    }

    // Live requests require this exact two-document scalar link. A saved
    // test may report this link's identity in addition to its package check.
    // LinkForReplay checks the module, including unused hooks, before main.
    internal static FolderPair BindFolder(string caller, string helper)
    {
        if (!Path.IsPathFullyQualified(caller) || !Path.IsPathFullyQualified(helper) ||
            Path.GetFullPath(caller) == Path.GetFullPath(helper))
            throw new InvalidDataException("Select a caller and a different saved library.");
        var library = ReadFolderSource(helper, false);
        return BindFolder(ReadFolderSource(caller, true), library);
    }

    internal static FolderPair BindFolder(FolderSource caller, FolderSource helper)
    {
        var module = GiveModule.Create(helper.Text);
        var link = module.LinkForReplay(SyntaxTree.ParseGiveText(caller.Text));
        if (link.Sources.Length != 2 || link.Plan.UsesBlocks || link.Plan.UsesIteration)
            throw new InvalidDataException("Select one pure int main(int) body without loops.");
        return new(caller.Text, module, link, caller.SourceSha256, caller.ManifestSha256, helper.SourceSha256,
            helper.ManifestSha256, Hash(Utf8.GetBytes(ScalarDocument(link.Plan))));
    }

    internal static string ScalarDocument(ScalarPlan plan)
    {
        string json = plan.Write();
        int limit = plan.HasTextConstants || plan.HasByteConstants || plan.HasLineConstants
            ? ScalarPlan.MaxBytes : ScalarPlan.LegacyMaxBytes;
        return Encoding.UTF8.GetByteCount(json) < limit ? json + '\n' : json;
    }

    internal static object Locate(IReadOnlyList<SourceText> sources, GiveLinkSite site)
    {
        var source = sources[site.Document];
        var (line, column) = source.GetLinePosition(site.Span.Start);
        var (endLine, endColumn) = source.GetLinePosition(site.Span.End);
        return new { site.Document, site.Span.Start, site.Span.Length, line = line + 1,
            column = column + 1, endLine = endLine + 1, endColumn = endColumn + 1 };
    }
}
