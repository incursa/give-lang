// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace Monad;

/// <summary>Checks Flow v1 structure. Only a comparison with source can establish lowering fidelity.</summary>
public static class Verifier
{
    private const string Name = @"[A-Za-z_][A-Za-z0-9_]*";
    private const string Index = @"(?:0|[1-9][0-9]*)";
    private const string Pointer = $@"\A/functions/({Index})/body/{Index}(?:/(?:body|else)/{Index})*\z";

    private static bool Identifier(string? text) => text != null && Regex.IsMatch(text, $@"\A{Name}\z");

    public static void Verify(Flow graph)
    {
        if (graph is null) throw new InvalidDataException("Expected a graph.");
        if (graph.Version != 1) throw new InvalidDataException($"Unsupported graph version {graph.Version}, expected 1.");
        if (graph.Nodes is null) throw new InvalidDataException("Graph requires a nodes array.");
        if (graph.Outputs is null) throw new InvalidDataException("Graph requires an outputs map.");

        var prior = new Dictionary<string, Node>(StringComparer.Ordinal);
        var functions = new Dictionary<string, string>(StringComparer.Ordinal);
        var indices = new Dictionary<string, string>(StringComparer.Ordinal);
        var effects = new EffectHistory();
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var node = graph.Nodes[i] ?? throw new InvalidDataException($"nodes[{i}] is null.");
            // Reserved port suffixes cannot collide with source identifiers.
            var suffix = node.Op == "copy" ? $@"(?:/\$port/{Name})?" : "";
            if (node.Id is null || !Regex.IsMatch(node.Id, $@"\Amain(?:/{Name})+{suffix}\z"))
                throw new InvalidDataException($"nodes[{i}] has invalid occurrence id '{node.Id}', expected main/path.");
            if (prior.ContainsKey(node.Id))
                throw new InvalidDataException($"nodes[{i}] duplicates id '{node.Id}'.");
            if (!Identifier(node.Function))
                throw new InvalidDataException($"{node.Id} has invalid function '{node.Function}'.");
            var location = Regex.Match(node.Location ?? "", Pointer);
            if (!location.Success)
                throw new InvalidDataException($"{node.Id} has invalid step location '{node.Location}'.");
            var index = location.Groups[1].Value;
            if ((functions.TryGetValue(index, out var name) && name != node.Function) ||
                (indices.TryGetValue(node.Function, out var previous) && previous != index))
                throw new InvalidDataException($"{node.Id} has inconsistent function '{node.Function}' at {node.Location}.");
            functions[index] = node.Function;
            indices[node.Function] = index;

            VerifyOperation(node);
            VerifyDependencies(node, prior);
            effects.CheckAndRecord(node, graph.Nodes, i);
            // Inserting last makes every edge strictly backward, ruling out cycles across edge kinds.
            prior.Add(node.Id, node);
        }

