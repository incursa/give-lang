// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Library.ReplayFiles;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Monad.Library;

// A single verified plan, an immutable snapshot per batch and bounded calls.
// The prediction mode never instantiates a frame. Execution and display share
// the same evidence; there is no second run for presentation.
internal static partial class BindingCommand
{
    // Terminal excerpts should read like Give source, including +, < and
    // &&. Quote controls and newlines, independently of the JSON report.
    private static readonly JsonSerializerOptions Terminal = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const int MaxCalls = 64, MaxInput = 1 << 20;
    private sealed record Decision(int Slot, string Action, string Reason, string? Value,
        string? Failure, string? HandledBy, int? Guard, int? Settlement);
    private sealed record Call(int Index, object? Result, string? Failure, Decision[] Work);

    internal static int Run(string[] args)
    {
        bool run = false, json = false, many = false;
        int workers = 0;
        while (args is [var flag, ..] && flag is "--run" or "--json" or "--batches" or "--workers")
        {
            if (flag == "--run" && !run) run = true;
            else if (flag == "--json" && !json) json = true;
            else if (flag == "--batches" && !many) many = true;
            else if (flag == "--workers" && workers == 0)
            {
                if (args is not [_, "1" or "2", ..])
                    throw new InvalidDataException("Select --workers 1 or --workers 2.");
                workers = args[1] == "1" ? 1 : 2;
                args = args[1..];
            }
            else throw new InvalidDataException($"Repeated {flag}.");
            args = args[1..];
        }
        if (many != (workers != 0))
            throw new InvalidDataException("Use --batches together with --workers 1 or --workers 2.");
        if (args is not ([_, _] or ["--source", _, _, _] or ["--module", _, _, _, _]) ||
            args[^2].StartsWith("--", StringComparison.Ordinal) || args[^1].StartsWith("--", StringComparison.Ordinal))
            throw new InvalidDataException("Use give explain-binding [--run] [--json] [--batches --workers 1|2] [--source LIBRARY.gv | --module FILE SHA256] CALLER.gv INPUTS.json");

        string? librarySha256 = null, libraryManifestSha256 = null, moduleSha256 = null;
        GiveModule? library = null;
        if (args.Length == 4)
            library = GiveModule.Create(Saved(args[1], false, out librarySha256, out libraryManifestSha256));
        else if (args.Length == 5)
        {
            byte[] image = ModuleCommands.ReadBytes(args[1]);
            library = GiveModule.Read(image, args[2]);
            moduleSha256 = Hash(image);
        }
        var source = Saved(args[^2], true, out string sourceSha256, out string? manifestSha256);
        var link = GiveModule.LinkForBinding(SyntaxTree.ParseGiveText(source), library);
        var batches = Prepare(args[^1], link.Plan, many, run, out string inputsSha256);
        if (many)
        {
            ExplainBatches(link, batches, run, json, workers, inputsSha256, sourceSha256, manifestSha256,
                librarySha256, libraryManifestSha256, moduleSha256);
            return 0;
        }

        var batch = batches[0];
        if (run) batch.Execute(link.Plan);
        if (json)
        {
            var report = new
            {
                schema = "give.binding.v1", mode = run ? "run" : "inspect", link.Entry,
                sourceSha256, manifestSha256, librarySha256, libraryManifestSha256, moduleSha256, inputsSha256,
                planSha256 = Hash(Utf8.GetBytes(ScalarDocument(link.Plan))),
                sources = link.Sources.Select(s => Hash(Utf8.GetBytes(s.Text))),
                input = link.Plan.Input, output = link.Plan.Output,
                fixedFields = FixedNames(link, batch), callCount = batch.Calls.Count,
                predictions = Predictions(link, batch), batch.Observations, totals = Totals(batch)
            };
            Console.WriteLine(JsonSerializer.Serialize(report, JsonSerializerOptions.Web));
        }
        else Show(Console.Out, link, batch, moduleSha256);
        return 0;
    }

    private sealed record BatchInput(Fields Fixed, List<Fields> Calls, string? Digest);

