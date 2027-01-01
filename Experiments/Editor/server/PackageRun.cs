// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Editor;

// The extension supplies the bytes. Never resolve a path from a package or
// reopen a buffer from disk. A new binding gets a fresh identity even when
// all its source versions coincide with those of the previous package.
internal sealed class PackageRun
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal ImmutableArray<GiveModule> Modules { get; }
    internal ImmutableArray<string> RecordEntries { get; }
    private readonly Dictionary<string, string> locations = new(StringComparer.Ordinal);
    internal bool IsModuleSource(string path) => locations.ContainsKey(path);
    internal string Location(string path) => locations.GetValueOrDefault(path, path);

    internal string? ConsoleCaller { get; }
    internal string? SinglePin { get; }

    internal PackageRun(JsonElement options, string? consoleCaller)
    {
        ConsoleCaller = consoleCaller;
        var pins = options.GetProperty("modules");
        var records = options.GetProperty("recordEntries");
        if (pins.GetArrayLength() > 63 || records.GetArrayLength() > 1024)
            throw new InvalidDataException("Select at most 63 libraries and 1024 record entries.");
        RecordEntries = [.. records.EnumerateArray().Select(e => e.GetString() is { Length: > 0 and <= 512 } name
            ? name : throw new InvalidDataException("Expected a qualified record entry."))];
        if (ConsoleCaller != null && !RecordEntries.IsEmpty)
            throw new InvalidDataException("A Console project selects only main. Omit record entries.");
        var inputs = new List<(ReadOnlyMemory<byte> Document, string Pin)>();
        int total = 0;
        foreach (var item in pins.EnumerateArray())
        {
            string sha = item.GetProperty("sha256").GetString() ?? "";
            byte[] bytes = item.GetProperty("bytes").GetBytesFromBase64();
            if ((total += bytes.Length) > 8 << 20)
                throw new InvalidDataException("Select at most 8 MiB of modules.");
            inputs.Add((bytes, sha));
        }
        // Validate all supplied dependency edges before binding any module.
        // ReadMany preserves selection order even for a dependent-first list.
        Modules = GiveModule.ReadMany(inputs, new());
        SinglePin = inputs.Count == 1 ? inputs[0].Pin : null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < Modules.Length; ++index)
        {
            var module = Modules[index];
            if (!names.Add(module.Name))
                throw new InvalidDataException($"Duplicate pinned namespace '{module.Name}'.");
            // These diagnostic paths refer only to the verified source array.
            var (bytes, sha) = inputs[index];
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("sources", out var sources))
                throw new InvalidDataException("Select a scoped Give library.");
            for (int i = 0; i < sources.GetArrayLength(); i++)
                locations.Add($"{module.Name}[{i}].gv", $"give-module:/{sha}/{i}.gv.txt");
        }
    }
}

internal sealed partial class Program
{
    // The private observation travels with the exact admitted plan. Do not
    // serialize a path from a module or infer ownership from a function name.
    private static object? ConsoleMap(PackageSession session, GivePackage bound, byte[] plan)
    {
        if (!ReferenceEquals(session.Current, bound) || session.ConsoleSources.Length != 2 || session.Run == null) return null;
        static string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var sources = session.ConsoleSources;
        var methods = new List<object>();
        foreach (var body in bound.Model.Definitions)
        {
            if (methods.Count >= 1024) return null;
            var caller = sources[0].Sites.For(body.Plan);
            var helper = sources[1].Sites.For(body.Plan);
            if (caller.Count > 0 && helper.Count > 0) return null;
            int document = caller.Count > 0 ? 0 : helper.Count > 0 ? 1 : -1;
            var spans = document == 0 ? caller : helper;
            if (spans.Count != 0 && spans.Count != body.Plan.Steps.Length) return null;
            // A frozen constant can be loaded at a recorded use. Its
            // initializer's operations belong only to compiler evaluation.
            bool frozen = document >= 0 && sources[document].Sites.IsFrozen(body.Plan);
            var slots = document < 0 ? [] : OperationSites(bound, sources[document].Source, body.Plan, spans, frozen);
            methods.Add(new { method = body.Name, document, frozen, slots });
        }
        return new {
            id = session.Run.Id, module = session.Run.SinglePin, plan = Digest(plan),
            documents = sources.Select(d => Digest(System.Text.Encoding.UTF8.GetBytes(d.Source.Text))),
            methods
        };
    }

