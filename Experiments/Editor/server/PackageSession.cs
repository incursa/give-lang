// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

// A single opt-in set of already open, versioned documents. The LSP never
// reads sibling files or follows an import to a filesystem path.
internal sealed class PackageSession(IEnumerable<string> members, ApplicationSession? application, PackageRun? run)
{
    internal PackageRun? Run { get; } = run;
    internal HashSet<string> Members { get; } = new(members, StringComparer.Ordinal);
    private GivePackage? lastGood;
    private GiveCompilation? lastCompilation;
    internal GiveSemanticModel? Semantics(SyntaxTree tree) => Valid ? lastCompilation?.GetSemanticModel(tree) : null;

    // Keep the previous successful build only as an input to invalidation.
    // Existing readers keep their session, including after a failed edit.
    internal PackageSession Next() => new(Members, application == null ? null : new(application), Run)
        { lastGood = lastGood, lastCompilation = lastCompilation };
    internal GivePackage? Current { get; private set; }
    internal ImmutableArray<(SourceText Source, ApplicationSites Sites)> ConsoleSources { get; private set; } = [];
    internal bool Valid { get; private set; }
    internal int? EntryCount => Current switch { null => null, { HasEntries: false } => 0, _ => Current.Model.Exports.Length };
    internal string? CompositionHash { get; private set; }
    internal string? PackageHash { get; private set; }
    internal bool IsPort(TypeDeclarationSyntax type) => Valid && application?.IsPort(type) == true;
    internal IEnumerable<(SourceText Source, SyntaxNode Declaration)> VisibleFrom(string uri)
    {
        if (!Valid) return [];
        if (application == null) return Current!.VisibleFrom(uri);
        var scalar = application.VisibleFrom(uri, Current);
        return application.Inputs.Contains(uri) ? scalar : Current!.VisibleFrom(uri).Concat(scalar);
    }

    internal GivePackage? BoundEntries(string uri) => Valid && application?.Inputs.Contains(uri) != true ? Current : null;
    internal GiveConstantInfo? ConstantAt(string path, TextSpan declaration) => !Valid ? null :
        application?.Inputs.Contains(path) == true ? application.ConstantAt(path, declaration) :
        Current?.ConstantAt(path, declaration);

    internal string? FailedFile { get; private set; }
    private Diagnostic? issue;
    internal Diagnostic? Problem(string uri) => uri == FailedFile ? issue : null;

    // Never share the validation cache or application state with a speculative binding.
    internal PackageSession? CompletionCopy() => application == null && Members.Count <= 16 &&
        (Run?.Modules.Length ?? 0) <= 4 ? new(Members, null, Run) : null;

