// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>Specialize a verified package for exactly its published roots. This
/// is a deployment choice. The original package and any module pins stay valid.
/// No optimization decisions or extra authority are carried on the wire.</summary>
public static partial class GiveSpecialization
{
    public static EntryPackage Apply(EntryPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.Library != null) return package;

        var locked = Protected(package);
        var current = package;
        // Dropping a call can leave fewer contexts to join. Bound the number
        // of passes independently of call depth. An unknown fact never licenses
        // a rewrite and each candidate passes the ordinary verifier again.
        for (int pass = 0; pass < 8; pass++)
        {
            var facts = EntryFacts.Constants(current);
            var next = Rebuild(current, (name, plan) =>
                locked.Contains(name) ? plan : Simplify(name, plan, facts));
            next = Slim(next, locked);
            if (ReferenceEquals(next, current)) return current;
            current = next;
        }
        // Do not publish a partially converged result whose next application
        // would silently select a different public artifact.
        return package;
    }

    // Preserve complete grant sets, even for dormant calls. Keep ordering,
    // explicit settlement and recovery graphs together with their callees.
    private static HashSet<string> Protected(EntryPackage package)
    {
        var locked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in package.Exports)
        {
            var entry = package.Analyze(name);
            if (entry.Requirements.IsEmpty && Simple(entry.Plan) &&
                entry.Dependencies.All(d => Simple(d.Plan))) continue;
            locked.Add(name);
            foreach (var d in entry.Dependencies) locked.Add(d.Name);
        }
        return locked;
    }

    private static bool Simple(Plan plan) => plan.Roots.Length == 1 &&
        plan.Steps.All(s => s.Activity is { Effect: Effect.Pure, After.IsEmpty: true } a &&
            !EntryRegistry.IsObservation(a.Name) && !a.Name.StartsWith("host.", StringComparison.Ordinal));

    private static EntryPackage Rebuild(EntryPackage basis, Func<string, Plan, Plan> change)
    {
        var plans = basis.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(basis.Exports);
        bool changed = false;
        while (pending.TryPop(out var name))
        {
            if (!visited.Add(name)) continue;
            var old = plans[name];
            var plan = change(name, old);
            plans[name] = plan;
            changed |= !ReferenceEquals(old, plan);
            foreach (var step in plan.Steps)
            {
                var op = step.Activity.Name;
                if (EntryRegistry.DefinitionTarget(op) is { } child) pending.Push(child);
            }
        }
        if (!changed && visited.Count == plans.Count) return basis;
        var result = new EntryPackage([.. basis.Definitions.Where(d => visited.Contains(d.Name))
            .Select(d => new NamedPlan(d.Name, plans[d.Name]))], basis.Exports, null,
            basis.Library, [.. basis.RecordResults.Values]);
        foreach (string name in basis.Exports)
        {
            var before = basis.Analyze(name);
            var after = result.Analyze(name);
            if (before.Output != after.Output || !before.Inputs.SequenceEqual(after.Inputs))
                throw new InvalidDataException("Specialization changed a public signature.");
        }
        return result;
    }

    private static Plan Simplify(string body, Plan plan,
        ImmutableDictionary<(string Body, int Slot), int> facts)
    {
        bool Known(int id, out int value) => facts.TryGetValue((body, id), out value);
        bool Granted(int guard) => Known(Math.Abs(guard), out int n) && (guard > 0) == (n != 0);

        var alias = new int[plan.Steps.Length + 1];
        var activities = new Activity[plan.Steps.Length];
        bool changed = false;
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            alias[a.Id] = a.Id;
            if (a.Form == Form.Select && Known(a.Inputs[0], out int test))
            {
                alias[a.Id] = alias[a.Inputs[test != 0 ? 1 : 2]];
                changed = true;
            }
            if (a.Guards.Any(Granted))
            {
                a = a with { Guards = [.. a.Guards.Where(g => !Granted(g))] };
                changed = true;
            }
            activities[a.Id - 1] = a;
        }
        return changed ? Compact(activities, plan.Result, alias) : plan;
    }

    // Slots are topological. A call signature can shrink only in concert with
    // every caller. Until that pass, preserve all parameters.
    private static bool[] Live(Activity[] activities, int result, int[]? aliases, int keep)
    {
        int Resolve(int id) => aliases == null ? id : aliases[id];
        var live = new bool[activities.Length + 1];
        live[Resolve(result)] = true;
        for (int i = activities.Length - 1; i >= 0; i--)
        {
            var a = activities[i];
            if (a.Form == Form.Argument && a.Id <= keep) live[a.Id] = true;
            if (!live[a.Id]) continue;
            foreach (int id in a.Inputs) live[Resolve(id)] = true;
            foreach (int id in a.Guards) live[Resolve(Math.Abs(id))] = true;
        }
        return live;
    }

    private static Plan Compact(Activity[] activities, int result, int[]? aliases = null, bool[]? live = null)
    {
        int Resolve(int id) => aliases == null ? id : aliases[id];
        live ??= Live(activities, result, aliases, int.MaxValue);
        var numbers = new int[live.Length];
        int Number(int id) => numbers[Resolve(id)];
        var emitted = ImmutableArray.CreateBuilder<Activity>();
        foreach (var a in activities)
        {
            if (!live[a.Id]) continue;
            numbers[a.Id] = emitted.Count + 1;
            emitted.Add(a with
            {
                Id = numbers[a.Id],
                Literal = a.Form == Form.Argument ? emitted.Count : a.Literal,
                Inputs = [.. a.Inputs.Select(Number)],
                Guards = [.. a.Guards.Select(g => Math.Sign(g) * Number(Math.Abs(g)))]
            });
        }
        return Plan.Create(emitted.ToImmutable(), Number(result));
    }
}
