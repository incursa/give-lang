// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Library.Duplex;

// Derive pure subprograms from the verified entry. Static GET arguments
// must be closed. The response computation takes the actual SendV3 packet.
internal sealed class Slices(EntryPackage package, Plan plan)
{
    private const string Name = "Pending.Value";

    internal object Constant(int root, Activity request)
    {
        var pure = Extract(root, 0, request, out _);
        var linked = pure.Link([Name], [])[Name];
        return new EntryRunner(linked, (_, _) => throw new InvalidOperationException()).RunChecked([]);
    }

    internal EntryPackage Response(int root, Activity request, out HashSet<int> covered) =>
        Extract(root, request.Id, request, out covered);

    private EntryPackage Extract(int root, int parameter, Activity request, out HashSet<int> covered)
    {
        // A serial statement can attach the same prior obligations to
        // every argument and response field. The scheduler keeps them
        // on the request. Never remove a value dependency or a local check.
        var external = request.After.ToHashSet();
        HashSet<int> used = [root];
        foreach (var step in plan.Steps.Reverse())
        {
            var a = step.Activity;
            if (!used.Contains(a.Id) || a.Id == parameter) continue;
            if (a.Effect != Effect.Pure || a.Form == Form.Argument ||
                step.Previous != null || !step.Predecessors.IsDefaultOrEmpty)
                throw new InvalidDataException($"Expected pure computation at slot {a.Id}.");
            used.UnionWith(a.Inputs);
            used.UnionWith(a.After.Where(id => !external.Contains(id)));
            used.UnionWith(a.Guards.Select(Math.Abs));
        }
        Dictionary<int,int> map = [];
        List<Activity> slots = [];
        if (parameter != 0)
        {
            if (!used.Remove(parameter)) throw new InvalidDataException("Missing HTTP response dependency.");
            slots.Add(new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0));
            map[parameter] = 1;
        }
        foreach (int id in used.Order())
        {
            var a = plan.Steps[id - 1].Activity;
            map[id] = slots.Count + 1;
            slots.Add(a with {
                Id = map[id], Inputs = [.. a.Inputs.Select(i => map[i])],
                After = [.. a.After.Where(id => !external.Contains(id)).Select(i => map[i])],
                Guards = [.. a.Guards.Select(i => Math.Sign(i) * map[Math.Abs(i)])]
            });
        }
        covered = used;
        var value = new NamedPlan(Name, Plan.Create([.. slots], map[root]));
        var closure = new EntryPackage([value, .. package.Definitions.Where(d => d.Name != package.Exports.Single())], [Name]);
        if (!closure.Analyze(Name).Requirements.IsEmpty)
            throw new InvalidDataException("Host work inside a pure dependency.");
        return closure;
    }
}