        foreach (var (port, id) in graph.Outputs)
        {
            if (!Identifier(port)) throw new InvalidDataException($"Invalid output port '{port}'.");
            if (id is null || !prior.TryGetValue(id, out var producer))
                throw new InvalidDataException($"Output '{port}' references unknown node '{id}'.");
            if (producer.Guards.Length != 0)
                throw new InvalidDataException($"Output '{port}' exposes branch-local node '{id}'.");
        }
    }

    private static void VerifyOperation(Node node)
    {
        int arity = node.Op switch
        {
            "const" or "fail" or "read" => 0,
            "copy" or "check" or "write" or "opaque" => 1,
            "add" or "sub" or "mul" or "div" or "mod" or "less" => 2,
            "select" => 3,
            _ => throw new InvalidDataException($"{node.Id} has unknown primitive op '{node.Op}'.")
        };
        if (node.Inputs?.Length != arity)
            throw new InvalidDataException($"{node.Id} ({node.Op}) requires an inputs array of length {arity}.");
        if (node.Value.HasValue != (node.Op == "const"))
            throw new InvalidDataException(node.Op == "const"
                ? $"{node.Id} (const) requires an integer value."
                : $"{node.Id} ({node.Op}) cannot specify a value.");
        bool validResource = node.Op switch
        {
            "read" or "write" => Identifier(node.Resource),
            "opaque" => node.Resource == "*",
            _ => node.Resource is null
        };
        if (!validResource)
            throw new InvalidDataException($"{node.Id} ({node.Op}) has invalid resource '{node.Resource}'.");
    }

    private static void VerifyDependencies(Node node, Dictionary<string, Node> prior)
    {
        Node Earlier(string id, string edge) =>
            id != null && prior.TryGetValue(id, out var producer) ? producer :
                throw new InvalidDataException($"{node.Id} {edge} must reference an earlier node, got '{id}'.");

        if (node.Guards is null || node.Success is null)
            throw new InvalidDataException($"{node.Id} requires guards and success arrays.");

        // A value must be in scope before the guard that consumes it. Nested tests may repeat a condition.
        void Visible(string id, int depth, string edge)
        {
            var producer = Earlier(id, edge);
            if (!node.Guards.AsSpan(0, depth).StartsWith(producer.Guards))
                throw new InvalidDataException($"{node.Id} {edge} references '{producer.Id}' outside its guards.");
        }

        for (int i = 0; i < node.Guards.Length; i++)
        {
            var guard = node.Guards[i] ?? throw new InvalidDataException($"{node.Id} guards[{i}] is null.");
            Visible(guard.Id, i, $"guards[{i}]");
        }
        for (int i = 0; i < node.Inputs.Length; i++)
        {
            // Each alternative may also originate one level inside its own arm.
            // A sibling arm or deeper unrelated guard can never supply that value.
            if (node.Op == "select" && i > 0)
            {
                var producer = Earlier(node.Inputs[i], $"inputs[{i}]");
                if (producer.Guards.Length == node.Guards.Length + 1 &&
                    producer.Guards.AsSpan(0, node.Guards.Length).SequenceEqual(node.Guards) &&
                    producer.Guards[^1] == new Guard(node.Inputs[0], i == 1)) continue;
            }
            Visible(node.Inputs[i], node.Guards.Length, $"inputs[{i}]");
        }

        // Success can cross out of a branch because skipped predecessors count as neutral.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in node.Success)
        {
            Earlier(id, "success");
            if (!seen.Add(id)) throw new InvalidDataException($"{node.Id} duplicates success predecessor '{id}'.");
        }
    }

    private sealed class EffectHistory
    {
        private readonly List<int> all = [];
        private readonly List<int> opaque = [];
        private readonly Dictionary<string, List<int>> named = new(StringComparer.Ordinal);

        // Merge by lexical position so checking many disjoint resources does not scan the whole graph.
        public void CheckAndRecord(Node node, Node[] nodes, int position)
        {
            if (node.Order is null) throw new InvalidDataException($"{node.Id} requires an order array.");
            int next = 0;
            void Expect(int index)
            {
                string expected = nodes[index].Id;
                if (next >= node.Order.Length || node.Order[next] != expected)
                {
                    var actual = next < node.Order.Length ? node.Order[next] : "<missing>";
                    throw new InvalidDataException($"{node.Id} order[{next}] expected '{expected}', got '{actual}'.");
                }
                next++;
            }

            if (node.Resource == "*")
            {
                foreach (int index in all) Expect(index);
                opaque.Add(position);
            }
            else if (node.Resource is { } resource)
            {
                if (!named.TryGetValue(resource, out var same)) named[resource] = same = [];
                int barrier = 0;
                foreach (int index in same)
                {
                    while (barrier < opaque.Count && opaque[barrier] < index) Expect(opaque[barrier++]);
                    Expect(index);
                }
                while (barrier < opaque.Count) Expect(opaque[barrier++]);
                same.Add(position);
            }
            if (next < node.Order.Length)
                throw new InvalidDataException($"{node.Id} has unexpected order[{next}] '{node.Order[next]}'.");
            if (node.Resource != null) all.Add(position);
        }
    }
}
