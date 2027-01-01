// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Monad;

/// <summary>Explains one complete simulator trace over a verified Flow v1 graph.</summary>
public static class Explain
{
    public static string Render(Flow graph, Run run)
    {
        Verifier.Verify(graph);
        if (run is not { Trace: not null, Observation: { Values: not null, Failures: not null,
                Effects: not null, World: not null } } || run.Trace.Length != graph.Nodes.Length)
            throw new InvalidDataException("Explain needs a v1 graph and one frame per node with a drained observation.");

        var observed = run.Observation;
        var nodes = graph.Nodes.ToDictionary(n => n.Id);
        var failures = IndexFailures(observed, nodes);
        var ports = graph.Outputs.OrderBy(p => p.Key, StringComparer.Ordinal).ToLookup(p => p.Value, p => p.Key);
        var settled = new Dictionary<string, Frame>();
        var waits = new Dictionary<string, string>();
        var text = new StringBuilder();
        text.Append("Physical trace (one schedule)\n")
            .Append("Eligible = next transitions. Only run executes. Waits show the first pending edge of each kind when it changes.\n")
            .Append("Inputs need values. Success accepts ok/skipped. Order accepts any settlement. * fences all effects.\n");

        for (int i = 0; i < run.Trace.Length; ++i)
        {
            var f = run.Trace[i];
            if (f is not { Id: not null, Eligible: not null } || !nodes.TryGetValue(f.Id, out var chosen) ||
                settled.ContainsKey(f.Id))
                throw new InvalidDataException($"Frame {i + 1} has an unknown or repeated occurrence '{f?.Id}'.");

            var (action, why) = RenderChoices(text, i + 1, graph, f, settled, waits);
            bool valid = action switch
            {
                "skip" => f.State == "skipped",
                "block" => f.State == "blocked",
                "run" => f.State is "ok" or "failed",
                _ => false
            };
            if (!valid || (f.State == "ok") != f.Value.HasValue || (f.State == "failed") != failures.ContainsKey(f.Id))
                throw new InvalidDataException($"Frame {i + 1} has inconsistent outcome for '{f.Id}' ({action}).");
            RenderChoice(text, chosen, f, why, failures.GetValueOrDefault(f.Id), ports[f.Id], settled);
            settled.Add(f.Id, f);
        }

        RenderObservation(text, graph, observed, nodes, settled, failures);
        return text.ToString();
    }

    private static Dictionary<string, string> IndexFailures(Observation observed, Dictionary<string, Node> nodes)
    {
        var failures = new Dictionary<string, string>();
        string? previous = null;
        foreach (var failure in observed.Failures)
        {
            if (failure is not { Id: not null, Error: not null } || !nodes.ContainsKey(failure.Id) ||
                string.CompareOrdinal(previous, failure.Id) >= 0)
                throw new InvalidDataException($"Invalid observed failure or non-ordinal failure order at '{failure?.Id}'.");
            failures.Add(failure.Id, failure.Error);
            previous = failure.Id;
        }
        return failures;
    }

    private static (string Action, string Why) RenderChoices(StringBuilder text, int index, Flow graph, Frame f,
        Dictionary<string, Frame> settled, Dictionary<string, string> waits)
    {
        (string Action, string Why) choice = ("", "");
        text.Append('\n').Append('#').Append(index).Append(" eligible");
        var eligible = new HashSet<string>(f.Eligible);
        if (!eligible.Contains(f.Id) || eligible.Count != f.Eligible.Length)
            throw new InvalidDataException($"Frame {index} has duplicate alternatives or omits '{f.Id}'.");
        var changed = new StringBuilder();
        foreach (var n in graph.Nodes)
        {
            if (settled.ContainsKey(n.Id)) continue;
            var (action, why) = ExplainNext(n, settled);
            if (eligible.Remove(n.Id) != (action != "wait"))
                throw new InvalidDataException($"Frame {index} disagrees on eligibility of '{n.Id}' (expected {action}).");
            if (action == "wait")
            {
                if (waits.GetValueOrDefault(n.Id) != why)
                    changed.Append("  wait ").Append(n.Id).Append(" for ").Append(why).Append('\n');
                waits[n.Id] = why;
            }
            else
            {
                text.Append("  ").Append(n.Id).Append('(').Append(action).Append(')');
                if (n.Id == f.Id) choice = (action, why);
            }
        }
        if (eligible.Count > 0)
            throw new InvalidDataException($"Frame {index} lists unknown or settled '{eligible.First()}'.");
        text.Append('\n').Append(changed);
        return choice;
    }

