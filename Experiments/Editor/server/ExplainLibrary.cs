// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using PlanStep = Monad.Computation.Step;
using Site = Monad.Editor.LibrarySources.Site;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Library previews are independent of the ordinary program profile. A request
    // binds only supplied buffers and never opens a file or loads a provider.
    public object ExplainLibrary(string manifest, JsonElement? sources)
    {
        ImmutableArray<ClrImport> imports;
        ImmutableArray<string> exports;
        string[] paths;
        try
        {
            imports = LibraryProject.ParseClrImports(manifest);
            if (manifest.StartsWith('\uFEFF')) manifest = manifest[1..];
            using var json = JsonDocument.Parse(manifest);
            var root = json.RootElement;
            if (root.TryGetProperty("imports", out var projects) && projects.GetArrayLength() != 0)
                throw new InvalidDataException("Library preview does not support project imports.");
            paths = [.. root.GetProperty("sources").EnumerateArray().Select(path => path.GetString()!)];
            if (sources == null && paths.Length != 1)
                throw new InvalidDataException("Provide snapshots for all sources of a multi-file library.");
            if (paths.Length > 256 || paths.Distinct(StringComparer.Ordinal).Count() != paths.Length)
                throw new InvalidDataException("Expected at most 256 distinct library source paths.");
            exports = [.. root.GetProperty("exports").EnumerateArray().Select(name => name.GetString()!)];
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            return new LibraryPreview(uri, version, false, 1,
                [new { target = "manifest", code = "InvalidManifest", message = error.Message, range = (object?)null }],
                [], [], null, sources == null ? null : []);
        }

        var project = sources is { } supplied ? new LibrarySources(paths, supplied, uri, version, Tree) : null;
        var tree = project?.Tree ?? Tree;
        var analysis = project is { Diagnostics.IsEmpty: false }
            ? new LibraryAnalysis([], project.Diagnostics)
            : DataCompiler.AnalyzeLibrary(tree, exports, imports);
        bool complete = analysis.Diagnostics.IsEmpty;
        object DiagnosticInfo(Diagnostic d)
        {
            if (project == null) return new { target = "source", d.Code, d.Message, range = Range(d.Span) };
            var site = project.Locate(d.Span);
            return new { target = "source", d.Code, d.Message, site.Uri, site.Span, site.Range };
        }

        Site Locate(TextSpan span) => project?.Locate(span) ?? new(null, span, Range(span));
        return new LibraryPreview(uri, version, complete, analysis.Diagnostics.Length,
            analysis.Diagnostics.Take(100).Select(DiagnosticInfo), imports.Select(DescribeImport),
            DescribeExports(tree, analysis.Functions, Locate), project?.Sources,
            project == null ? null : complete ? project.Definitions() : []);
    }

    private sealed record LibraryPreview(string Uri, int Version, bool Complete, int DiagnosticCount,
        IEnumerable<object> Diagnostics, IEnumerable<object> Imports, IEnumerable<object> Exports,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LibrarySources.Snapshot[]? Sources,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IEnumerable<object>? Definitions);

    private static IEnumerable<object> DescribeExports(SyntaxTree tree, ImmutableArray<LibraryFunction> functions,
        Func<TextSpan, Site> locate)
    {
        if (functions.IsEmpty) return [];
        // A small helper can expand into many copies of the same path. Bound
        // repeated location and identifier data before serializing the response.
        int frames = 0, nameUnits = 0;
        var declarations = tree.Root.Functions.ToDictionary(f => f.Name.Text, f => f.Name.Span);
        var exports = new List<ExportInfo>(functions.Length);
        foreach (var fn in functions)
        {
            // The shared planner verifies ordered exports and establishes the
            // predecessors across helper and branch boundaries, including skips.
            var plan = fn.ClrImports.Any(i => i.Effect == ClrEffect.Ordered) ? LibraryPlanning.Create(fn) : null;
            if (plan == null) DataVerifier.VerifyLibrary(fn);
            foreach (var node in fn.Graph.Nodes)
            {
                if (node.Op != "ClrCall") continue;
                foreach (var site in node.CallSites)
                {
                    nameUnits += tree.FindToken(site.Start).Text.Length;
                    if (++frames > 65536 || nameUnits > 2 * 1024 * 1024)
                        throw new RpcError(-32602, "Too many expanded library call sites. Preview fewer exports.");
                }
            }
            exports.Add(new(locate(declarations[fn.Name]), fn.Name, fn.IsAsync,
                fn.ParameterNames.Select((name, i) => new { name, kind = Spelling(fn.ParameterKinds[i]) }),
                Spelling(fn.ReturnKind), fn.ClrImports.Select(i => i.Name),
                fn.Graph.Nodes.Where(n => n.Op == "ClrCall")
                    .Select(n => DescribeCall(tree, fn, n, locate, plan?.Steps[n.Id - 1])),
                plan?.Roots));
        }
        return exports;
    }

    private sealed record ImportInfo(string Name, string Input, string Output, string Effect, string Signature,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SecondInput,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Resource,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<string> Groups);

    private static ImportInfo DescribeImport(ClrImport import)
    {
        static string ClrType(TextKind kind) => kind switch
        {
            TextKind.Int => "int", TextKind.Text => "string",
            TextKind.Bytes => "byte[]", TextKind.Lines => "string[]",
            _ => throw new InvalidDataException("Unknown CLR callback kind.")
        };

        string inputs = ClrType(import.Input);
        if (import.SecondInput is { } second) inputs += ", " + ClrType(second);
        string output = ClrType(import.Output);
        string signature = import.Effect is ClrEffect.Read or ClrEffect.Ordered
            ? $"Func<{inputs}, CancellationToken, Task<{output}>>"
            : $"Func<{inputs}, {output}>";
        if (!import.Groups.IsDefault) signature = $"ResourceMethod<{signature}>";
        return new(import.Name, Spelling(import.Input), Spelling(import.Output),
            import.Effect.ToString().ToLowerInvariant(), signature,
            import.SecondInput is { } kind ? Spelling(kind) : null, import.Resource, import.Groups);
    }

    // Keep the original single-buffer wire shape. With snapshots the URI
    // travels beside each local range, even when a call crosses several files.
    private abstract record Located([property: JsonIgnore] Site Site)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Uri => Site.Uri;
        public TextSpan Span => Site.Span;
        public object Range => Site.Range;
    }

    private sealed record ExportInfo(Site Site, string Name, bool IsAsync, IEnumerable<object> Parameters,
        string ReturnKind, IEnumerable<string> Imports, IEnumerable<CallInfo> Calls,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<int>? Roots) : Located(Site);

    // Grouped calls use Predecessors even when empty. Only ungrouped
    // resource calls use Previous to identify their single predecessor.
    [JsonDerivedType(typeof(OrderedCall))]
    private record CallInfo(Site Site, int Id, string Name, string Effect, ImmutableArray<int> After,
        ImmutableArray<int> Guards, IEnumerable<Caller> CallSites, IEnumerable<Argument> Arguments) : Located(Site);
    private sealed record OrderedCall : CallInfo
    {
        public string Resource { get; }
        public int? Previous { get; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<string> Groups { get; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ImmutableArray<int> Predecessors { get; }

        public OrderedCall(CallInfo call, string resource, ImmutableArray<string> groups, PlanStep step) : base(call) =>
            (Resource, Previous, Groups, Predecessors) = (resource, step.Previous, groups, step.Predecessors);
    }

    private sealed record Caller(Site Site, string Name) : Located(Site);
    private sealed record Argument(Site Site, int Index, int Slot, string Kind) : Located(Site);

    private static CallInfo DescribeCall(SyntaxTree tree, LibraryFunction function, DataNode node,
        Func<TextSpan, Site> locate, PlanStep? step)
    {
        var import = function.ClrImports.Single(i => i.Name == node.Resource);
        var invocation = (InvocationSyntax)tree.FindNode(node.Span.Start);
        var call = new CallInfo(locate(node.Span), node.Id, import.Name, import.Effect.ToString().ToLowerInvariant(),
            node.After, node.Guards,
            node.CallSites.Select(span => new Caller(locate(span), tree.FindToken(span.Start).Text)),
            node.Inputs.Select((slot, index) => new Argument(locate(invocation.Arguments[index].Span),
                index, slot, Spelling(function.Graph.Nodes[slot - 1].Kind))));
        if (import.Resource is not { } resource) return call;
        return new OrderedCall(call, resource, import.Groups,
            step ?? throw new InvalidDataException("Missing plan step for ordered callback."));
    }
}
