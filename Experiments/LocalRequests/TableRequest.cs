// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace LocalRequests;

// File names here are keys into one message. No path in a project, module,
// receipt, table or debug configuration is opened by the provider process.
internal sealed class TableProject
{
    internal readonly LocalApplication Application;
    internal readonly int Input;
    internal readonly LinkedEntry Link;
    internal readonly string Provider;

    internal sealed record Call(string Method, string File, int Start, int Length, int Line, int Column,
        int EndLine, int EndColumn);
    internal sealed record PendingSite(int Occurrence, string Provider, int Slot, Call Outer,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Call? Inside);

    // A slot in the log is local to the executing definition. A provider in
    // a retained child (including iteration) would need visit evidence too.
    // Only inspect the first batch of outstanding reads in this exact root.
    internal PendingSite[]? Locate(AsyncEntryLog.Snapshot snapshot, int calls)
    {
        var entry = Link.Entry;
        if (snapshot.Truncated || snapshot.Finished || calls < 1 || snapshot.Events.Count != 3 * calls ||
            !ReferenceEquals(entry.Plan, Application.Summary.Plan) ||
            entry.Dependencies.Any(d => d.Requirements.Any(r => r.Name == Provider))) return null;

        var slots = new int[calls];
        var seen = new HashSet<int>();
        for (int i = 0; i < calls; i++)
        {
            var waiting = snapshot.Events[3 * i + 2];
            if (waiting is not { Phase: "pending", Slot: int slot } || waiting.Occurrence != i + 1 ||
                waiting.Provider != Provider || !seen.Add(slot) ||
                snapshot.Events[3 * i] != waiting with { Phase = "admitted" } ||
                snapshot.Events[3 * i + 1] != waiting with { Phase = "started" }) return null;
            slots[i] = slot;
        }

        var paths = Application.Source.HostPaths(entry.Name, Provider, slots);
        if (paths.Length != calls) return null;
        var result = new PendingSite[calls];
        seen.Clear();
        for (int i = 0; i < calls; i++)
        {
            var path = paths[i];
            // One direct call or one expanded helper in the same saved file.
            // A shared leaf is fine. A shared outer expression is ambiguous.
            if (path.Length is not (1 or 2) || path[0].Method != entry.Name ||
                path.Any(site => !ReferenceEquals(site.Source, Application.Caller)) ||
                !seen.Add(path[0].Span.Start)) return null;
            result[i] = new(i + 1, Provider, slots[i], Range(path[0]), path.Length == 2 ? Range(path[1]) : null);
        }
        return result;

        static Call Range(CallSourceSite site)
        {
            var (line, column) = site.Source.GetLinePosition(site.Span.Start);
            var (endLine, endColumn) = site.Source.GetLinePosition(site.Span.End);
            return new(site.Method, site.Source.Path, site.Span.Start, site.Span.Length, line + 1, column + 1,
                endLine + 1, endColumn + 1);
        }
    }

    internal TableProject(JsonElement request, Dictionary<string, byte[]> files)
    {
        string source = request.GetProperty("source").GetString()!;
        Input = request.GetProperty("input").GetInt32();
        var modules = request.GetProperty("modules");
        if (request.GetPropertyCount() != 4 || modules.GetArrayLength() is < 1 or > 63 ||
            files.Count != modules.GetArrayLength() + 4)
            throw new InvalidDataException("Expected one local table request with pinned libraries.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        byte[] Take(string key)
        {
            if (!seen.Add(key) || !files.TryGetValue(key, out var bytes))
                throw new InvalidDataException("Missing or duplicate local input.");
            return bytes;
        }
        var approval = request.GetProperty("grantSha256").GetString();
        var saved = Take(source + ".binding.json");
        if (saved.Length > 65536) throw new InvalidDataException("Local binding review exceeds 64 KiB.");
        var receipt = JsonElement.Parse(saved, new JsonDocumentOptions { AllowDuplicateProperties = false });
        string entry = receipt.GetProperty("identity").GetProperty("entry").GetString()!;
        var pins = modules.EnumerateArray().Select(item =>
        {
            var bytes = Take(item.GetString()!);
            return new LocalApplication.Module(bytes, LocalApplication.Digest(bytes));
        }).ToArray();
        Application = new LocalApplication(entry, source, Take(source), Take(source + ".json"),
            pins, Take(source + ".reads.json"));
        if (receipt.GetPropertyCount() != 2 || receipt.GetProperty("grantSha256").GetString() != approval ||
            !JsonElement.DeepEquals(receipt.GetProperty("identity"), Application.Identity))
            throw new InvalidDataException("Changed project. Inspect the package and its table again.");
        // Match the consent for this specific launch against the new
        // compilation. The saved description alone cannot authorize it.
        Link = Application.Authorize(approval);
        Provider = Application.Table!.Name;
    }
}

internal sealed class TableRequest : Demo
{
    // The first batch of demanded reads stays pending until a developer
    // resolves or cancels this request. Later demands use the same snapshot.
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TableProject project;

    internal TableRequest(TableProject project) => this.project = project;

    private async Task<object> Read(HostBinding binding, object[] args, CancellationToken token)
    {
        Calls++;
        await release.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return project.Application.Table!.Lookup(binding, args);
    }

    protected override async Task<string?> Start(AsyncEntryLog log, CancellationToken token)
    {
        var runner = new AsyncEntryRunner(project.Link, Read, callLimit: LocalApplication.CallLimit);
        var result = (int)await runner.RunAsync([project.Input], token, new IterationOptions(LocalApplication.VisitLimit), log);
        return result.ToString(CultureInfo.InvariantCulture);
    }

    protected override void Release(bool approved) => release.TrySetResult();
}