    private sealed class Batch
    {
        private readonly ScalarBinding binding;
        internal readonly Fields Fixed;
        internal readonly List<Fields> Calls;
        internal readonly ImmutableArray<ScalarWork> Predictions;
        internal readonly List<Call> Observations = [];
        internal ImmutableArray<ScalarWork> Totals;
        internal readonly string? Digest;

        internal Batch(BatchInput input, ScalarPlan plan, bool run)
        {
            (Fixed, Calls, Digest) = (input.Fixed, input.Calls, input.Digest);
            binding = new ScalarBinding(plan, Fixed);
            if (run && Calls.Count == 0) throw new InvalidDataException("--run requires at least one call.");
            Predictions = Totals = binding.Inspect();
        }

        // One owner runs a batch in order. Only the checked evaluation
        // contributes to peak activity, never inspection or presentation.
        internal void Execute(ScalarPlan plan, ActivityCount? activity = null)
        {
            foreach (var request in Calls)
            {
                ScalarReplay trace;
                activity?.Enter();
                try { trace = binding.TraceChecked(request); }
                finally { activity?.Exit(); }
                var next = binding.Inspect();
                Observations.Add(Describe(plan, Observations.Count + 1, trace, Totals, next));
                Totals = next;
            }
        }
    }

    private static IEnumerable<string> FixedNames(GiveLinkedScalar link, Batch batch) =>
        link.Plan.InputLayout!.Fields.Select(f => f.Name).Where(batch.Fixed.ContainsKey);

    private static IEnumerable<object> Predictions(GiveLinkedScalar link, Batch batch) =>
        batch.Predictions.Select(row => new
        {
            row.Slot, row.Operation, row.ValueFields, row.RequiredFields, row.Eligible,
            link.Plan.Body.Steps[row.Slot - 1].Activity.Inputs,
            link.Plan.Body.Steps[row.Slot - 1].Activity.Guards,
            link.Plan.Body.Steps[row.Slot - 1].Activity.After,
            varying = row.ValueFields.Where(f => !batch.Fixed.ContainsKey(f)),
            origins = link.Origins[row.Slot - 1].Select(site => Locate(link.Sources, site))
        });

    private static IEnumerable<object> Totals(Batch batch) => batch.Totals.Select(w => new
    {
        w.Slot, w.Executions, w.Reuses, skipped = batch.Observations.Count - w.Executions - w.Reuses
    });

