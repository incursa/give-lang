// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void Budget(ScalarPlan source, ScalarPlan plan)
    {
        bool named = plan.Body.Steps.Any(s => s.Activity.Name == "Div");
        string label = named ? "named" : "Fare";
        string? parent = named ? "Div" : null;
        byte[] am = [0, 3, 0, 3, 8, 7], pm = [0, 2, 3, 9, 8, 7];
        var mixed = Limited(50, am, pm);
        int morning = (int)ScalarRunner.RunChecked(plan, Limited(50, am, []));
        int evening = (int)ScalarRunner.RunChecked(plan, Limited(50, [], pm));
        Check(morning == 30 && evening == 50, "budget rejection and exact fit");
        foreach (var (p, workers, first) in new[] { (source, 1, 0), (plan, 2, 0), (plan, 2, 1) })
        {
            var seen = Gated("budget " + label, p, mixed, workers, 80, first: first, parent: parent, meet: 3,
                inspect: (lane, e) => BudgetPrefix(p, lane, e));
            var (visits, prices) = Charges(p, seen, [4, 4], [2, 2], [1, 2]);
            int accepted = seen.Lanes.Sum(l =>
            {
                var (site, counts) = l.ByCaller.Single();
                return counts.Executions[Step(p, site).Steps.Single(s => s.Activity.Name == "Add").Activity.Id];
            });
            Console.WriteLine($"    budget 50, morning {morning}, evening {evening}, {visits} visits, {prices} priced, " +
                $"{accepted} accepted, {prices - accepted} rejected, {visits - prices} unpriced, " +
                $"{am.Length + pm.Length - visits} unvisited");
        }

        var initial = Gated("budget zero", plan, Limited(0, am, pm), 2, 0, rates: false, meet: 1);
        Charges(plan, initial, [1, 1], [0, 0]);
        var before = Gated("budget cancel before price", plan, mixed, 2, 80, rates: false, cancel: true);
        Charges(plan, before, [1, 1], [0, 0]);
        var after = Gated("budget cancel after price", plan, mixed, 2, 80, cancel: true, parent: parent, meet: 3);
        Charges(plan, after, [2, 2], [1, 1]);
        var cheaper = Gated("reject before cheaper trip", plan, Limited(50, [2, 4, 1], [255, 2]), 2, 20,
            rates: false, meet: 1);
        Charges(plan, cheaper, [2, 1], [2, 0], [1, 0]);

        // The third evening price fits Int32 but adding it would overflow.
        var high = Limited(2_100_000_000, [1], [254, 1, 20, 1], 8_000_000, 1);
        var rejected = Gated("avoid overflowing sum", plan, high, 2, 2_048_000_000, rates: false, meet: 1);
        Charges(plan, rejected, [1, 3], [1, 3], [1, 2]);
        var negative = Gated("right remainder overflow", plan, Limited(int.MaxValue, [0], [1, 1], -1, 1),
            2, Overflow, rates: false, meet: 1);
        Charges(plan, negative, [1, 2], [0, 2], [0, 1]);
        SpendingObserver(plan, mixed, 80, [4, 4]);
        BudgetMatrix(plan, label);
    }

    // Every observation is local to its cursor. The second morning
    // proposal is priced but rejected. Evening has already closed at
    // exact fit before the morning cursor resumes in the two-worker run.
    private static void BudgetPrefix(ScalarPlan plan, LoopMeasurement lane, IterationEvent e)
    {
        if (e.Phase == IterationPhase.Open) return;
        var (site, counts) = lane.ByCaller.Single();
        bool morning = site == plan.Body.Steps[plan.Body.Result - 1].Activity.Inputs[0];
        int done = e.Phase == IterationPhase.Close ? e.Visits : e.Visits - 1;
        ReadOnlySpan<int> proposed = morning ? [0, 0, 1, 1, 2] : [0, 0, 1, 2, 2];
        var step = Step(plan, site);
        void Attempts(string op, int n)
        {
            int slot = step.Steps.Single(s => s.Activity.Name == op).Activity.Id;
            Check(counts.Executions[slot] == n && counts.Hits[slot] == 0 &&
                !counts.Eligible(slot), $"budget {site} {op} at {e}");
        }
        Check(done < proposed.Length && counts.Visits == done, "budget visit after stop");
        Attempts("AtLeast", done);
        Attempts("Mul", proposed[done]);
        Attempts("Sub", proposed[done]);
        Attempts("Greater", proposed[done]);
        Attempts("Add", morning ? Math.Min(1, proposed[done]) : proposed[done]);
    }

    private sealed class BudgetWork
    {
        public bool Opened;
        public int Visits, Demands, Prices, Differences, Additions;

        // Independent checked oracle. Count attempts even when they fault.
        public int Sum(byte[] items, int cost, int rides, int limit, int sum = 0, int maxItem = byte.MaxValue)
        {
            Opened = true;
            foreach (byte item in items)
            {
                Visits++;
                if (sum >= limit || item == 255) break;
                if (item > maxItem || item == 0) continue;
                Demands++;
                int rate = checked(cost / rides);
                Prices++;
                int price = checked(rate * item);
                Differences++;
                if (price > checked(limit - sum)) break;
                Additions++;
                sum = checked(sum + price);
            }
            return sum;
        }
    }

    private static void BudgetMatrix(ScalarPlan plan, string label)
    {
        int cases = 0;
        (byte[] Am, byte[] Pm)[] inputs =
        [
            ([], []), ([0, 255, 8], []), ([], [2, 4, 1]), ([0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]),
            ([1, 1], [3, 255, 2]), ([1, 254, 1], [254]), ([1], [254, 1, 20, 1])
        ];
        var join = plan.Body.Steps[plan.Body.Result - 1].Activity;
        foreach (var (am, pm) in inputs)
        foreach (int limit in new[] { -1, 0, 30, 50, 10_000_001, int.MaxValue - 255, int.MaxValue - 254, int.MaxValue })
        foreach (var (cost, rides) in new[] { (30, 3), (30, 0), (-1, 1), (int.MinValue, -1),
            (10_000_000, 1), (8_000_000, 1), (int.MaxValue, 1) })
        {
            var input = Limited(limit, am, pm, cost, rides);
            BudgetWork[] work = [new(), new()];
            object expected = Outcome(() => checked(work[0].Sum(am, cost, rides, limit) +
                work[1].Sum(pm, cost, rides, limit)));
            Check(expected.Equals(Outcome(() => ScalarRunner.RunChecked(plan, input))), label + " ordinary budget");
            foreach (int workers in new[] { 1, 2 })
            {
                var evidence = new PairEvidence();
                object result = Outcome(() => ScalarRunner.RunPairChecked(plan, input, workers, evidence));
                long delta = Math.Abs((long)cost) * byte.MaxValue;
                bool admitted = am.Length > 0 && pm.Length > 0 && rides != 0 &&
                    delta * am.Length <= int.MaxValue &&
                    Math.Abs((long)limit) + (am.Length - 1) * delta <= int.MaxValue;
                string context = $"{label} {workers} workers, {cost}/{rides}, budget {limit}, {am.Length}/{pm.Length} items";
                Check(expected.Equals(result) && admitted == (evidence.InlineReason == null), context);
                if (admitted) Accounting(plan, input, evidence);
                for (int i = 0; i < 2; i++)
                {
                    var w = work[i];
                    var lane = evidence.Lanes[admitted ? i : 0];
                    bool opened = lane.ByCaller.TryGetValue(join.Inputs[i], out var counts);
                    Check(opened == w.Opened, context + " cursor admission");
                    if (counts == null) continue;
                    var step = Step(plan, join.Inputs[i]);
                    int Attempts(string op) => counts.Executions[step.Steps.Single(s => s.Activity.Name == op).Activity.Id];
                    Check(counts.Visits == w.Visits && Attempts("Mul") == w.Prices &&
                        Attempts("Sub") == w.Differences && Attempts("Add") == w.Additions, context + " demand");
                    foreach (var row in step.Steps)
                        if (row.Activity is { Name: "Div", Id: var id })
                            Check(counts.Executions[id] + counts.Hits[id] == w.Demands, context + " step division");
                }
                foreach (var row in plan.Body.Steps)
                    if (row.Activity is { Name: "Div", Id: var id })
                        Check(evidence.Lanes.Sum(l => l.Parent!.Executions[id] + l.Parent.Hits[id]) ==
                            work.Sum(w => w.Demands), context + " parent division");
                cases++;
            }
        }
        Console.WriteLine($"  {label} {cases} ungated budget comparisons");
    }
}
