// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    // Check every assignment, even ones ruled out by arithmetic. These bounds
    // limit compilation work and emitted control flow, never plan validity.
    private const int SequenceAnalysisBudget = 65_536;
    private const int SequenceGuardBudget = 1_024;

    // Static quantities, not a promise of dynamic work or allocation.
    // JoinSites includes the result/completion join and every possible
    // binary, After or grouped-predecessor join in the live graph.
    internal sealed record AsyncDescription(int LiveSlots, int CallbackSites, int GuardedSlots, int GuardEdges,
        int OrderedEdges, int AfterEdges, int CompletionRoots, int JoinSites, int SharedInputs,
        int ObjectArrayLength, int SlotArrayLength, int LazyCellLimit, ImmutableArray<int> SavedSlots,
        int ProviderFields, int ResumeSites, int? IndependentSlot, int AnalysisBudget, int GuardBudget);

    private static AsyncDescription DescribeAsync(BodyDecision choice, Plan plan, ImmutableArray<int> live)
    {
        bool sequence = choice.Strategy == Body.AsyncSequence;
        bool independent = choice.Strategy == Body.AsyncIndependent;
        var steps = live.Select(id => plan.Steps[id - 1]).ToArray();
        var ops = steps.Select(s => s.Activity).ToArray();
        int callbacks = ops.Count(a => a.Name.StartsWith("host.", StringComparison.Ordinal));
        int joins = (plan.Roots.Length > 1 ? 1 : 0) + ops.Count(a => a.Inputs.Length == 2) +
            ops.Count(a => a.After.Length > 1) + steps.Count(s => !s.Predecessors.IsDefaultOrEmpty);
        int bindings = plan.Steps.Where(s => s.Activity.Name.StartsWith("host.", StringComparison.Ordinal))
            .Select(s => s.Activity.Name).Distinct().Count();
        int parameters = plan.Steps.Count(s => s.Activity.Form == Form.Argument);
        return new(live.Length, callbacks, ops.Count(a => !a.Guards.IsEmpty), ops.Sum(a => a.Guards.Length),
            steps.Sum(s => s.Previous.HasValue ? 1 : s.Predecessors.AsSpan().Length), ops.Sum(a => a.After.Length),
            plan.Roots.Length - 1, joins, ops.SelectMany(a => a.Inputs).GroupBy(i => i).Count(g => g.Count() > 1),
            sequence || independent ? 0 : parameters + bindings,
            sequence || independent ? 0 : plan.Steps.Length + 1,
            sequence || independent ? 0 : live.Length,
            sequence ? SequenceFields(plan, live) : [],
            sequence ? ops.Where(a => a.Effect != Effect.Pure).Select(a => a.Name).Distinct().Count() : 0,
            sequence ? callbacks : 0, choice.IndependentSlot, SequenceAnalysisBudget, SequenceGuardBudget);
    }

    private static BodyDecision ChooseAsync(Plan plan, ImmutableArray<int> live)
    {
        static BodyDecision Frame(string why, int id) => new(Body.AsyncFrame, why, id);
        if (MatchIndependent(plan) != null)
            return new(Body.AsyncIndependent, "independent-int-pair");
        // An unused import is still part of the CLR permission and snapshot ABI.
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (!a.Groups.IsDefault) return Frame("grouped-resource", a.Id);
            if (a.Type != "int") return Frame("async-non-integer", a.Id);
            if (a.Name.StartsWith("host.", StringComparison.Ordinal))
            {
                if (a.Effect == Effect.Pure) return Frame("mixed-pure-callback", a.Id);
            }
            else if (a.Name is not ("Parameter" or "Const" or "Copy" or "Select" or
                "Add" or "Sub" or "Mul" or "Less" or "Div" or "Mod"))
                return Frame("async-operation", a.Id);
        }

        var bits = new int[plan.Steps.Length + 1];
        int combinations = 1, work = 0, guards = 0;
        foreach (int id in live)
        {
            var a = plan.Steps[id - 1].Activity;
            guards += a.Guards.Length;
            if (guards > SequenceGuardBudget) return Frame("async-guard-budget", id);
            work += 1 + a.Guards.Length + a.After.Length + a.Inputs.Length;
            foreach (int g in a.Guards)
                if (!Add(Math.Abs(g))) return Frame("async-analysis-budget", id);
            if (a.Form == Form.Select && !Add(a.Inputs[0])) return Frame("async-analysis-budget", id);
            if (work > SequenceAnalysisBudget / combinations) return Frame("async-analysis-budget", id);
        }

        bool Add(int id)
        {
            if (bits[id] != 0) return true;
            if (combinations >= SequenceAnalysisBudget) return false;
            bits[id] = combinations;
            combinations *= 2;
            return true;
        }

        var needed = new bool[bits.Length];
        var last = new int[bits.Length];
        for (int mask = 0; mask < combinations; mask++)
        {
            bool Enabled(int g) => ((mask & bits[Math.Abs(g)]) != 0) == (g > 0);
            Array.Clear(needed);
            foreach (int root in plan.Roots) needed[root] = true;
            for (int i = live.Length - 1; i >= 0; i--)
            {
                int id = live[i];
                var step = plan.Steps[id - 1];
                var a = step.Activity;
                // Ordering precedes even a failed guard. After is different:
                // it is required only on the active side of that guard.
                if (needed[id] && step.Previous is int prior) needed[prior] = true;
                bool active = true;
                foreach (int g in a.Guards)
                {
                    if (needed[id]) needed[Math.Abs(g)] = true;
                    if (!Enabled(g)) { active = false; break; }
                }
                if (!active) continue;
                if (!needed[id])
                {
                    // Arguments and literals are loaded at use sites. All
                    // other occurrences must have exactly their declared gate.
                    if (a.Form is not (Form.Constant or Form.Argument) || !a.After.IsEmpty)
                        return Frame("conditional-demand", id);
                    continue;
                }
                foreach (int dep in a.After) needed[dep] = true;
                if (a.Form == Form.Select)
                {
                    needed[a.Inputs[0]] = true;
                    needed[a.Inputs[Enabled(a.Inputs[0]) ? 1 : 2]] = true;
                }
                else foreach (int arg in a.Inputs) needed[arg] = true;
            }

            // last[id] names the most recent callback or partial operation
            // that must settle successfully for this slot to settle. By
            // induction it includes the entire earlier chain. An independent
            // branch could be admitted even after a sibling failed. Keep that
            // graph on the joining scheduler, including independent roots.
            int previous = 0;
            foreach (int id in live)
            {
                if (!needed[id]) continue;
                var step = plan.Steps[id - 1];
                var a = step.Activity;
                int before = last[step.Previous ?? 0];
                bool active = true;
                foreach (int g in a.Guards)
                {
                    before = Math.Max(before, last[Math.Abs(g)]);
                    if (!Enabled(g)) { active = false; break; }
                }
                if (active)
                {
                    foreach (int dep in a.After) before = Math.Max(before, last[dep]);
                    if (a.Form == Form.Select)
                    {
                        before = Math.Max(before, last[a.Inputs[0]]);
                        before = Math.Max(before, last[a.Inputs[Enabled(a.Inputs[0]) ? 1 : 2]]);
                    }
                    else foreach (int arg in a.Inputs) before = Math.Max(before, last[arg]);
                    if (a.Effect != Effect.Pure || a.Name is "Div" or "Mod")
                    {
                        if (before != previous)
                            return Frame("independent-admissions", id) with { IndependentSlot = previous };
                        previous = before = id;
                    }
                }
                last[id] = before;
            }
        }
        return new(Body.AsyncSequence, "sequential-int32");
    }
}
