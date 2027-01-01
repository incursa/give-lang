// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Program
{
    // A picker can stay open across a rebind, even one with identical versions.
    // Authenticate every member, including those without a mapped expression.
    private object ExplainEntrySafety(JsonElement args)
    {
        if (package?.Run is not { } binding || args.GetProperty("id").GetString() != binding.Id)
            throw new RpcError(-32801, "Package changed. Bind the current selection.");
        var files = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in args.GetProperty("textDocuments").EnumerateArray())
        {
            string uri = item.GetProperty("uri").GetString()!;
            if (!package.Members.Contains(uri) || !files.TryAdd(uri, files.Count) ||
                !documents.TryGetValue(uri, out var doc) || doc.Version != item.GetProperty("version").GetInt32() ||
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(doc.Source.Text))) !=
                    item.GetProperty("sha256").GetString())
                throw new RpcError(-32801, "Package source changed. Explain the current buffers.");
        }
        if (files.Count != package.Members.Count)
            throw new RpcError(-32801, "Incomplete package snapshot.");
        if (package.Current is not { } snapshot)
            throw new RpcError(-32602, "Resolve package diagnostics before explaining an entry.");

        if (!snapshot.HasEntries) throw new RpcError(-32803, snapshot.HasTheorems
            ? "A theorem package has no executable entries."
            : "No service entries. Select the caller and use Inspect Bound Work or Run Bound Work.");
        var model = snapshot.Model;
        if (!args.TryGetProperty("entry", out var selected))
            return new { binding.Id, entries = model.Exports };
        string entry = selected.GetString() ?? throw new RpcError(-32602, "Choose a public entry.");
        var root = model.Analyze(entry);
        const int budget = 50000;
        var methods = root.Dependencies.Prepend(root).Select(m => m.Name).ToArray();
        object Unknown(string reason) => new
        {
            binding.Id, entry, budget, methods, root.Inputs, verdict = "Unknown", unknownReason = reason
        };
        if (!root.Requirements.IsEmpty)
            return Unknown("The selected entry depends on host declarations. No providers were invoked.");
        var evidence = GiveCallSafety.AdviseSource(snapshot, entry, budget);
        if (!evidence.TryGetAdvice(package.Current, out var advice))
            return Unknown(evidence.UnknownReason ?? "Advice is unavailable for this package snapshot.");
        var report = advice.Actual;
        // Only a second, explicit request may disclose the candidate. Keep
        // the boxes intact: independent coordinate ranges lose correlations.
        if (args.TryGetProperty("showSuccessful", out var show) && show.ValueKind == JsonValueKind.True &&
            advice.Candidate is { } candidate)
            return new
            {
                binding.Id, entry, verdict = report.Verdict.ToString(),
                successfulPartitions = candidate.SuccessfulPartitions.Select(i => report.Cover[i].Box)
            };

        // Give each distinct hazard a place before filling the example limit.
        // Path is the checked ownership chain validated by AdviseSource.
        var examples = new List<object>();
        var sample = advice.Suggestions.DistinctBy(s => s.Obligation).Concat(advice.Suggestions)
            .DistinctBy(s => s.Partition).Take(16).OrderBy(s => s.Partition);
        foreach (var suggestion in sample)
        {
            var witness = report.Cover[suggestion.Partition].Witness!;
            var path = new List<object>();
            foreach (var site in suggestion.Path)
            {
                string uri = site.Source.Path;
                if (!files.TryGetValue(uri, out int file) || documents[uri].Source.Text != site.Source.Text ||
                    site.Span.Start < 0 || site.Span.Length <= 0 || site.Span.End > site.Source.Text.Length)
                    return Unknown("The checked path no longer matches the open source.");
                path.Add(new
                {
                    site.Method, site.Slot, file, site.Span.Start, site.Span.Length,
                    rejectedCall = site == suggestion.RejectedCall
                });
            }
            var check = suggestion.Operation;
            examples.Add(new
            {
                witness.Inputs, failure = witness.Failure.ToString(), path,
                obligation = suggestion.Obligation.ToString(), suggestion.Condition,
                check = new { check.Operation, check.Left, check.Right },
                decisions = suggestion.Context.Length,
                context = suggestion.Context.Take(8).Select(d => new
                {
                    report.Cases[d.Case].Method, d.Check.Slot, d.Check.Operation, d.Check.Outcome,
                    d.Check.Predicate, via = d.Occurrence.Select(use => use.Slot)
                })
            });
        }

        // Count each introducing check once. A propagated fault on a caller
        // is not another failure. Secondary predictions get no source links.
        var escaping = report.Cover.Select(p => report.Cases[p.RootCase].Fault)
            .OfType<CallFault>().Select(f => (f.Case, f.Slot)).ToHashSet();
        var predictions = report.Cases.SelectMany((frame, i) => frame.Checks
                .Where(c => c.Failure != null && !escaping.Contains((i, c.Slot))))
            .CountBy(c => c.Failure!.Value.ToString()).ToDictionary();
        return new
        {
            binding.Id, entry, budget, methods, root.Inputs, verdict = report.Verdict.ToString(),
            reached = report.Cases.Select(c => c.Method).Distinct(), partitions = report.Cover.Length,
            witnessed = advice.Suggestions.Length, examples, predictions,
            canShowSuccessful = advice.Candidate != null
        };
    }
}