    internal void Check(Dictionary<string, Document> documents, string focus)
    {
        // Old results can be used for invalidation only. Never offer an
        // import from a failed snapshot as the definition of a current name.
        Current = null;
        ConsoleSources = [];
        Valid = false;
        CompositionHash = PackageHash = null;
        FailedFile = null;
        issue = null;
        try
        {
            string primary = focus;
            if (application != null)
            {
                int bytes = 0;
                foreach (string uri in Members)
                {
                    focus = uri;
                    var doc = documents[uri];
                    if (doc.Manifest != null) GiveProject.CheckUnifiedManifest(doc.Manifest.TrimStart('\uFEFF'),
                        Path.GetFileName(new Uri(uri).LocalPath));
                    else if (application.Inputs.Contains(uri))
                        throw new InvalidDataException("Each scalar project and source library needs a give.project.v3.");
                    int length = GiveProject.SourceByteCount(doc.Source);
                    if (length > 1 << 20 || (bytes += length) > 8 << 20)
                        throw new InvalidDataException("Exceeded 1 MiB per document or 8 MiB per open application.");
                }
                application.Check(documents, ref focus);
            }
            var sources = Members.Where(uri => application?.Inputs.Contains(uri) != true)
                .Select(uri => documents[uri].Source).ToImmutableArray();
            focus = primary;
            GivePackage? candidate;
            GiveCompilation? compilation = null;
            // Imported angle syntax may need a package parse. Library selection,
            // Console and application composition also have distinct binders.
            if (Run == null && application == null && (Members.All(path => documents[path].InputTree.Namespace != null) ||
                Members.Any(path => documents[path].InputTree.IsConstructed)))
            {
                compilation = new([.. Members.Select(path => documents[path].InputTree)], previous: lastCompilation);
                candidate = compilation.Package;
                if (candidate == null)
                {
                    var problem = compilation.Diagnostics[0];
                    FailedFile = problem.Document?.Path ?? focus;
                    issue = problem.Document == null ? new("GVPACKAGE", problem.Diagnostic.Message, default) : problem.Diagnostic;
                }
            }
            else if (Run?.ConsoleCaller is { } caller)
            {
                focus = caller;
                candidate = GivePackage.ObserveConsole(documents[caller].Source,
                    [.. sources.Where(source => source.Path != caller)], Run.Modules, out var origins);
                ConsoleSources = origins;
            }
            else if (Run is { RecordEntries.IsEmpty: true, Modules.IsEmpty: true } && !sources.IsEmpty)
                candidate = GivePackage.BindEditableLibraries(sources, lastGood);
            else if (Run != null && Run.RecordEntries.IsEmpty && sources.Length + Run.Modules.Length == 2)
                candidate = GivePackage.BindLibraryPair(sources, Run.Modules, lastGood);
            else candidate = sources.Length == 0 ? null : new GivePackage(sources, lastGood, application?.Library,
                modules: Run?.Modules ?? [], recordEntries: Run?.RecordEntries ?? []);
            if (application != null)
            {
                static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
                string composition = Hash(Encoding.UTF8.GetBytes(application.Library!.Write()));
                PackageHash = candidate?.HasEntries == true ? Hash(candidate.Model.Write()) : null;
                CompositionHash = composition;
            }
            if (issue == null)
            {
                Current = lastGood = candidate;
                lastCompilation = compilation;
                Valid = true;
            }
        }
        catch (ApplicationIssue failure)
        {
            FailedFile = failure.Uri;
            issue = failure.Issue;
        }
        catch (InvalidDataException error) when (error.InnerException is GiveSourceError source &&
            Members.Contains(source.File.Path))
        {
            FailedFile = source.File.Path;
            issue = source.Issue;
        }
        catch (Exception error) when (error is InvalidDataException or EncoderFallbackException)
        {
            FailedFile = focus;
            issue = new("GVPACKAGE", error.Message, default);
        }
        foreach (string path in Members)
            documents[path] = documents[path].WithImports(this);
    }
}

internal sealed partial class Program
{
    private PackageSession? package;

    private void PublishFile(string uri, bool onlyIfChanged = false)
    {
        var doc = documents[uri];
        if (!doc.RefreshNotices(embeddedEnabled) && onlyIfChanged) return;
        Publish(new { uri, version = doc.Version, diagnostics = doc.PublishedDiagnostics() });
    }

    // Bind and detach can change other documents without advancing their
    // versions. Coalesce edits behind one acknowledged LSP refresh request.
    private bool supportsTokenRefresh, refreshTokens;
    private string? tokenRequest;
    private long tokenSequence;

    private void FlushTokenRefresh()
    {
        if (!refreshTokens || !supportsTokenRefresh || shutdown || tokenRequest != null) return;
        refreshTokens = false;
        tokenRequest = "give.semantic." + ++tokenSequence;
        Send(new { jsonrpc = "2.0", id = tokenRequest, method = "workspace/semanticTokens/refresh" });
    }

    private void Detach()
    {
        if (package == null) return;
        var prior = package;
        refreshTokens = true;
        package = null;
        foreach (var uri in prior.Members)
        {
            documents[uri] = documents[uri].InPackage(null);
            PublishFile(uri);
        }
    }

