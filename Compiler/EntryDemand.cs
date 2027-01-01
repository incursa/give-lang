// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Monad.Computation;

namespace Monad.Compiler;

// Backward may-demand on a verified, closed package. No predicate is assumed
// constant here. Any simplification of unreachable branches belongs upstream.
internal static class EntryDemand
{
    // Zero-based flattened leaves, keyed by the exact descriptor with origin.
    // A physical field needs its entire range unused before it can be dropped.
    // Absence is not permission to remove a leaf. A nested owner and child can
    // have different masks when another constructor also uses the child type.
    internal static ImmutableHashSet<(string Port, int Offset)> UnusedLeaves(
        EntryPackage package, int budget = 200000)
    {
        if (budget <= 0 || package.Library != null) return [];

        var bodies = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        var shapes = new Dictionary<string, RecordLayout>(StringComparer.Ordinal);
        var sites = new Dictionary<string, List<(string Caller, Activity Call, int Owned)>>(StringComparer.Ordinal);
        var needed = new Dictionary<(string Body, int Slot), BigInteger>();
        var pending = new Queue<(string Body, int Slot, BigInteger Added)>();
        var masks = new Dictionary<string, BigInteger>(StringComparer.Ordinal);

        // Union formal demands at every call site, including mixed callers.
        // This can retain extra fields but never treats one caller as unique.
        foreach (var (body, plan) in bodies)
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            budget -= 1 + a.Inputs.Length;
            if (budget < 0) return [];
            if (a.Type.StartsWith("record.", StringComparison.Ordinal) && !shapes.ContainsKey(a.Type))
            {
                if ((budget -= a.Type.Length) < 0) return [];
                var layout = RecordLayout.Ports(a.Type).First().Layout;
                if ((budget -= layout.Leaves.Length) < 0) return [];
                shapes.Add(a.Type, layout);
            }
            // A step owns its current state and item. Only formals 3..N
            // alias same-position inputs at iteration sites.
            string? loop = Iteration.StepName(a.Name) ?? ScalarPlan.FoldName(a.Name);
            if (loop != null || a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                string callee = loop ?? a.Name[5..];
                if (!sites.TryGetValue(callee, out var callers)) sites.Add(callee, callers = []);
                callers.Add((body, a, loop == null ? 0 : 2));
            }
        }

        // Use the entire verified layout width, including offsets above 63.
        BigInteger Full(string type) => shapes.TryGetValue(type, out var layout)
            ? (BigInteger.One << layout.Leaves.Length) - 1 : BigInteger.One;

        void Need(string body, int id, BigInteger leaves)
        {
            var key = (body, id);
            BigInteger old = needed.GetValueOrDefault(key);
            BigInteger added = leaves & ~old;
            if (added.IsZero) return;
            needed[key] = old | added;
            pending.Enqueue((body, id, added));
        }

        void Whole(string body, int id) => Need(body, id, Full(bodies[body].Steps[id - 1].Activity.Type));

        foreach (string export in package.Exports) Whole(export, bodies[export].Result);
        foreach (var (body, plan) in bodies)
        {
            foreach (int id in plan.Roots)
                if (id != plan.Result) Whole(body, id);
            foreach (var step in plan.Steps)
                if (step.Activity.Effect != Effect.Pure || step.Activity.Name.StartsWith("host.", StringComparison.Ordinal))
                    Whole(body, step.Activity.Id);
        }

        while (pending.TryDequeue(out var work))
        {
            var (body, id, added) = work;
            var step = bodies[body].Steps[id - 1];
            var a = step.Activity;
            budget -= 1 + a.Inputs.Length + a.Guards.Length + a.After.Length + step.Predecessors.AsSpan().Length;
            if (budget < 0) return [];
            if (shapes.ContainsKey(a.Type)) masks[a.Type] = masks.GetValueOrDefault(a.Type) | added;

            if (step.Previous is int previous) Whole(body, previous);
            foreach (int prior in step.Predecessors.AsSpan()) Whole(body, prior);
            foreach (int guard in a.Guards) Whole(body, Math.Abs(guard));
            // Success of a product requires completion of all its descendants.
            foreach (int prior in a.After) Whole(body, prior);

            if (a.Form == Form.Argument)
            {
                if (!sites.TryGetValue(body, out var callers)) continue;
                if ((budget -= callers.Count) < 0) return [];
                foreach (var (caller, call, owned) in callers)
                    if (id > owned) Need(caller, call.Inputs[id - 1], added);
            }
            else if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                string child = a.Name[5..];
                Need(child, bodies[child].Result, added);
            }
            else if (a.Name == "Record")
            {
                var fields = shapes[a.Type].Fields;
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    int width = field.Child?.Leaves.Length ?? 1;
                    BigInteger bits = (added >> field.Offset) & ((BigInteger.One << width) - 1);
                    if (!bits.IsZero) Need(body, a.Inputs[i], bits);
                }
            }
            else if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
                Need(body, a.Inputs[0], added << int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture));
            else if (a.Name == "Copy") Need(body, a.Inputs[0], added);
            else if (a.Form == Form.Select)
            {
                Whole(body, a.Inputs[0]);
                Need(body, a.Inputs[1], added);
                Need(body, a.Inputs[2], added);
            }
            else if ((Iteration.StepName(a.Name) ?? ScalarPlan.FoldName(a.Name)) is { } loop)
            {
                // Retain the whole source, seed, stop decision and next state.
                // A capture becomes live only through a demanded step formal.
                Whole(body, a.Inputs[0]);
                Whole(body, a.Inputs[1]);
                if (Iteration.IsRange(a.Name)) Whole(body, a.Inputs[2]);
                Whole(loop, bodies[loop].Result);
            }
            else
            {
                // Treat observations, checks and unrecognized consumers as strict.
                foreach (int input in a.Inputs) Whole(body, input);
            }
        }

        var unused = ImmutableHashSet.CreateBuilder<(string Port, int Offset)>();
        foreach (var (port, mask) in masks)
            for (int i = 0; i < shapes[port].Leaves.Length; i++)
                if ((mask & (BigInteger.One << i)).IsZero) unused.Add((port, i));
        return unused.ToImmutable();
    }
}
