// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Apps;

/// <summary>Finds outstanding demand in a verified Flow. Execution permissions stay with the scheduler.</summary>
public static class Demand
{
    /// <summary>
    /// Recompute after each settlement. Only prevalidated optional read IDs outside
    /// the returned set are candidates for cooperative cancellation.
    /// </summary>
    public static HashSet<string> Needed(Flow graph, IReadOnlyDictionary<string, Outcome> settled,
        IReadOnlySet<string> optional)
    {
        var needed = new HashSet<string>(graph.Outputs.Values, StringComparer.Ordinal);

        // Every edge points to an earlier node. By the time we visit a producer,
        // all its consumers have contributed demand, including shared aliases.
        for (int i = graph.Nodes.Length - 1; i >= 0; i--)
        {
            var node = graph.Nodes[i];
            if (settled.ContainsKey(node.Id))
            {
                needed.Remove(node.Id);
                continue;
            }

            bool observable = node.Op switch
            {
                "read" => !optional.Contains(node.Id),
                "write" or "opaque" or "check" or "div" or "mod" or "fail" => true,
                _ => false
            };
            if (!observable && !needed.Contains(node.Id)) continue;

            // Outer tests still decide skip versus block, even when an inner
            // test or an operand already rules out an attempt.
            bool inactive = false;
            foreach (var guard in node.Guards)
            {
                if (!settled.TryGetValue(guard.Id, out var test))
                    needed.Add(guard.Id);
                else if (test.State != "ok" || (test.Value != 0) != guard.Nonzero)
                {
                    inactive = true;
                    break;
                }
            }
            if (inactive)
            {
                needed.Remove(node.Id);
                continue;
            }

            needed.Add(node.Id);
            // A definite blocker permits settlement without the other operands
            // or permissions. A skipped serial predecessor is neutral.
            if (node.Success.Any(id => settled.TryGetValue(id, out var prior) &&
                    prior.State is not ("ok" or "skipped"))) continue;

            ReadOnlySpan<string> inputs = node.Inputs;
            if (node.Op == "select")
            {
                // Until the decision both alternatives remain possible, even
                // if one has failed. Afterwards only the chosen value matters.
                if (settled.TryGetValue(inputs[0], out var condition))
                {
                    if (condition.State != "ok") continue;
                    inputs = inputs.Slice(condition.Value != 0 ? 1 : 2, 1);
                    if (Unavailable(inputs[0])) continue;
                }
            }
            else if (node.Inputs.Any(Unavailable)) continue;

            foreach (var id in inputs) needed.Add(id);
            needed.UnionWith(node.Success);
            needed.UnionWith(node.Order);
        }
        return needed;

        bool Unavailable(string id) => settled.TryGetValue(id, out var input) && input.State != "ok";
    }
}
