// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public static partial class ScalarRunner
{
    // A demand prefix starts at an expression and ends at the first
    // unknown decision, potential fault, or request for the candidate.
    // Safe means total with unknown truth. State and Ceiling identify
    // the two operands of the already proved first-visit comparison.
    private enum Prefix : byte { Unknown, Safe, Zero, Nonzero, State, Ceiling, Required }

    // Find the unique reduction in the consumer's dependency graph, then
    // prove the first visit needs it. Other reductions may be declared
    // on either side. Their lexical positions do not establish demand.
    private static bool RequiredReduction(Plan root, PairSite consumer, int exhaustion,
        int ceiling, object[] fields, int sibling, out int required, out bool independent)
    {
        required = 0;
        independent = false;
        Activity Get(int id) => root.Steps[id - 1].Activity;
        bool Available(Activity a) => a.Guards.IsEmpty || a.Guards.AsSpan().SequenceEqual([-exhaustion]);
        var call = consumer.Call;

        // Only direct inputs, constants and their forwarding copies may
        // enter the private frame. Its only assumption is the zero guard.
        Span<int> inputs = stackalloc int[call.Id];
        inputs.Clear();
        for (int i = 1; i < call.Id; i++)
        {
            var a = Get(i);
            if (!Available(a)) continue;
            if (Projection(a) || a.Form == Form.Constant) inputs[i] = i;
            else if (a.Name == "Copy") inputs[i] = inputs[a.Inputs[0]];
        }
        bool Nonempty(int source) => source > 0 && Projection(Get(source)) &&
            ((byte[])Project(Get(source), fields)).Length > 0;
        if (!Nonempty(inputs[call.Inputs[0]])) return false;

        // Trace captures through data and control edges. Stop at the
        // producer, whose value is already a required input, and the
        // discharged exhaustion guard. Never treat two possible inputs
        // as one mandatory reduction.
        int producer = call.Inputs[1];
        Span<bool> needed = stackalloc bool[call.Id];
        needed.Clear();
        foreach (int id in call.Inputs) needed[id] = true;
        for (int i = call.Id - 1; i > producer; i--)
        {
            if (!needed[i] || i == exhaustion) continue;
            var a = Get(i);
            foreach (int id in a.Inputs) needed[id] = true;
            foreach (int guard in a.Guards) needed[Math.Abs(guard)] = true;
        }

        Span<Prefix> parent = stackalloc Prefix[call.Id];
        parent.Clear();
        for (int i = 1; i < call.Id; i++)
        {
            var a = Get(i);
            if (i == producer) parent[i] = Prefix.State;
            else if (i == exhaustion) parent[i] = Prefix.Zero;
            else if (Projection(a) && Plain(a)) parent[i] = i == ceiling ? Prefix.Ceiling : Prefix.Safe;
            else if (a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal))
            {
                if (i <= producer) return false;
                bool isolated = Available(a) && Nonempty(inputs[a.Inputs[0]]);
                foreach (int input in a.Inputs) isolated &= inputs[input] != 0;
                if (!needed[i])
                {
                    if (i == sibling && isolated) independent = true;
                    continue;
                }
                if (!isolated || required != 0) return false;
                required = i;
                parent[i] = Prefix.Required;
            }
            else parent[i] = DemandPrefix(a, parent);
        }

        // Captures are lazy. Nonempty input establishes one visit, but a
        // continue, break or fault can still avoid a capture on that visit.
        var step = consumer.Step;
        Span<Prefix> visit = stackalloc Prefix[step.Steps.Length + 1];
        visit.Clear();
        foreach (var row in step.Steps)
        {
            var a = row.Activity;
            visit[a.Id] = a.Form == Form.Argument && Plain(a) ? a.Id switch
            {
                1 => Prefix.State,
                2 => Prefix.Safe, // unknown byte, never peek at the input
                _ => parent[call.Inputs[a.Id - 1]]
            } : DemandPrefix(a, visit);
        }
        return required != 0 && visit[step.Result] == Prefix.Required;
    }

    private static Prefix DemandPrefix(Activity a, ReadOnlySpan<Prefix> known)
    {
        foreach (int g in a.Guards)
        {
            var test = known[Math.Abs(g)];
            if (test == Prefix.Required) return test;
            if (test != (g > 0 ? Prefix.Nonzero : Prefix.Zero)) return Prefix.Unknown;
        }
        if (a.Form == Form.Constant)
            return a.Type == "int" ? (a.Literal == 0 ? Prefix.Zero : Prefix.Nonzero) : Prefix.Safe;
        // Require a strict, fault-propagating path even through the first
        // operand. A recovery boundary could handle a failing reduction.
        bool comparison = a.Name is "Same" or "Different" or "Less" or "Greater" or "AtMost" or "AtLeast";
        if (!comparison && !Arithmetic(a) && a.Form != Form.Select &&
            a.Name is not ("Copy" or "Truth" or "Flag" or "Not" or "IterationResult")) return Prefix.Unknown;
        var ids = a.Inputs;
        var x = known[ids[0]];
        if (x is Prefix.Unknown or Prefix.Required || a.Name == "Copy") return x;
        if (a.Form == Form.Select)
            return x switch
            {
                Prefix.Nonzero => known[ids[1]],
                Prefix.Zero => known[ids[2]],
                _ => Prefix.Unknown
            };
        if (a.Name is "Truth" or "Flag" or "Not")
            return x switch
            {
                Prefix.Nonzero => a.Name == "Not" ? Prefix.Zero : Prefix.Nonzero,
                Prefix.Zero => a.Name == "Not" ? Prefix.Nonzero : Prefix.Zero,
                _ => Prefix.Safe
            };
        // Even a pure arithmetic result might fail before the next demand.
        var y = known[ids[1]];
        if (y is Prefix.Unknown or Prefix.Required) return y;
        if (x == Prefix.State && y == Prefix.Ceiling && a.Name == "AtLeast") return Prefix.Zero;
        return comparison ? Prefix.Safe : Prefix.Unknown;
    }
}
