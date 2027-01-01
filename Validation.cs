// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static class Validation
{
    public static Flow Compile(Source source)
    {
        var graph = Frontend.Lower(source);
        Verifier.Verify(graph);
        return graph;
    }

    // A map has no property order. Node, guard, input and dependency sequences still do.
    public static bool SameGraph(Flow left, Flow right) =>
        left.Version == right.Version && left.Outputs.Count == right.Outputs.Count
        && left.Outputs.All(p => right.Outputs.TryGetValue(p.Key, out var value) && value == p.Value)
        && Format.Json(left.Nodes) == Format.Json(right.Nodes);

    // Canonical graph equality checks fidelity to this lowering, not semantic equivalence.
    public static void CheckTranslation(Source source, Flow graph)
    {
        Verifier.Verify(graph);
        var expected = Compile(source);
        if (!SameGraph(graph, expected))
            throw new InvalidDataException("Graph differs from canonical lowering. Check guards, success, order, ports and provenance.");
    }

    public static Flow RemoveSuccess(Flow graph, string target, string predecessor)
    {
        if (!graph.Nodes.Any(n => n.Id == target && n.Success.Contains(predecessor)))
            throw new InvalidDataException($"No success edge {predecessor} -> {target}.");
        return graph with
        {
            Nodes = graph.Nodes.Select(n => n.Id == target
                ? n with { Success = n.Success.Where(x => x != predecessor).ToArray() }
                : n).ToArray()
        };
    }

    public static void CheckFaults(Flow graph, string[] faults)
    {
        var possible = graph.Nodes.Where(n => n.Resource != null).Select(n => n.Id).ToHashSet();
        foreach (var fault in faults)
            if (!possible.Remove(fault))
                throw new InvalidDataException($"Unknown, repeated or non-effect fault ID '{fault}'.");
    }

    public static (Run Run, bool Matches) Replay(Witness witness)
    {
        var (source, graph, faults, recorded) = witness;
        Verifier.Verify(graph);
        CheckFaults(graph, faults);
        var actual = Simulator.Execute(graph, faults, recorded.Trace.Select(f => f.Id).ToArray());
        if (Format.Json(recorded.Trace) != Format.Json(actual.Trace) || !Compare.Equal(recorded.Observation, actual.Observation))
            throw new InvalidDataException("Replay diverged from recorded frames or observation.");
        return (actual, Compare.Equal(Reference.Evaluate(source, faults), actual.Observation));
    }

    // Enumerate subsets by cardinality so the fault-free case is always first.
    public static IEnumerable<string[]> FaultSets(Flow graph, int maximum)
    {
        var ids = graph.Nodes.Where(n => n.Resource != null).Select(n => n.Id).ToArray();
        yield return [];
        for (var size = 1; size <= Math.Min(maximum, ids.Length); size++)
        {
            var indices = Enumerable.Range(0, size).ToArray();
            while (true)
            {
                yield return indices.Select(j => ids[j]).ToArray();
                int i = size - 1;
                while (i >= 0 && indices[i] == ids.Length - size + i) i--;
                if (i < 0) break;
                indices[i]++;
                while (++i < size) indices[i] = indices[i-1] + 1;
            }
        }
    }
}