    private object BindPackage(JsonElement args)
    {
        bool composed = args.TryGetProperty("application", out var application);
        bool runnable = args.TryGetProperty("library", out var library);
        var docs = args.GetProperty("textDocuments");
        if (runnable && (composed || docs.GetArrayLength() == 0))
            throw new RpcError(-32602, "Select library consumers without an application manifest.");
        if (docs.GetArrayLength() > 64) throw new RpcError(-32602, "Select at most 64 Give sources.");
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in docs.EnumerateArray())
        {
            string uri = item.GetProperty("uri").GetString()!;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var file) || !file.IsFile || file.IsUnc ||
                Path.GetExtension(file.LocalPath) != ".gv" || !files.Add(uri) ||
                !documents.TryGetValue(uri, out var doc) || doc.Selection != "auto" || !composed && !runnable && doc.Manifest != null)
                throw new RpcError(-32602, composed || runnable ? "Expected distinct open local .gv files in Auto." :
                    "Expected distinct open local .gv files in Auto without sibling projects.");
            if (runnable && doc.Manifest != null)
                GiveProject.CheckUnifiedManifest(doc.Manifest.TrimStart('\uFEFF'), Path.GetFileName(file.LocalPath));
            if (item.GetProperty("version").GetInt32() != doc.Version)
                throw new RpcError(-32801, "Document changed. Bind the current versions.");
        }
        // Validate before replacing the open set. Empty means explicit detach.
        ApplicationSession? parts = null;
        if (composed)
        {
            try { parts = new(application, files); }
            catch (JsonException error) { throw new RpcError(-32602, "Invalid Give application. " + error.Message); }
        }
        // Choose a host only at explicit bind time. A later edit cannot
        // turn an ordinary package into a Console runner or move its main.
        string? consoleCaller = null;
        if (runnable)
            foreach (var uri in files.Where(uri => documents[uri].Tree.ImportsConsole))
            {
                if (consoleCaller != null || documents[uri].Manifest == null)
                    throw new RpcError(-32602, "Select one Console project with its give.project.v3 and pure libraries.");
                consoleCaller = uri;
            }
        PackageRun? run = runnable ? new(library, consoleCaller) : null;
        Detach();
        if (files.Count == 0) return new { documents = 0 };
        package = new(files, parts, run);
        foreach (string uri in files) documents[uri] = documents[uri].InPackage(package);
        package.Check(documents, files.First());
        refreshTokens = true;
        foreach (string uri in files) PublishFile(uri);
        if (run?.ConsoleCaller != null)
            return new { documents = files.Count, valid = package.Valid, entries = package.EntryCount, id = run.Id, consoleCaller };
        if (run != null)
            return new { documents = files.Count, valid = package.Valid, entries = package.EntryCount, id = run.Id };
        if (parts != null)
        {
            return new { documents = files.Count, valid = package.Valid,
                entries = package.Valid ? package.EntryCount ?? parts.Library!.Entries.Count : (int?)null,
                composition = package.CompositionHash, package = package.PackageHash };
        }
        return new { documents = files.Count, valid = package.Valid, entries = package.EntryCount };
    }

    private void PackageChange(string uri)
    {
        string? stale = package!.FailedFile;
        package = package.Next();
        package.Check(documents, uri);
        refreshTokens = true;
        if (stale != null && stale != uri && stale != package.FailedFile) PublishFile(stale);
        if (package.FailedFile != null && package.FailedFile != uri) PublishFile(package.FailedFile);
        // A metadata edit can move a warning in a client that required no
        // rebind. A failed snapshot must also withdraw earlier advice.
        foreach (string member in package.Members)
            if (member != uri && member != stale && member != package.FailedFile)
                PublishFile(member, onlyIfChanged: true);
        PublishFile(uri);
    }
}

internal sealed partial class Document
{
    private IEnumerable<(SourceText Source, SyntaxNode Declaration)> OtherSources() =>
        package?.VisibleFrom(uri) ?? [];

    private IEnumerable<TypeDeclarationSyntax> AllRecords() =>
        Tree.Root.Types.Concat(OtherSources().Select(d => d.Declaration).OfType<TypeDeclarationSyntax>());

    // Resolve direct type/function references from the verified open set only.
    // A field or method selector needs a receiver, never a global name match.
    private object? ImportAt(SyntaxToken token, bool definition)
    {
        int prior = PreviousToken(token.Span.Start);
        if (prior >= 0 && Tree.Tokens[prior].Kind == TokenKind.Dot) return null;
        foreach (var (source, declaration) in OtherSources())
        {
            var name = declaration switch
            {
                FunctionSyntax fn => fn.Name,
                TypeDeclarationSyntax type => type.Name,
                _ => null
            };
            if (name?.Text != token.Text) continue;
            if (declaration is FunctionSyntax { TypeParameter: not null } or TypeDeclarationSyntax { TypeParameter: not null })
            {
                if (ImportedUse(token) is not { } template) continue;
                if (definition) return GiveLocation(template.File, template.Name);
                string? label = declaration is TypeDeclarationSyntax ? RecordUse(token) : GenericDescription(token, null);
                return label == null ? null : Hover(token, label);
            }
            if (declaration is FunctionSyntax { ConstantKeyword: not null } &&
                Tree.FindNode(token.Span.Start) is not ReferenceSyntax { Port: null }) continue;
            if (definition) return GiveLocation(source, name);
            if (declaration is FunctionSyntax { ConstantKeyword: not null } constant)
                return Hover(token, ConstantDescription(source.Path, constant));
            return Hover(token, "Give · " + (GiveSignature(token.Text)?.Label ?? token.Text));
        }
        return null;
    }
}
