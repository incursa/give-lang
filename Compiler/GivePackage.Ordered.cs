// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    // Retained call.* edges are pure by construction. Keep that reader
    // contract. Replace calls to read-only or ordered helpers with their
    // checked activities, after binding, before rebuilding resource chains.
    // Never cache an expansion in the caller. A changed body under an
    // unchanged imported signature must take effect on the very next emit.
    private static Dictionary<string, NamedPlan> ExpandEffectful(
        Dictionary<string, NamedPlan> selected, ImmutableArray<string> entries, HostOrigins? origins = null)
    {
        static string? Child(Activity a) => EntryRegistry.DefinitionTarget(a.Name);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var done = new Dictionary<string, NamedPlan>(StringComparer.Ordinal);
        var expand = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(string Name, bool Finish)>();
        foreach (var entry in entries) stack.Push((entry, false));
        while (stack.TryPop(out var visit))
        {
            var name = visit.Name;
            if (done.ContainsKey(name)) continue;
            if (!selected.TryGetValue(name, out var body))
                throw new InvalidDataException($"Missing definition '{name}'.");
            if (!visit.Finish)
            {
                if (!visiting.Add(name)) throw new InvalidDataException($"Cyclic effectful call '{name}'.");
                stack.Push((name, true));
                foreach (var step in body.Plan.Steps)
                    if (Child(step.Activity) is { } target) stack.Push((target, false));
                continue;
            }

            visiting.Remove(name);
            if (body.Plan.Steps.Any(s => Child(s.Activity) is { } child && expand.Contains(child)))
                body = ExpandBody(body, done, expand, origins);
            if (body.Plan.Steps.Any(s => s.Activity.Effect != Effect.Pure)) expand.Add(name);
            done.Add(name, body);
        }

        // Private inlined bodies are no longer declarations in the wire
        // model. Explicitly requested roots and shared pure callees remain.
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var needed = new Stack<string>(entries);
        while (needed.TryPop(out var name))
        {
            if (!keep.Add(name)) continue;
            foreach (var step in done[name].Plan.Steps)
                if (Child(step.Activity) is { } target) needed.Push(target);
        }
        return selected.Keys.Where(keep.Contains).ToDictionary(name => name, name => done[name], StringComparer.Ordinal);
    }

    private static NamedPlan ExpandBody(NamedPlan body, Dictionary<string, NamedPlan> done,
        HashSet<string> expand, HostOrigins? origins)
    {
        var plan = body.Plan;
        var output = ImmutableArray.CreateBuilder<Activity>();
        var values = new int[plan.Steps.Length + 1];
        var obligations = new ImmutableArray<int>[values.Length];

        int Add(Activity a)
        {
            if (output.Count == EntryPackage.MaxExpansionSteps)
                throw new InvalidDataException($"GV2039: Expanded calls in '{body.Name}' exceed the {EntryPackage.MaxBytes}-byte package budget.");
            output.Add(a with { Id = output.Count + 1 });
            return output.Count;
        }

        // A serial edge observes both the returned value and any other
        // mandatory work. Ordinary consumers still demand individual fields.
        IEnumerable<int> Predecessors(int slot)
        {
            yield return values[slot];
            if (!obligations[slot].IsDefault)
                foreach (int id in obligations[slot]) yield return id;
        }

        foreach (var step in plan.Steps)
        {
            var site = step.Activity;
            var outer = site with
            {
                Inputs = [.. site.Inputs.Select(i => values[i])],
                Guards = [.. site.Guards.Select(g => Math.Sign(g) * values[Math.Abs(g)])],
                After = [.. site.After.SelectMany(Predecessors).Distinct()]
            };
            if (Iteration.StepName(site.Name) is { } loop)
            {
                var (effect, resource) = Iteration.Effects(done[loop].Plan);
                outer = outer with { Effect = effect, Resource = resource };
            }
            if (!site.Name.StartsWith("call.", StringComparison.Ordinal) || !expand.Contains(site.Name[5..]))
            {
                values[site.Id] = Add(outer);
                origins?.Record(body.Name, values[site.Id], site.Name, site.Id, 0);
                continue;
            }

            var child = done[site.Name[5..]].Plan;
            int count = child.Steps.TakeWhile(s => s.Activity.Form == Form.Argument).Count();
            if (count != site.Inputs.Length || child.Steps[child.Result - 1].Activity.Type != site.Type ||
                child.Steps.Any(s => s.Activity.Effect == Effect.Read) &&
                child.Steps.Any(s => s.Activity.Effect == Effect.Ordered) ||
                !child.Steps.Take(count).Select(s => s.Activity.Type)
                    .SequenceEqual(outer.Inputs.Select(i => output[i - 1].Type)))
                throw new InvalidDataException($"GV4003: Inconsistent effectful call '{site.Name}' in '{body.Name}'.");

            // Alias arguments, including repeated occurrences. A guard is
            // tested before After. Give a bare parameter used as an inner
            // guard its own admission gate when a serial caller precedes it.
            var slots = new int[child.Steps.Length + 1];
            for (int i = 1; i <= count; i++) slots[i] = outer.Inputs[i - 1];
            if (!outer.After.IsEmpty)
                foreach (int guard in child.Steps.SelectMany(s => s.Activity.Guards)
                    .Select(Math.Abs).Where(g => g <= count).Distinct())
                    slots[guard] = Add(new(0, Form.Apply, "Copy", child.Steps[guard - 1].Activity.Type,
                        [slots[guard]], outer.Guards, outer.After));

            for (int i = count; i < child.Steps.Length; i++)
            {
                var a = child.Steps[i].Activity;
                slots[a.Id] = Add(a with
                {
                    Inputs = [.. a.Inputs.Select(p => slots[p])],
                    Guards = [.. outer.Guards, .. a.Guards.Select(g => Math.Sign(g) * slots[Math.Abs(g)])],
                    After = [.. outer.After.Concat(a.After.Select(p => slots[p])).Distinct()]
                });
                origins?.Record(body.Name, slots[a.Id], a.Name, site.Id, a.Id);
            }
            values[site.Id] = Add(new(0, Form.Apply, "Copy", outer.Type,
                [slots[child.Result]], outer.Guards, outer.After));
            obligations[site.Id] = [.. child.Roots.Skip(1).Select(i => slots[i])];
        }

        // Rebuild Previous and grouped predecessors from the original hook
        // descriptors. The regular package verifier checks the final graph.
        return new(body.Name, Plan.Create(output.ToImmutable(), values[plan.Result]));
    }
}
