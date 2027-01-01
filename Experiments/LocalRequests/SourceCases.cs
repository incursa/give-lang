// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Library;
using static Monad.Library.ReplayFiles;

namespace LocalRequests;

internal static partial class PackageCases
{
    // Optional identity for the two-file debugger. The authoritative saved
    // package must already be valid. A scalar refusal only omits the identity;
    // it cannot change the runner, retry the bind, or admit execution.
    private static FolderPair? ReplayablePair(FolderSource[] documents)
    {
        if (documents.Length != 2) return null;
        try { return BindFolder(documents[0], documents[1]); }
        catch (InvalidDataException) { return null; }
    }

    private static string RootNamespace(FolderSource[] documents)
    {
        // Each selected source names one library. Do not silently merge two
        // copies into a partial namespace or include an unrelated open tab.
        var headers = documents.Select(d => GiveUnit.Header(d.Text, Lexer.LexGive(d.Text.Text))).ToArray();
        var paths = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < headers.Length; i++)
        {
            string name = headers[i].Name;
            if (!paths.TryAdd(name, i))
                throw new InvalidDataException($"Duplicate namespace {name} in {documents[paths[name]].Text.Path} and {documents[i].Text.Path}.");
        }
        var reachable = new HashSet<int> { 0 };
        var pending = new Stack<int>();
        pending.Push(0);
        while (pending.TryPop(out int current))
        {
            foreach (string import in headers[current].Imports)
            {
                if (!paths.TryGetValue(import, out int dependency))
                    throw new InvalidDataException($"{documents[current].Text.Path}: Missing selected source for import '{import}'.");
                if (reachable.Add(dependency)) pending.Push(dependency);
            }
        }
        for (int i = 0; i < documents.Length; i++)
            if (!reachable.Contains(i))
                throw new InvalidDataException($"{documents[i].Text.Path}: This source is outside the selected caller's imports.");