    private static void RenderChoice(StringBuilder text, Node chosen, Frame f, string why, string? error,
        IEnumerable<string> ports, Dictionary<string, Frame> settled)
    {
        text.Append("  choose ").Append(f.Id).Append(' ').Append(chosen.Op);
        if (chosen.Value.HasValue) text.Append(' ').Append(Number(chosen.Value));
        if (chosen.Resource != null) text.Append(" resource=").Append(Quote(chosen.Resource));
        text.Append(" [").Append(chosen.Function).Append(' ').Append(chosen.Location).Append("]\n");
        string Status(string id) => !settled.TryGetValue(id, out var p) ? "pending" :
            p.State == "ok" ? $"ok({Number(p.Value)})" : p.State;
        foreach (var g in chosen.Guards)
        {
            var test = settled[g.Id];
            bool pass = test.State == "ok" && (test.Value != 0) == g.Nonzero;
            text.Append("    guard ").Append(g.Id).Append(g.Nonzero ? " != 0" : " == 0")
                .Append(" with ").Append(Status(g.Id)).Append(" -> ")
                .Append(test.State != "ok" ? "unavailable" : pass ? "true" : "false").Append('\n');
            if (!pass) break;
        }
        if (f.State != "skipped")
        {
            void Show(string kind, string[] ids)
            {
                if (ids.Length > 0)
                    text.Append("    ").Append(kind).Append(' ')
                        .AppendJoin(", ", ids.Select(id => $"{id}={Status(id)}")).Append('\n');
            }
            if (chosen.Op == "select")
            {
                var inputs = chosen.Inputs;
                Show("condition", [inputs[0]]);
                int selected = SelectedArm(inputs, settled);
                if (selected != 0)
                {
                    Show(selected == 1 ? "required input (then)" : "required input (else)", [inputs[selected]]);
                    Show(selected == 1 ? "ignored input (else)" : "ignored input (then)", [inputs[3 - selected]]);
                }
                else
                    text.Append("    no arm selected\n");
            }
            else
                Show("input", chosen.Inputs);
            Show("success", chosen.Success);
            Show("order", chosen.Order);
        }
        text.Append("  => ").Append(f.State);
        if (why.Length > 0) text.Append(" by ").Append(why);
        if (f.Value.HasValue) text.Append(' ').Append(Number(f.Value));
        if (error != null) text.Append(' ').Append(Quote(error));
        if (f.State == "ok" && ports.Any())
            text.Append("  available ").AppendJoin(", ", ports);
        text.Append('\n');
    }

