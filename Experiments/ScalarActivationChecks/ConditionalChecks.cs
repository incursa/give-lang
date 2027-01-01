// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    // A proposed price may be rejected before the state update.
    private static (int Visits, int Charges) Charges(ScalarPlan plan, PairEvidence evidence, int[] visits,
        int[] charges, int[]? additions = null)
    {
        bool named = plan.Body.Steps.Any(s => s.Activity.Name == "Div");
        int executions = 0, sibling = 0, visited = 0, multiplied = 0;
        for (int i = 0; i < 2; i++)
        {
            var lane = evidence.Lanes[i];
            var (site, counts) = lane.ByCaller.Single();
            visited += counts.Visits;
            var step = Step(plan, site);
            foreach (string name in new[] { "Mul", "Add" })
            {
                int id = step.Steps.Single(s => s.Activity.Name == name).Activity.Id;
                if (name == "Mul") multiplied += counts.Executions[id];
                int expected = name == "Add" && additions != null ? additions[i] : charges[i];
                Check(counts.Visits == visits[i] && counts.Executions[id] == expected && counts.Hits[id] == 0,
                    $"loop {i} {name} visits or charges");
            }
            var rate = named ? lane.Parent! : counts;
            int div = (named ? plan.Body : step).Steps.Single(s => s.Activity.Name == "Div").Activity.Id;
            Check(rate.Executions[div] + rate.Hits[div] == charges[i], $"loop {i} demand for rate");
            executions += rate.Executions[div];
            sibling += rate.PairHits[div];
        }
        int consumers = charges.Count(n => n != 0);
        Check(executions == Math.Min(1, consumers) && sibling == Math.Max(0, consumers - 1),
            "unnecessary or missing shared division");
        return (visited, multiplied);
    }

    // Each callback reads only its own lane. Visit is reported before the
    // body, so the counts describe the prefix that has already completed.
    private static void Prefix(ScalarPlan p, LoopMeasurement lane, IterationEvent e)
    {
        if (e.Phase == IterationPhase.Open) return;
        var (site, counts) = lane.ByCaller.Single();
        var step = Step(p, site);
        int settled = e.Phase == IterationPhase.Close ? e.Visits : e.Visits - 1;
        int charges = settled switch { 0 or 1 => 0, 2 => 1, 3 or 4 => 2, _ => -1 };
        int mul = step.Steps.Single(s => s.Activity.Name == "Mul").Activity.Id;
        bool named = p.Body.Steps.Any(s => s.Activity.Name == "Div");
        var rate = named ? lane.Parent! : counts;
        int div = (named ? p.Body : step).Steps.Single(s => s.Activity.Name == "Div").Activity.Id;
        Check(e.Count == 5 && counts.Visits == settled && counts.Executions[mul] == charges &&
            rate.Executions[div] + rate.Hits[div] == charges, $"charge before demand at {e}");
    }

    private static void Conditional(string text, ScalarPlan source, ScalarPlan plan, Func<string, ScalarPlan> link)
    {
        bool named = plan.Body.Steps.Any(s => s.Activity.Name == "Div");
        string label = named ? "named" : "Fare";
        string? parent = named ? "Div" : null;
        byte[] morning = [0, 2, 4, 255, 9], evening = [0, 3, 5, 255, 7];
        var mixed = Input(am: morning, pm: evening);
        foreach (var (p, workers, first) in new[] { (source, 1, 0), (plan, 2, 0), (plan, 2, 1) })
        {
            var seen = Gated("mixed " + label, p, mixed, workers, 140, first: first, parent: parent, meet: 3,
                inspect: (lane, e) => Prefix(p, lane, e));
            var (visits, charges) = Charges(p, seen, [4, 4], [2, 2]);
            Console.WriteLine($"    visited {visits} including both breaks, {charges} charges, {visits - charges} omitted, " +
                $"{morning.Length + evening.Length - visits} unvisited");
        }

        var before = Gated(label + " stop after continue", plan, mixed, 2, 140, rates: false, cancel: true);
        Charges(plan, before, [1, 1], [0, 0]);
        var after = Gated(label + " stop after charge", plan, mixed, 2, 140, cancel: true, parent: parent, meet: 3);
        Charges(plan, after, [2, 2], [1, 1]);

        // Either loop can finish without ever demanding the shared rate.
        var dormant = Gated(label + " both skip", plan, Input(am: [0, 255, 3], pm: [0, 0, 255, 8]), 2, 0, rates: false);
        Charges(plan, dormant, [2, 3], [0, 0]);
        var right = Gated(label + " only evening", plan, Input(am: [0, 255, 3], pm: evening), 2, 80, rates: false);
        Charges(plan, right, [2, 4], [0, 2]);
        var left = Gated(label + " only morning", plan, Input(am: morning, pm: [0, 0]), 2, 60, rates: false);
        Charges(plan, left, [4, 2], [2, 0]);

        var different = link(text.Replace("quantity == 255", "quantity >= 200").Replace("quantity == 0", "quantity < 2"));
        var other = Gated(label + " ranges", different, Input(30, 2, [1, 2, 6, 201, 7], [1, 3, 4, 200, 9]),
            2, 225, first: 1, parent: parent, meet: 3);
        Charges(different, other, [4, 4], [2, 2]);
        // The right loop may fault before the shared division. An identical
        // fault below the break must stay unvisited.
        string term = named ? "rate * quantity" : "Fare(day.cost, day.rides, quantity)";
        var risky = link(text.Replace("late = late + " + term, "late = late + (100 / (quantity - 7) + " + term + ")"));
        Gated("right fault", risky, Input(am: morning, pm: [0, 7]), 2, DivisionByZero, rates: false);
        Gated("unvisited right fault", risky, mixed, 2, 65, rates: false);
        if (named)
        {
            var branch = link(text.Replace("if (quantity == 255) { break; }", "")
                .Replace("if (quantity == 0) { continue; }", "")
                .Replace("early = early + rate * quantity;", "if (quantity > 2) { early = early + rate * quantity; } else { early = early - quantity; }")
                .Replace("late = late + rate * quantity;", "if (quantity > 2) { late = late + rate * quantity; } else { late = late - quantity; }"));
            Gated("add or subtract", branch, Input(), 2, 118, rates: false);
        }
        DormantFaults(plan, named);
        ConditionalMatrix(plan, label);
    }

    private static void DormantFaults(ScalarPlan plan, bool named)
    {
        foreach (bool charge in new[] { false, true })
        {
            var input = Input(30, 0, [0, 255, 2], charge ? [0, 3] : [0, 255, 3]);
            var probe = new PairEvidence();
            var result = Outcome(() => ScalarRunner.RunPairChecked(plan, input, 2, probe));
            var lane = probe.Lanes[0];
            int attempts = named
                ? lane.Parent!.Executions[plan.Body.Steps.Single(s => s.Activity.Name == "Div").Activity.Id]
                : lane.ByCaller.Sum(row => row.Value.Executions[Division(plan, row.Key)]);
            Check(probe.InlineReason != null && lane.ByCaller.Count == 2 && attempts == (charge ? 1 : 0) &&
                result.Equals(charge ? DivisionByZero : (object)0), "faultful rate before a charge");
            Console.WriteLine($"  inline 30/0, evening charge {charge}, divisions {attempts} -> {result}");
        }
    }

    private static void ConditionalMatrix(ScalarPlan plan, string label)
    {
        // Independent checked reference. No access to the saved graph.
        static int Total(byte[] items, int cost, int rides)
        {
            int sum = 0;
            foreach (byte quantity in items)
            {
                if (quantity == 255) break;
                if (quantity == 0) continue;
                sum = checked(sum + cost / rides * quantity);
            }
            return sum;
        }

        int cases = 0;
        byte[][] lists = [[], [255, 9], [0, 0], [0, 2, 255, 9], [254, 254]];
        int limit = int.MaxValue / 510;
        foreach (var (cost, rides) in new[] { (30, 3), (-29, 3), (30, 0), (int.MinValue, -1),
            (limit, 1), (limit + 1, 1), (int.MaxValue, 1) })
        foreach (var am in lists)
        foreach (var pm in lists)
        {
            var input = Input(cost, rides, am, pm);
            object expected = Outcome(() => checked(Total(am, cost, rides) + Total(pm, cost, rides)));
            Check(expected.Equals(Outcome(() => ScalarRunner.RunChecked(plan, input))), label + " reference");
            foreach (int workers in new[] { 1, 2 })
            {
                var evidence = new PairEvidence();
                object actual = Outcome(() => ScalarRunner.RunPairChecked(plan, input, workers, evidence));
                bool admitted = am.Length > 0 && pm.Length > 0 && rides != 0 &&
                    Math.Abs((long)cost) * 255 * am.Length <= int.MaxValue;
                Check(actual.Equals(expected) && (evidence.InlineReason == null) == admitted,
                    $"{label} {cost}/{rides} lengths {am.Length},{pm.Length} got {actual} expected {expected}");
                if (admitted) Accounting(plan, input, evidence);
                else
                {
                    Check(evidence.Lanes[1].ByCaller.Count == 0, label + " second lane opened");
                    int loops = Outcome(() => Total(am, cost, rides)) is int ? 2 : 1;
                    Check(evidence.Lanes[0].ByCaller.Count == loops, label + " started after earlier fault");
                }
                cases++;
            }
        }
        Console.WriteLine($"  {label} {cases} ungated conditional comparisons");
    }
}
