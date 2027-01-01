// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

/// <summary>Runs the supplied graph as written, including deliberately weakened test graphs.</summary>
public static class Simulator
{
    /// <summary>Choose the first eligible node in graph order, or replay a complete schedule.</summary>
    public static Run Execute(Flow graph, string[] faults, string[]? schedule = null)
    {
        var injected = CheckInputs(graph, faults);
        if (schedule != null && schedule.Length != graph.Nodes.Length)
            throw new InvalidDataException(
                $"Replay needs {graph.Nodes.Length} transitions including skips and blocks, got {schedule.Length}.");
        return RunPrefix(graph, injected, schedule);
    }

    /// <summary>Run to quiescence with designated read attempts held pending.
    /// A held occurrence can still settle by skipping or blocking without an attempt.</summary>
    public static Run Pause(Flow graph, string[] faults, string[] held)
    {
        var injected = CheckInputs(graph, faults);
        if (held == null)
            throw new InvalidDataException("Pause requires an array of held read IDs.");

        var reads = graph.Nodes.Where(n => n.Op == "read").Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var paused = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in held)
        {
            if (!reads.Contains(id) || !paused.Add(id))
                throw new InvalidDataException($"Unknown, repeated or non-read held ID '{id}'.");
            if (injected.Contains(id))
                throw new InvalidDataException($"Read '{id}' cannot be both held and faulted.");
        }
        return RunPrefix(graph, injected, [], paused);
    }

    /// <summary>Enumerate schedules depth first for one fixed set of fault IDs.
    /// Complete is true exactly when no schedule remains for this graph and fault set.</summary>
    public static Exploration Explore(Flow graph, string[] faults, int limit)
    {
        if (limit < 0)
            throw new InvalidDataException($"Negative exploration limit {limit}.");

        var runs = new List<Run>();
        bool complete = Visit(graph, faults, limit, run => { runs.Add(run); return true; });
        return new(runs.ToArray(), complete);
    }

    // CLI comparisons stream runs so memory is bounded by the current trace.
    public static bool Visit(Flow graph, string[] faults, int limit, Func<Run, bool> visit)
    {
        var injected = CheckInputs(graph, faults);
        var prefix = new string[graph.Nodes.Length];
        int length = 0;
        for (int count = 0; count < limit; count++)
        {
            // Replay the prefix in a fresh world, descending by first choice to the next leaf.
            var run = RunPrefix(graph, injected, prefix.AsSpan(0, length));
            if (!visit(run)) return false;

            // Advance the deepest choice with an unvisited sibling. Even at the exact
            // limit this distinguishes exhaustion from a truncated search.
            int i = run.Trace.Length - 1;
            for (; i >= 0; i--)
            {
                var frame = run.Trace[i];
                int next = Array.IndexOf(frame.Eligible, frame.Id) + 1;
                if (next < frame.Eligible.Length)
                {
                    prefix[i] = frame.Eligible[next];
                    break;
                }
            }
            if (i < 0)
                return true;

            length = i + 1;
            for (int j = 0; j < i; j++)
                prefix[j] = run.Trace[j].Id;
        }
        return false;
    }

    private static Run RunPrefix(Flow graph, HashSet<string> injected, ReadOnlySpan<string> prefix,
        HashSet<string>? held = null)
    {
        var settled = new Dictionary<string, Frame>(StringComparer.Ordinal);
        var world = new Dictionary<string, int>(StringComparer.Ordinal);
        var effects = new List<Event>();
        var failures = new List<Failure>();
        var trace = new Frame[graph.Nodes.Length];
        var choices = new List<(Node Node, Result Decision)>();

        for (int i = 0; i < trace.Length; i++)
        {
            choices.Clear();
            bool waitingForRead = false;
            foreach (var node in graph.Nodes)
            {
                if (settled.ContainsKey(node.Id))
                    continue;
                var decision = Decide(node, settled);
                if (decision.State == "ready" && held?.Contains(node.Id) == true)
                {
                    waitingForRead = true;
                    continue;
                }
                if (decision.State != "pending")
                    choices.Add((node, decision));
            }

            if (choices.Count == 0 && waitingForRead)
            {
                trace = trace[..i];
                break;
            }
            if (choices.Count == 0)
                throw new InvalidDataException($"No eligible transition at frame {i}. Pending: " +
                    string.Join(", ", graph.Nodes.Where(n => !settled.ContainsKey(n.Id)).Select(n => n.Id)));

            var eligible = choices.Select(choice => choice.Node.Id).ToArray();
            int index = i < prefix.Length ? Array.IndexOf(eligible, prefix[i]) : 0;
            if (index < 0)
                throw new InvalidDataException(
                    $"Frame {i}: '{prefix[i]}' is not eligible. Choose from {string.Join(", ", eligible)}.");

            var (chosen, result) = choices[index];
            if (result.State == "ready")
            {
                result = Evaluate(chosen, settled, world, injected.Contains(chosen.Id));
                if (result.State == "failed")
                    failures.Add(new(chosen.Id, result.Reason!));
                if (chosen.Resource != null)
                    effects.Add(new(chosen.Id, chosen.Resource, chosen.Op, result.Value, result.Reason));
            }
            trace[i] = new(chosen.Id, eligible, result.State, result.Value, result.Reason);
            settled.Add(chosen.Id, trace[i]);
        }

        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (port, id) in graph.Outputs)
            if (settled.TryGetValue(id, out var producer) && producer.Value is int value)
                values.Add(port, value);

        return new(trace, new(values, Normalize(effects),
            failures.OrderBy(f => f.Id, StringComparer.Ordinal).ToArray(), world));
    }

    private readonly record struct Result(string State, int? Value = null, string? Reason = null);

    private static Result Decide(Node node, Dictionary<string, Frame> settled)
    {
        // An outer deselection wins even if an inner condition or input failed.
        foreach (var guard in node.Guards)
        {
            if (!settled.TryGetValue(guard.Id, out var condition))
                return new("pending");
            if (condition.State != "ok")
                return new("blocked", Reason: $"guard {guard.Id} {condition.State}");
            if ((condition.Value != 0) != guard.Nonzero)
                return new("skipped", Reason: $"guard {guard.Id} was {(guard.Nonzero ? "zero" : "nonzero")}");
        }

        // Any known blocker settles the node without waiting for the remaining
        // dependencies. Order constrains attempts only, never skips or blocks.
        bool waiting = false;
        foreach (var id in node.Success)
        {
            if (!settled.TryGetValue(id, out var prior))
                waiting = true;
            else if (prior.State is "failed" or "blocked")
                return new("blocked", Reason: $"predecessor {id} {prior.State}");
        }
        // Before selection only the condition matters. Once it succeeds, the
        // selected producer alone determines value readiness, even if it is an alias.
        ReadOnlySpan<string> inputs = node.Inputs;
        if (node.Op == "select")
        {
            int required = settled.TryGetValue(inputs[0], out var test) && test.State == "ok"
                ? (test.Value != 0 ? 1 : 2) : 0;
            inputs = inputs.Slice(required, 1);
        }
        foreach (var id in inputs)
        {
            if (!settled.TryGetValue(id, out var input))
                waiting = true;
            else if (input.State != "ok")
                return new("blocked", Reason: $"input {id} {input.State}");
        }
        if (waiting)
            return new("pending");
        foreach (var id in node.Order)
            if (!settled.ContainsKey(id))
                return new("pending");
        return new("ready");
    }

    private static Result Evaluate(Node node, Dictionary<string, Frame> settled,
        Dictionary<string, int> world, bool inject)
    {
        if (inject)
            return new("failed", Reason: "injected");

        int Input(int i) => settled[node.Inputs[i]].Value!.Value;
        switch (node.Op)
        {
            case "const": return new("ok", node.Value);
            case "add": return new("ok", unchecked(Input(0) + Input(1)));
            case "sub": return new("ok", unchecked(Input(0) - Input(1)));
            case "mul": return new("ok", unchecked(Input(0) * Input(1)));
            case "div":
            case "mod":
                int left = Input(0), right = Input(1);
                if (right == 0)
                    return new("failed", Reason: "division by zero");
                // Both signed division and remainder can trap on this pair in the CLR.
                if (left == int.MinValue && right == -1)
                    return new("ok", node.Op == "div" ? int.MinValue : 0);
                return new("ok", node.Op == "div" ? left / right : left % right);
            case "less": return new("ok", Input(0) < Input(1) ? 1 : 0);
            case "select": return new("ok", Input(Input(0) != 0 ? 1 : 2));
            case "check": return Input(0) == 0 ? new("failed", Reason: "validation") : new("ok", Input(0));
            case "fail": return new("failed", Reason: "explicit");
            case "read": return new("ok", world.GetValueOrDefault(node.Resource!));
            case "write":
                world[node.Resource!] = Input(0);
                return new("ok", Input(0));
            case "copy":
            case "opaque": return new("ok", Input(0));
            default: throw new InvalidDataException($"{node.Id}: unsupported operation '{node.Op}'.");
        }
    }

    private static Event[] Normalize(List<Event> effects)
    {
        // OrderBy is stable, preserving attempts on each resource. Even a failed
        // opaque attempt is a barrier between independently sortable segments.
        var normalized = new List<Event>(effects.Count);
        int start = 0;
        for (int i = 0; i <= effects.Count; i++)
        {
            if (i < effects.Count && effects[i].Resource != "*")
                continue;
            normalized.AddRange(effects.GetRange(start, i - start).OrderBy(e => e.Resource, StringComparer.Ordinal));
            if (i < effects.Count)
                normalized.Add(effects[i]);
            start = i + 1;
        }
        return normalized.ToArray();
    }

    // Check execution prerequisites only. In particular, do not infer or repair
    // missing success, guard or resource edges from lexical position.
    private static HashSet<string> CheckInputs(Flow graph, string[] faults)
    {
        if (graph is not { Version: 1, Nodes: not null, Outputs: not null } || faults == null)
            throw new InvalidDataException("Simulation requires a version 1 graph, nodes, outputs and fault IDs.");

        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (node == null || string.IsNullOrEmpty(node.Id) || !nodes.TryAdd(node.Id, node))
                throw new InvalidDataException($"Missing or duplicate node ID '{node?.Id}'.");
            if (node.Inputs == null || node.Success == null || node.Order == null || node.Guards == null)
                throw new InvalidDataException($"{node.Id}: missing dependency list.");

            int arity = node.Op switch
            {
                "const" or "fail" or "read" => 0,
                "copy" or "check" or "write" or "opaque" => 1,
                "add" or "sub" or "mul" or "div" or "mod" or "less" => 2,
                "select" => 3,
                _ => throw new InvalidDataException($"{node.Id}: unsupported operation '{node.Op}'.")
            };
            if (node.Inputs.Length != arity || (node.Op == "const") != node.Value.HasValue)
                throw new InvalidDataException($"{node.Id}: invalid operands for {node.Op}.");
            bool validResource = node.Op switch
            {
                "read" or "write" => !string.IsNullOrEmpty(node.Resource) && node.Resource != "*",
                "opaque" => node.Resource == "*",
                _ => node.Resource == null
            };
            if (!validResource)
                throw new InvalidDataException($"{node.Id}: invalid resource for {node.Op}.");
        }

        void RequireNode(string owner, string? id)
        {
            if (id == null || !nodes.ContainsKey(id))
                throw new InvalidDataException($"{owner}: unknown node '{id}'.");
        }
        foreach (var node in graph.Nodes)
        {
            foreach (var guard in node.Guards)
                RequireNode(node.Id, guard?.Id);
            foreach (var id in node.Inputs.Concat(node.Success).Concat(node.Order))
                RequireNode(node.Id, id);
        }
        foreach (var (port, id) in graph.Outputs)
            RequireNode($"Output {port}", id);

        var injected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in faults)
        {
            if (id == null || !nodes.TryGetValue(id, out var node) || node.Resource == null)
                throw new InvalidDataException($"Fault '{id}' must target a read, write or opaque node.");
            injected.Add(id);
        }
        return injected;
    }
}