    private static Batch[] Prepare(string path, ScalarPlan plan, bool many, bool run, out string digest)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxInput) throw new InvalidDataException("Binding inputs exceed 1 MiB.");
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("Binding inputs changed during read.");
        digest = Hash(bytes);
        // Invalid Unicode in names can surface during duplicate detection
        // or on first access. Limit that conversion to reading the input.
        BatchInput[] inputs;
        try { inputs = ReadInputs(bytes, plan.InputLayout!, many); }
        catch (InvalidOperationException e)
        {
            throw new InvalidDataException("Invalid Unicode in binding inputs.", e);
        }

        if (!many) return [new Batch(inputs[0], plan, run)];
        var result = new Batch[inputs.Length];
        for (int i = 0; i < result.Length; i++)
        {
            try { result[i] = new Batch(inputs[i], plan, run); }
            catch (InvalidDataException e) { throw new InvalidDataException($"Batch {i + 1}: {e.Message}", e); }
        }
        return result;
    }

    private static BatchInput[] ReadInputs(byte[] bytes, RecordLayout layout, bool many)
    {
        var root = JsonElement.Parse(bytes, new JsonDocumentOptions
            { AllowDuplicateProperties = false, MaxDepth = many ? 6 : 4 });
        if (!many) return [ReadBatch(root)];
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(p => p.Name != "batches") ||
            !root.TryGetProperty("batches", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            rows.GetArrayLength() is < 1 or > MaxBatches)
            throw new InvalidDataException($"Supply an object containing only batches, an array of 1–{MaxBatches} batches.");
        var inputs = new BatchInput[rows.GetArrayLength()];
        int count = 0;
        for (int i = 0; i < inputs.Length; i++)
        {
            try { inputs[i] = ReadBatch(rows[i]); }
            catch (InvalidDataException e) { throw new InvalidDataException($"Batch {i + 1}: {e.Message}", e); }
            count += inputs[i].Calls.Count;
            if (count > MaxCalls) throw new InvalidDataException($"Expected at most {MaxCalls} calls across all batches.");
        }
        return inputs;

        BatchInput ReadBatch(JsonElement input)
        {
            if (input.ValueKind != JsonValueKind.Object ||
                input.EnumerateObject().Any(p => p.Name is not ("fixed" or "calls")) ||
                !input.TryGetProperty("fixed", out var fields))
                throw new InvalidDataException("Supply a fixed object and optionally a calls array.");
            var fixedFields = ReadFields(fields, layout, null, "fixed");
            var calls = new List<Fields>();
            if (input.TryGetProperty("calls", out var requests))
            {
                if (requests.ValueKind != JsonValueKind.Array || requests.GetArrayLength() > MaxCalls)
                    throw new InvalidDataException($"Expected an array of up to {MaxCalls} calls.");
                foreach (var row in requests.EnumerateArray())
                    calls.Add(ReadFields(row, layout, fixedFields, $"call {calls.Count + 1}"));
            }
            return new BatchInput(fixedFields, calls, many ? Hash(Utf8.GetBytes(input.GetRawText())) : null);
        }
    }

    private static Fields ReadFields(JsonElement input, RecordLayout layout, Fields? bound, string where)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Expected an object for {where}.");
        var result = new Fields(StringComparer.Ordinal);
        foreach (var item in input.EnumerateObject())
        {
            string key = item.Name;
            var field = layout.Fields.FirstOrDefault(f => f.Name == key);
            if (field == null || bound?.ContainsKey(field.Name) == true)
                throw new InvalidDataException($"Unexpected or already fixed field in {where}.");
            try { result.Add(field.Name, ScalarJson.ReadValue(item.Value, field.Type)); }
            catch (Exception e) when (e is FormatException or OverflowException or InvalidOperationException or InvalidDataException)
            {
                string expected = field.Type == "bool" ? "a Boolean" : $"a decimal {field.Type} string";
                throw new InvalidDataException($"Expected {expected} for {where}.{field.Name}.", e);
            }
        }
        if (bound != null)
            foreach (var field in layout.Fields)
                if (!bound.ContainsKey(field.Name) && !result.ContainsKey(field.Name))
                    throw new InvalidDataException($"Missing {where}.{field.Name}.");
        return result;
    }

    private static Call Describe(ScalarPlan plan, int index, ScalarReplay trace,
        ImmutableArray<ScalarWork> before, ImmutableArray<ScalarWork> after)
    {
        if (trace.Truncated) throw new InvalidDataException("Incomplete binding history.");
        // Keep actual settlement order separate from the plan's slot order.
        var seen = new ScalarEvent?[plan.Body.Steps.Length + 1];
        var order = new int?[seen.Length];
        for (int i = 0; i < trace.Events.Length; i++)
        {
            var e = trace.Events[i];
            if (seen[e.Slot] != null) throw new InvalidDataException("Repeated settlement in a single body.");
            seen[e.Slot] = e;
            order[e.Slot] = i + 1;
        }
        object? result = null;
        if (trace.Failure == null)
        {
            if (seen[plan.Body.Result] is not { Phase: "value" } end)
                throw new InvalidDataException("Missing result settlement.");
            result = plan.Output == "bool" ? bool.Parse(end.Value) : end.Value;
        }
        var work = new Decision[before.Length];
        for (int i = 0; i < before.Length; i++)
        {
            var old = before[i];
            int slot = old.Slot;
            var row = seen[slot];
            // A fault event alone is insufficient: the same exception can
            // propagate through several slots whose operators never ran.
            string action, reason;
            int? guard = null;
            if (after[i].Reuses > old.Reuses)
                (action, reason) = ("reused", "prior success");
            else if (after[i].Executions > old.Executions)
                (action, reason) = old.Executions == 0 ? ("first", "first demand") :
                    ("recomputed", old.Eligible ? "prior failure" : "per-call input");
            else
            {
                action = "skipped";
                reason = row?.Phase == "fault" ? "prerequisite failed" : "not demanded";
                foreach (int g in plan.Body.Steps[slot - 1].Activity.Guards)
                {
                    if (seen[Math.Abs(g)] is not { Phase: "value" } test) break;
                    if ((test.Value != "0") == (g > 0)) continue;
                    guard = g;
                    reason = "excluded by guard";
                    break;
                }
            }
            work[i] = new(slot, action, reason, row?.Phase == "value" ? row.Value : null,
                row?.Phase == "fault" ? row.Value : null, row?.HandledBy, guard, order[slot]);
        }
        return new(index, result, trace.Failure?.ToString(), work);
    }

    private static void Show(TextWriter output, GiveLinkedScalar link, Batch batch, string? pin)
    {
        var fixedFields = batch.Fixed;
        int count = batch.Calls.Count;
        var predictions = batch.Predictions;
        var observations = batch.Observations;
        var totals = batch.Totals;
        output.WriteLine($"{link.Entry}   fixed [{string.Join(", ", fixedFields.Keys)}]   {count} validated calls");
        output.WriteLine("Predictions");
        foreach (var row in predictions)
        {
            string why = row.Eligible ? "reusable after success" :
                "per-call " + string.Join(", ", row.ValueFields.Where(f => !fixedFields.ContainsKey(f)));
            output.WriteLine($"  #{row.Slot} {row.Operation}   {why}   value [{string.Join(", ", row.ValueFields)}]   including control [{string.Join(", ", row.RequiredFields)}]");
            var path = link.Origins[row.Slot - 1];
            if (path.IsEmpty) output.WriteLine("    location unavailable");
            for (int i = 0; i < path.Length; i++)
            {
                var site = path[i];
                var doc = link.Sources[site.Document];
                var (line, column) = doc.GetLinePosition(site.Span.Start);
                string role = site.Document == 0 ? "caller" : pin == null ? "library" : $"module {pin[..12]} document {site.Document}";
                string location = pin != null && site.Document != 0 ? role : role + " " + JsonSerializer.Serialize(doc.Path, Terminal);
                int length = Math.Min(site.Span.Length, 160);
                if (char.IsHighSurrogate(doc.Text[site.Span.Start + length - 1])) length--;
                string text = doc.Text.Substring(site.Span.Start, length);
                string label = i == path.Length - 1 ? "at" : "via";
                output.WriteLine($"    {label} {location}({line + 1},{column + 1}) {JsonSerializer.Serialize(text, Terminal)}{(site.Span.Length > 160 ? "…" : "")}");
            }
        }
        if (observations.Count == 0)
        {
            output.WriteLine("Inspection only. No calls executed. Add --run to observe work.");
            return;
        }
        foreach (var call in observations)
        {
            output.WriteLine($"Call {call.Index} -> {call.Failure ?? (call.Result as string) ?? JsonSerializer.Serialize(call.Result)}");
            foreach (var row in call.Work)
            {
                var detail = row.Failure != null ? $" {row.Failure}" : row.Value != null ? $" = {row.Value}" : "";
                if (row.Guard != null) detail += $" (guard {row.Guard})";
                if (row.HandledBy != null) detail += $" (handled by {row.HandledBy})";
                string action = row.Action == "first" ? "first execution" : $"{row.Action}   {row.Reason}";
                output.WriteLine($"  #{row.Slot} {link.Plan.Body.Steps[row.Slot - 1].Activity.Name}   {action}{detail}");
            }
        }
        output.WriteLine("Observed totals");
        foreach (var w in totals)
            output.WriteLine($"  #{w.Slot} {w.Operation}   executed {w.Executions}   reused {w.Reuses}   skipped {observations.Count - w.Executions - w.Reuses}");
    }
}
