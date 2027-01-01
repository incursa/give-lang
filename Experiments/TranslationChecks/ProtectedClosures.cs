// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace TranslationChecks;

// Accept an opaque boundary only if every retained body in its closure
// is identical. No provider instance, host binding or runner is needed.
internal static class ProtectedClosures
{
    // An explicit completion predecessor is outside DemandGraph's syntax.
    // Classify from validated plans, including dormant transitive definitions.
    // This scan never substitutes for the exact closure comparison below.
    internal static bool HasAfter(EntrySummary root, ref int fuel)
    {
        foreach (var body in root.Dependencies.Prepend(root))
        {
            int cost = 1 + body.Plan.Steps.Length;
            if (cost > fuel) throw new DemandGraph.Unsupported("completion scan budget");
            fuel -= cost;
            if (body.Plan.Steps.Any(s => !s.Activity.After.IsEmpty)) return true;
        }
        return false;
    }

    private static bool SameGrant(HostRequirement x, HostRequirement y) =>
        x.Name == y.Name && x.Inputs.SequenceEqual(y.Inputs) && x.Output == y.Output &&
        x.Effect == y.Effect && x.Resource == y.Resource && x.Groups.IsDefault == y.Groups.IsDefault &&
        x.Groups.AsSpan().SequenceEqual(y.Groups.AsSpan());

    internal static bool Match(EntryPackage before, EntryPackage after, List<string> roots,
        ref int fuel, ref int bytes)
    {
        if (before.Definitions.Length > DemandGraph.MaxDefinitions ||
            after.Definitions.Length > DemandGraph.MaxDefinitions) return false;
        foreach (string name in roots)
        {
            var a = before.Analyze(name).Requirements;
            var b = after.Analyze(name).Requirements;
            if (a.Length != b.Length || !a.Zip(b, SameGrant).All(same => same)) return false;
        }

        return SameBodies(before, after, roots, ref fuel, ref bytes);
    }

    // Also used for pure fold steps, which need not be exported roots.
    internal static bool SameBodies(EntryPackage before, EntryPackage after, IEnumerable<string> roots,
        ref int fuel, ref int bytes)
    {
        int entries = before.Definitions.Length + after.Definitions.Length;
        if (before.Definitions.Length > DemandGraph.MaxDefinitions ||
            after.Definitions.Length > DemandGraph.MaxDefinitions || entries > fuel) return false;
        fuel -= entries;
        var left = before.Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var right = after.Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var name))
        {
            if (!seen.Add(name)) continue;
            if (!left.TryGetValue(name, out var a) || !right.TryGetValue(name, out var b)) return false;
            int slots = a.Plan.Steps.Length;
            if (slots != b.Plan.Steps.Length || a.Plan.ConstantBytes != b.Plan.ConstantBytes) return false;
            int cost = 1 + slots + a.Plan.Steps.Sum(s => s.Activity.Inputs.Length +
                s.Activity.Guards.Length + s.Activity.After.Length + s.Predecessors.AsSpan().Length);
            if (cost > fuel || a.Plan.ConstantBytes > bytes) return false;
            fuel -= cost;
            bytes -= a.Plan.ConstantBytes;

            // Canonical single-body documents cover the full typed operation
            // stream, signed guards, order evidence, modes, resource and groups.
            // Equality makes either side's complete edge list sufficient.
            if (PlanDocument.Write([a]) != PlanDocument.Write([b])) return false;
            foreach (var step in a.Plan.Steps)
                if (EntryRegistry.DefinitionTarget(step.Activity.Name) is { } target) pending.Push(target);
        }
        return true;
    }
}
