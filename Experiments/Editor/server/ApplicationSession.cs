// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Editor;

// Source composition is opt-in. Paths can identify selected documents only.
// No filesystem probes, module downloads or host invocations during editing.
internal sealed class ApplicationSession
{
    private sealed record Part(string Name, string Source, string? Library);
    private readonly List<Part> parts = [];
    private readonly ImmutableArray<ScalarEntry> entries;
    internal readonly HashSet<string> Inputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(SourceText, SyntaxNode)>> visible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(SourceText, SyntaxNode)>> exports = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, TextSpan), GiveConstantInfo> constants = [];
    internal GiveConstantInfo? ConstantAt(string path, TextSpan declaration) => constants.GetValueOrDefault((path, declaration));
    private readonly HashSet<TypeDeclarationSyntax> ports = new(ReferenceEqualityComparer.Instance);
    internal ScalarComposition? Library { get; private set; }

    // The manifest selection is fixed. Declarations, constants and port
    // identities belong to a single check of the selected source versions.
    internal ApplicationSession(ApplicationSession selection)
    {
        parts = selection.parts;
        entries = selection.entries;
        Inputs = selection.Inputs;
    }

    internal ApplicationSession(JsonElement request, HashSet<string> members)
    {
        var uri = new Uri(request.GetProperty("uri").GetString()!, UriKind.Absolute);
        if (!uri.IsFile || uri.IsUnc || uri.Host.Length != 0 || !uri.LocalPath.EndsWith(".json", StringComparison.Ordinal))
            throw new InvalidDataException("Select a local Give application manifest.");
        string folder = Path.GetDirectoryName(uri.LocalPath)!;
        var paths = members.ToDictionary(key => Path.GetFullPath(new Uri(key).LocalPath), StringComparer.Ordinal);
        var data = new UTF8Encoding(false, true).GetBytes(request.GetProperty("manifest").GetString()!);
        var app = GiveApplicationManifest.Parse(data);
        entries = app.Entries;
        string Select(string relative)
        {
            string path = GiveApplicationManifest.Resolve(folder, relative);
            if (!paths.TryGetValue(path, out string? key))
                throw new InvalidDataException($"Open and select the source '{relative}' for this application.");
            Inputs.Add(key);
            return key;
        }
        foreach (var p in app.Parts)
        {
            if (p is not { Source: { } source, Plan: null, Sha256: null, Module: null, ModuleSha256: null })
                throw new InvalidDataException("Use give compose for pinned plans or modules. Select source parts here.");
            parts.Add(new(p.Name, Select(source), p.Library == null ? null : Select(p.Library)));
        }
        foreach (var group in parts.GroupBy(p => p.Source))
            if (group.Select(p => p.Library).Distinct().Count() > 1 || parts.Any(p => p.Library == group.Key))
                throw new InvalidDataException("An open source needs one unambiguous library context.");
    }

    internal IEnumerable<(SourceText, SyntaxNode)> VisibleFrom(string uri, GivePackage? package)
    {
        if (Inputs.Contains(uri)) return visible.GetValueOrDefault(uri) ?? [];
        if (package == null) return [];
        return package.ScalarImportsFrom(uri).SelectMany(name => exports[name]).Distinct();
    }

    internal bool IsPort(TypeDeclarationSyntax type) => ports.Contains(type);

    internal void Check(Dictionary<string, Document> documents, ref string focus)
    {
        constants.Clear();
        visible.Clear();
        exports.Clear();
        ports.Clear();
        Library = null;
        var modules = new Dictionary<string, GiveModule>(StringComparer.Ordinal);
        var plans = new Dictionary<string, ScalarPlan>(StringComparer.Ordinal);
        var bodies = ImmutableArray.CreateBuilder<ScalarPart>();
        foreach (var part in parts)
        {
            GiveModule? module = null;
            if (part.Library is { } lib && !modules.TryGetValue(lib, out module))
            {
                focus = lib;
                var tree = documents[lib].Tree;
                if (tree.Tokens[0].Text == "namespace")
                    throw new InvalidDataException("Use a flat source library here. Bind scoped sources as package files.");
                modules.Add(lib, module = GiveModule.Create("Local", tree));
            }
            focus = part.Source;
            var source = documents[part.Source].Tree;
            if (!plans.TryGetValue(part.Source, out var plan))
            {
                var binding = module?.Link(source) ?? DataCompiler.BindGive(source);
                var result = binding.Plan();
                if (!result.Diagnostics.IsEmpty)
                {
                    var issue = result.Diagnostics[0];
                    int offset = source.SourceText.Text.Length + 1;
                    if (issue.Span.Start >= offset && part.Library != null)
                        throw new ApplicationIssue(part.Library, issue with
                            { Span = new(issue.Span.Start - offset, issue.Span.Length) });
                    throw new ApplicationIssue(part.Source, issue);
                }
                plan = result.Scalar ?? throw new InvalidDataException($"'{part.Name}' requires an owned scalar plan.");
                plans.Add(part.Source, plan);
                foreach (var (span, fact) in binding.Constants)
                {
                    // LinkModule places library tokens one past consumer EOF.
                    int offset = source.SourceText.Text.Length + 1;
                    if (span.Start < offset) constants[(part.Source, span)] = fact;
                    else if (part.Library != null)
                        constants[(part.Library, new(span.Start - offset, span.Length))] = fact;
                }
                if (part.Library != null)
                {
                    var tree = documents[part.Library].Tree;
                    visible[part.Source] = [.. tree.Root.Types.Cast<SyntaxNode>().Concat(tree.Root.Functions)
                        .Select(d => (tree.SourceText, d))];
                }
            }
            bodies.Add(module?.DescribePart(part.Name, plan) ?? new(part.Name, plan));
        }
        var library = ScalarComposition.Create(bodies.ToImmutable(), entries);
        var byName = parts.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var projections = new Dictionary<(string File, string Port), TypeDeclarationSyntax>();
        foreach (var entry in entries)
        {
            var first = byName[entry.Calls[0]];
            var last = byName[entry.Calls[^1]];
            string name = entry.Name[(entry.Name.LastIndexOf('.') + 1)..];
            var tree = documents[first.Source].Tree;
            var main = tree.Root.Functions.Single(f => f.Name.Text == "main");
            var end = documents[last.Source].Tree.Root.Functions.Single(f => f.Name.Text == "main");
            var targets = exports[entry.Name] = [];
            // The named route starts at the first main. Its result belongs
            // to the last one. Only transported fields cross this boundary.
            string Port(Part part, string type)
            {
                if (!type.StartsWith("record.", StringComparison.Ordinal)) return type;
                var origins = new[] { part.Source, part.Library }.OfType<string>().Select(key => documents[key].Tree);
                foreach (var (port, layout, _) in RecordLayout.Ports(type))
                foreach (var origin in origins)
                {
                    var product = origin.Root.Types.FirstOrDefault(t => t.Name.Text == layout.Name &&
                        t.Kind == DeclarationKind.Record);
                    if (product == null) continue;
                    if (!projections.TryGetValue((origin.SourceText.Path, port), out var projection))
                    {
                        var fields = product.Fields.Where(f => layout.Fields.Any(s => s.Name == f.Name.Text)).ToImmutableArray();
                        projection = new TypeDeclarationSyntax(product.Name, null, product.Span)
                            { Kind = DeclarationKind.Record, Fields = fields };
                        projections.Add((origin.SourceText.Path, port), projection);
                        ports.Add(projection);
                    }
                    targets.Add((origin.SourceText, projection));
                    break;
                }
                return type.Split('.')[1];
            }
            string result = Port(last, library.OutputPort(entry.Name));
            var signature = main with
            {
                Name = main.Name with { Text = name },
                ReturnType = end.ReturnType! with { Text = result },
                ParameterTypes = library.InputPort(entry.Name) is { } input
                    ? [main.ParameterTypes[0] with { Text = Port(first, input) }] : []
            };
            targets.Add((tree.SourceText, signature));
        }
        Library = library;
    }
}

internal sealed class ApplicationIssue(string uri, Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    internal string Uri => uri;
    internal Diagnostic Issue => diagnostic;
}