    // ApplicationSites is keyed by the exact plan. A span can also describe
    // the input to a generated conversion. Only a written formatting call
    // owns its own stop. Keep slot numbers intact when evidence is absent.
    private static int[][] OperationSites(GivePackage package, SourceText source, Plan plan,
        IReadOnlyList<TextSpan> spans, bool frozen)
    {
        var slots = Enumerable.Range(0, spans.Count).Select(_ => new[] { 0, 0 }).ToArray();
        if (frozen) return slots;
        var tree = package.SourceTree(source.Path);
        if (!ReferenceEquals(tree?.SourceText, source)) tree = null;
        var groups = Enumerable.Range(0, spans.Count).Where(i => plan.Steps[i].Activity.Form != Form.Argument)
            .GroupBy(i => spans[i]);
        foreach (var group in groups)
        {
            var span = group.Key;
            if (span.Length == 0 || span.End > source.Text.Length) continue;
            var call = tree?.FindNode(span.Start) as InvocationSyntax;
            if (call?.Span != span) call = null;
            string Operation(int i) => plan.Steps[i].Activity.Name;
            var matches = group.Where(i => Operation(i) is not ("FormatInt" or "FormatLong" or "FormatPrimitive") ||
                call?.Name.Text == Operation(i)).ToArray();
            // A Boolean call can share its span with every generated step
            // of its display conversion. Require a unique checked source call.
            if (matches.Length > 1 && call != null && package.CallAt(source.Path, call.Name.Span) is
                { Namespace: { } owner, DeclaringType: null } fact && fact.Name == call.Name.Text)
                matches = matches.Where(i => Operation(i) == $"call.{owner}.{fact.Name}").ToArray();
            if (matches is [int slot]) slots[slot] = [span.Start, span.Length];
        }
        return slots;
    }

    private object PackagePlan(JsonElement args, bool console)
    {
        if (package?.Run == null || args.GetProperty("id").GetString() != package.Run.Id)
            throw new RpcError(-32801, "Package changed. Bind the current selection.");
        var pending = new HashSet<string>(package.Members, StringComparer.Ordinal);
        foreach (var doc in args.GetProperty("textDocuments").EnumerateArray())
        {
            string uri = doc.GetProperty("uri").GetString()!;
            if (!pending.Remove(uri) || documents[uri].Version != doc.GetProperty("version").GetInt32())
                throw new RpcError(-32801, "Package changed. Retry with the current versions.");
        }
        if (pending.Count != 0) throw new RpcError(-32801, "Incomplete package snapshot.");
        if (package.Current is not { } current)
            throw new RpcError(-32602, "Resolve package diagnostics before running.");
        if (!current.HasEntries) throw new RpcError(-32803, current.HasTheorems
            ? "A theorem package has no executable entries."
            : "No service entries. Select the caller and use Inspect Bound Work or Run Bound Work.");
        var model = current.Model;
        if (console)
        {
            if (package.Run.ConsoleCaller is not { } caller || args.GetProperty("uri").GetString() != caller)
                throw new RpcError(-32602, "Select the Console main in this binding.");
            var host = ConsoleHost.Link(model);
            // The CLI's WriteDocument includes a platform newline in
            // the bytes being pinned. Our cap is below its 16 MiB limit.
            var plan = model.Write();
            var ending = System.Text.Encoding.UTF8.GetBytes(Environment.NewLine);
            if (plan.Length + ending.Length > 8 << 20)
                throw new RpcError(-32602, "Run Give supports plans up to 8 MiB.");
            var document = (byte[])[.. plan, .. ending];
            if (args.TryGetProperty("record", out var record) && record.ValueKind == JsonValueKind.True)
                return new { inputs = host.Linked.Entry.Inputs.Length, output = host.Linked.Entry.Output,
                    consoleApp = true, consoleInput = host.ReadsInput, bytes = document, sites = ConsoleMap(package, current, plan) };
            return new { inputs = host.Linked.Entry.Inputs.Length, output = host.Linked.Entry.Output,
                consoleApp = true, consoleInput = host.ReadsInput, bytes = document };
        }
        if (package.Run.ConsoleCaller != null)
            throw new RpcError(-32602, "Use Run Give on the bound Console main.");
        if (model.Exports.Any(e => !model.Analyze(e).Requirements.IsEmpty))
            throw new RpcError(-32602, "Run Open Package requires entries without external host bindings.");
        var bytes = model.Write();
        if (bytes.Length > 8 << 20) throw new RpcError(-32602, "Run Open Package supports plans up to 8 MiB.");
        return new { entries = model.Exports, bytes };
    }
}
