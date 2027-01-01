// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.LiveChoice;

internal enum State { Ok, Failed, Skipped, Blocked }
internal readonly record struct Outcome(State State, int? Value = null, string? Error = null);
internal sealed record Drain(IReadOnlyDictionary<string, Outcome> Nodes, Failure[] Failures)
{
    public bool Success => Failures.Length == 0 && Nodes.Values.All(n => n.State is State.Ok or State.Skipped);
}

internal sealed record Execution(Task<Outcome> Result, Task<Drain> Drained)
{
    // The compiler path runs Verifier.Verify first. Tests can also supply known
    // topological graphs directly, independent of parser and lowering changes.
    public static Execution StartVerified(Flow graph, Func<Node, Task<int>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (graph.Version != 1 || graph.Nodes.Length is < 1 or > 256 ||
            graph.Outputs.Count != 1 || !graph.Outputs.TryGetValue("result", out var output))
            throw new InvalidDataException("Expected Flow v1 with 1..256 nodes and one result output.");

        // Reject unsupported work before invoking any host callback.
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var n = graph.Nodes[i];
            int arity = n.Op switch
            {
                "const" or "read" or "fail" => 0,
                "copy" or "check" => 1,
                "add" or "less" => 2,
                "select" => 3,
                _ => throw new InvalidDataException($"Unsupported operation {n.Op} at {n.Id}.")
            };
            if (n.Order.Length != 0)
                throw new InvalidDataException($"Unsupported resource order edges at {n.Id}.");
            if (n.Inputs.Length != arity || (n.Op == "const") != n.Value.HasValue ||
                (n.Op == "read") != (n.Resource != null))
                throw new InvalidDataException($"Invalid operands at {n.Id}.");
            foreach (var id in n.Inputs.Concat(n.Success).Concat(n.Guards.Select(g => g.Id)))
                if (!indices.ContainsKey(id)) throw new InvalidDataException($"Expected earlier node {id}.");
            if (!indices.TryAdd(n.Id, i)) throw new InvalidDataException($"Duplicate node {n.Id}.");
        }
        if (!indices.TryGetValue(output, out int result)) throw new InvalidDataException("Missing result producer.");

        // Each task only references earlier slots, already initialized and never replaced.
        // A suspended read returns control to this loop immediately.
        var tasks = new Task<Outcome>[graph.Nodes.Length];
        Task<Outcome> Lookup(string id) => tasks[indices[id]];
        for (int i = 0; i < tasks.Length; i++)
            tasks[i] = Evaluate(graph.Nodes[i], Lookup, read);
        return new(tasks[result], Finish());

        async Task<Drain> Finish()
        {
            var settled = await Task.WhenAll(tasks);
            var nodes = indices.ToDictionary(p => p.Key, p => settled[p.Value], StringComparer.Ordinal);
            var failures = nodes.Where(p => p.Value.State == State.Failed)
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new Failure(p.Key, p.Value.Error!)).ToArray();
            return new(nodes, failures);
        }
    }

    private static async Task<Outcome> Evaluate(Node node, Func<string, Task<Outcome>> lookup,
        Func<Node, Task<int>> read)
    {
        // Outer deselection overrides any failure or unresolved value in an inner arm.
        foreach (var guard in node.Guards)
        {
            var test = await lookup(guard.Id);
            if (test.State != State.Ok) return new(State.Blocked);
            if ((test.Value != 0) != guard.Nonzero) return new(State.Skipped);
        }

        // An observed blocker is decisive even when another prerequisite is pending.
        // Only register a wait for a select operand once the condition chooses it.
        var pending = new List<Task<Outcome>>();
        int a = 0, b = 0;
        while (true)
        {
            pending.Clear();
            foreach (string id in node.Success)
            {
                var prior = lookup(id);
                if (!prior.IsCompleted) pending.Add(prior);
                else if ((await prior).State is State.Blocked or State.Failed) return new(State.Blocked);
            }
            int needed = node.Op == "select" ? 2 : node.Inputs.Length;
            for (int i = 0; i < needed; i++)
            {
                int slot = node.Op == "select" && i == 1 && a == 0 ? 2 : i;
                var input = lookup(node.Inputs[slot]);
                if (!input.IsCompleted)
                {
                    pending.Add(input);
                    if (node.Op == "select") break;
                    continue;
                }
                var settled = await input;
                if (settled.State != State.Ok) return new(State.Blocked);
                if (i == 0) a = settled.Value!.Value;
                else b = settled.Value!.Value;
            }
            if (pending.Count == 0) break;
            await Task.WhenAny(pending);
        }

        if (node.Op == "read")
        {
            try { return new(State.Ok, await read(node)); }
            catch (Exception e) { return new(State.Failed, Error: e.Message); }
        }
        return node.Op switch
        {
            "const" => new(State.Ok, node.Value),
            "copy" => new(State.Ok, a),
            "add" => new(State.Ok, unchecked(a + b)),
            "less" => new(State.Ok, a < b ? 1 : 0),
            "select" => new(State.Ok, b),
            "check" when a != 0 => new(State.Ok, a),
            "check" => new(State.Failed, Error: "validation"),
            "fail" => new(State.Failed, Error: "explicit"),
            _ => throw new InvalidOperationException($"Unexpected operation {node.Op}.")
        };
    }
}