    private static void RenderObservation(StringBuilder text, Flow graph, Observation observed,
        Dictionary<string, Node> nodes, Dictionary<string, Frame> settled, Dictionary<string, string> failures)
    {
        text.Append("\nObservation after drain\n");
        foreach (var (port, id) in graph.Outputs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (id == null || !settled.TryGetValue(id, out var producer) ||
                observed.Values.TryGetValue(port, out int value) != producer.Value.HasValue ||
                producer.Value.HasValue && producer.Value != value)
                throw new InvalidDataException($"Output '{port}' does not match producer '{id}'.");
            text.Append("  output ").Append(port).Append(" <- ").Append(id).Append(" = ")
                .Append(producer.Value.HasValue ? Number(value) : $"unavailable ({producer.State})").Append('\n');
        }
        if (observed.Values.Keys.Except(graph.Outputs.Keys).Any())
            throw new InvalidDataException("Observation contains undeclared outputs.");
        text.Append("  failures (ordinal ID) ").AppendJoin(", ", observed.Failures
            .Select(p => $"{p.Id}={Quote(p.Error)}").DefaultIfEmpty("none")).Append('\n');
        text.Append("  effects (normalized)\n");
        if (observed.Effects.Length == 0) text.Append("    none\n");
        var attempts = new HashSet<string>();
        foreach (var e in observed.Effects)
        {
            if (e is not { Id: not null, Resource: not null, Op: not null } || !settled.TryGetValue(e.Id, out var frame) ||
                !attempts.Add(e.Id) || frame.State is not ("ok" or "failed") || nodes[e.Id].Resource != e.Resource ||
                nodes[e.Id].Op != e.Op || e.Value != frame.Value || e.Error != failures.GetValueOrDefault(e.Id))
                throw new InvalidDataException($"Effect '{e?.Id}' disagrees with trace.");
            text.Append("    ").Append(e.Id).Append(' ').Append(e.Op).Append(' ').Append(Quote(e.Resource))
                .Append(" = ").Append(Number(e.Value));
            if (e.Error != null) text.Append(" failed ").Append(Quote(e.Error));
            text.Append('\n');
        }
        foreach (var n in graph.Nodes)
            if (n.Resource != null && settled[n.Id].State is ("ok" or "failed") && !attempts.Contains(n.Id))
                throw new InvalidDataException($"Missing effect for '{n.Id}'.");
        text.Append("  world ").AppendJoin(", ", observed.World.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{Quote(p.Key)}={Number(p.Value)}").DefaultIfEmpty("empty"));
    }

    // Index zero keeps the condition itself as the dependency until an arm is known.
    private static int SelectedArm(string[] inputs, Dictionary<string, Frame> settled)
    {
        if (!settled.TryGetValue(inputs[0], out var condition) || condition.State != "ok") return 0;
        return condition.Value != 0 ? 1 : 2;
    }

    // Inspect the prefix only. A negative decision can settle before unrelated inputs or fences.
    private static (string Action, string Why) ExplainNext(Node n, Dictionary<string, Frame> settled)
    {
        foreach (var g in n.Guards)
        {
            if (!settled.TryGetValue(g.Id, out var condition)) return ("wait", $"guard {g.Id}");
            if (condition.State != "ok") return ("block", $"guard {g.Id}");
            if ((condition.Value != 0) != g.Nonzero) return ("skip", $"guard {g.Id}");
        }
        // Keep reports bounded on dense serial/effect histories. Scan past a pending predecessor
        // for an already decisive failure, even when it is later in lexical order.
        string? success = null, input = null;
        foreach (var id in n.Success)
        {
            if (!settled.TryGetValue(id, out var p)) success ??= id;
            else if (p.State is not ("ok" or "skipped")) return ("block", $"success {id}");
        }
        ReadOnlySpan<string> required = n.Inputs;
        if (n.Op == "select")
            required = required.Slice(SelectedArm(n.Inputs, settled), 1);
        foreach (var id in required)
        {
            if (!settled.TryGetValue(id, out var p)) input ??= id;
            else if (p.State != "ok") return ("block", $"input {id}");
        }
        var order = n.Order.FirstOrDefault(id => !settled.ContainsKey(id));
        if (success == null && input == null && order == null) return ("run", "");
        var pending = new List<string>(3);
        if (success != null) pending.Add($"success {success}");
        if (input != null) pending.Add($"input {input}");
        if (order != null) pending.Add($"order {order}");
        return ("wait", string.Join(", ", pending));
    }

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "null";
    private static string Quote(string value) => JsonSerializer.Serialize(value);
}
