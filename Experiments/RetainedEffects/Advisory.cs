// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace RetainedEffects;

// Body-qualified slots describe definitions, never invocation counts. Possible
// means the checked closure can reach this site, without choosing guards.
internal sealed record Site(string Body, int Slot, bool Possible);
internal sealed record Edge(Site At, string Target, bool Iteration, ImmutableArray<int> Arguments);
internal sealed record Claim(HostRequirement Contract, ImmutableArray<Site> Sites)
{
    internal bool Possible => Sites.Any(s => s.Possible);
}

internal sealed record Advisory(string Entry, ImmutableArray<int> RequiredArguments,
    ImmutableArray<Edge> Calls, ImmutableArray<Site> Requires, ImmutableArray<Claim> Hosts)
{
    // Only a validated package supplies definitions and signatures. The
    // analysis accepts no providers and cannot construct or change a binding.
    internal static Advisory Read(EntryPackage package, string entry)
    {
        var root = package.Analyze(entry);
        var definitions = root.Dependencies.Append(root).ToDictionary(d => d.Name, StringComparer.Ordinal);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(entry);
        while (pending.TryPop(out var name))
        {
            if (!reachable.Add(name)) continue;
            var body = definitions[name];
            foreach (int slot in body.Slots)
                if (EntryRegistry.DefinitionTarget(body.Plan.Steps[slot - 1].Activity.Name) is { } child)
                    pending.Push(child);
        }

        var sites = root.Requirements.ToDictionary(r => r.Name,
            r => (Contract: r, Sites: new List<Site>()), StringComparer.Ordinal);
        var calls = ImmutableArray.CreateBuilder<Edge>();
        var gates = ImmutableArray.CreateBuilder<Site>();
        foreach (var body in definitions.Values.OrderBy(b => b.Name, StringComparer.Ordinal))
        {
            var possible = body.Slots.ToHashSet();
            foreach (var step in body.Plan.Steps)
            {
                var op = step.Activity;
                var at = new Site(body.Name, op.Id, reachable.Contains(body.Name) && possible.Contains(op.Id));
                if (EntryRegistry.DefinitionTarget(op.Name) is { } child)
                {
                    calls.Add(new(at, child, Iteration.StepName(op.Name) != null || ScalarPlan.FoldName(op.Name) != null, op.Inputs));
                    continue; // a loop's effect is a summary, not a second host operation
                }
                if (op.Name == "Require") gates.Add(at);
                if (!op.Name.StartsWith("host.", StringComparison.Ordinal)) continue;
                // Even a host operation labeled Pure has an external implementation.
                var (contract, occurrences) = sites[op.Name];
                if (op.Effect != contract.Effect || op.Resource != contract.Resource ||
                    op.Groups.IsDefault != contract.Groups.IsDefault ||
                    !op.Groups.IsDefault && !op.Groups.Order(StringComparer.Ordinal)
                        .SequenceEqual(contract.Groups.Order(StringComparer.Ordinal)) ||
                    op.Type != contract.Output ||
                    !op.Inputs.Select(i => body.Plan.Steps[i - 1].Activity.Type).SequenceEqual(contract.Inputs))
                    throw new InvalidDataException($"Inconsistent retained host claim at {body.Name}/{op.Id}.");
                occurrences.Add(at);
            }
        }
        if (sites.Values.Any(v => v.Sites.Count == 0))
            throw new InvalidDataException("Unaccounted host declaration.");
        return new(entry, root.RequiredArguments, calls.ToImmutable(), gates.ToImmutable(),
            [.. root.Requirements.Select(r => new Claim(r, [.. sites[r.Name].Sites]))]);
    }

}