        return headers[0].Name;
    }

    private static FolderSource[] ReadSources(string caller, string[] helpers, bool requireFullPaths)
    {
        string[] paths = [caller, .. helpers];
        if (helpers.Length is < 1 or > 15 ||
            (requireFullPaths && !paths.All(Path.IsPathFullyQualified)) ||
            paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).Count() != paths.Length)
            throw new InvalidDataException("Select a saved caller and 1..15 different library sources.");
        return paths.Select((path, i) => ReadFolderSource(path, i == 0)).ToArray();
    }

    // The editor supplies the explicitly selected function. Neither project
    // settings nor the suite can select any other entry, folder or provider.
    internal static void TestComponent(string entry, string caller, string[] helpers)
    {
        var documents = ReadSources(caller, helpers, requireFullPaths: true);
        int dot = entry.LastIndexOf('.');
        if (dot < 1 || dot == entry.Length - 1 || entry[..dot] != RootNamespace(documents))
            throw new InvalidDataException("Use the qualified name of a public function in the selected source.");
        var component = GivePackage.BindDataComponent(entry, documents[0].Text,
            [.. documents.Skip(1).Select(d => d.Text)]);
        var bytes = ReadSnapshot(caller + ".tests.json", MiB);
        var tests = ComponentValues.Parse(bytes);
        var (count, mismatch) = new ComponentCases(component).Compare(tests);
        Commands.Reply(new
        {
            schema = "give.folder-component-cases.v1", entry, documents = Identities(documents),
            testsSha256 = Hash(bytes), count, mismatch
        });
    }

    private static (GivePackage Package, string Entry) BindSources(FolderSource[] documents, bool observe,
        out ImmutableArray<(SourceText Source, ApplicationSites Sites)> sites)
    {
        var caller = documents[0].Text;
        var entry = RootNamespace(documents) + ".main";
        ImmutableArray<SourceText> sources = [.. documents.Select(d => d.Text)];
        sites = [];
        var package = observe ? GivePackage.ObserveBoundSources(sources, entry, out sites) :
            new GivePackage(sources, entries: [entry]);
        var files = documents.Select(d => package.EditableDeclarations(d.Text.Path) ??
            throw new InvalidDataException($"Cannot identify the selected source {d.Text.Path}.")).ToArray();
        var main = files[0];
        if (!main.Public.Contains("main") || !main.Root.Functions.Any(f => f.Name.Text == "main"))
            throw new InvalidDataException($"{caller.Path}: Select the file declaring public int main(int).");

        // Check hooks in every selected file, not just the reachable plans.
        foreach (var file in files)
        {
            if (!file.Hooks.IsEmpty)
                throw new InvalidDataException($"{file.Source.Path}: Select a pure scoped module and caller. Even unused hooks require a different host.");
        }
        return (package, entry);
    }

    // The CLI and both private editor commands admit the same immutable set
    // before reading an input, a suite, or starting a single invocation.
    private static (FolderSource[] Documents, GivePackage Package, string Entry, LinkedEntry Link)
        Select(string caller, string[] helpers, string? requested, bool observe,
            out ImmutableArray<(SourceText Source, ApplicationSites Sites)> sites)
    {
        var documents = ReadSources(caller, helpers, requested == null);
        var (package, entry) = BindSources(documents, observe, out sites);
        if (requested != null && requested != entry)
            throw new InvalidDataException($"The selected caller requires --entry {entry}.");
        var summary = package.Model.Analyze(entry);
        if (summary.Inputs is not ["int"] || summary.Output != "int" || !summary.Requirements.IsEmpty)
            throw new InvalidDataException($"{documents[0].Text.Path}: Expected a pure public int main(int).");
        return (documents, package, entry, package.Model.Link([entry], [])[entry]);
    }

    private static AsyncEntryRunner Runner(LinkedEntry link) => new(link,
        (_, _, _) => throw new InvalidOperationException("A pure caller cannot call a host."),
        callLimit: LocalApplication.CallLimit);

    private static object Identities(FolderSource[] documents) =>
        documents.Select(d => new { d.SourceSha256, d.ManifestSha256, textSha256 = Hash(Utf8.GetBytes(d.Text.Text)) });

    internal static async Task RunBound(string caller, string[] helpers, string path, Stream stdin, string? requested = null)
    {
        var (documents, package, entry, link) = Select(caller, helpers, requested, requested == null, out var sites);
        int input = await Argument(path, stdin);
        if (requested != null)
        {
            PrintResult(await Execute(Runner(link), input, false));
            return;
        }
        // This is the editor's one prepared execution. Observing it records
        // settlements without retaining argument or operand values.
        var runner = new EntryRunner(link, (_, _) => throw new InvalidOperationException("A pure caller cannot call a host."),
            effects: null, specializationSlots: 65536, callLimit: LocalApplication.CallLimit);
        var log = new ApplicationLog(trackInvocations: true);
        Case actual;
        try
        {
            var output = runner.RunObserved([input], log, new IterationOptions(LocalApplication.VisitLimit));
            actual = new(input, (int)output, null);
        }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure)
        {
            actual = new(input, null, failure);
        }
        var bytes = package.Model.Write();
        Commands.Reply(new
        {
            schema = "give.folder-source-result.v1", entry, packageSha256 = Hash(bytes),
            documents = Identities(documents), mode = "prepared", input,
            result = actual.Value, failure = actual.Failure?.ToString(),
            recording = Recording(documents, package, sites, bytes, actual, log)
        });
    }

    // Keep the optional history strictly inside the private reply budget.
    // An absent origin, a clipped log or excess data cannot replace the
    // completed outcome with a protocol error or cause another invocation.
    private static object? Recording(FolderSource[] documents, GivePackage package,
        ImmutableArray<(SourceText Source, ApplicationSites Sites)> sources, byte[] plan, Case actual, ApplicationLog log)
    {
        if (log.Truncated || log.ActivationTruncated || plan.Length > MiB ||
            sources.Length != documents.Length ||
            sources.Where((s,i) => !ReferenceEquals(s.Source, documents[i].Text)).Any()) return null;
        var methods = new List<object>();
        foreach (var body in package.Model.Definitions)
        {
            if (methods.Count >= 1024 || body.Plan.Steps.Length > 256) return null;
            int document = -1;
            IReadOnlyList<TextSpan> spans = [];
            for (int i = 0; i < sources.Length; i++)
            {
                var candidate = sources[i].Sites.For(body.Plan);
                if (candidate.Count == 0) continue;
                if (document != -1 || candidate.Count != body.Plan.Steps.Length) return null;
                document = i;
                spans = candidate;
            }
            bool frozen = document >= 0 && sources[document].Sites.IsFrozen(body.Plan);
            methods.Add(new { method = body.Name, document, frozen,
                sourceSha256 = document >= 0 ? documents[document].SourceSha256 : null,
                slots = spans.Select(span => new[] {span.Start, span.Length}) });
        }
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "give.folder-recording.v1", plan, methods, documents = Identities(documents),
            actual.Input, result = actual.Value, failure = actual.Failure?.ToString(),
            log.Events, log.Activations, log.EventActivations, log.Truncated
        }, JsonSerializerOptions.Web);
        return payload.Length > 2 * MiB ? null : new { payload, sha256 = Hash(payload) };
    }

    internal static async Task Bound(string caller, string[] helpers, string? requested = null)
    {
        var (documents, package, entry, link) = Select(caller, helpers, requested, false, out _);
        var file = caller + ".tests.json";
        byte[] bytes = Load(file, MiB);
        Case[] cases;
        try { cases = Cases(bytes); }
        catch (Exception error) when (error is InvalidDataException or JsonException or
            InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException($"Malformed {Path.GetFileName(file)}. " +
                "Use 1..256 give.tests.v1 cases with a decimal input and exactly one value or failure. " +
                error.Message, error);
        }
        var pair = requested == null ? ReplayablePair(documents) : null;
        var mismatch = await Compare(Runner(link), cases);
        if (requested != null)
            PrintComparison(entry, cases.Length, mismatch);
        else if (pair != null)
            Commands.Reply(new
            {
                schema = "give.folder-cases.v1", entry, pair.PlanSha256, packageSha256 = Hash(package.Model.Write()),
                pair.SourceSha256, pair.ManifestSha256, pair.LibrarySha256, pair.LibraryManifestSha256,
                moduleSha256 = (string?)null, sources = pair.Link.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))),
                testsSha256 = Hash(bytes), count = cases.Length, mismatch
            });
        else
            Commands.Reply(new
            {
                schema = "give.folder-source-cases.v1", entry, packageSha256 = Hash(package.Model.Write()),
                documents = Identities(documents),
                testsSha256 = Hash(bytes), count = cases.Length, mismatch
            });
    }
}
