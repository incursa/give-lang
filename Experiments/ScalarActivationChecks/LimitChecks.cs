// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static PublishedRecord Limited(int limit, byte[] am, byte[] pm, int cost = 30, int rides = 3)
    {
        var day = Input(cost, rides, am, pm);
        return day with { Fields = new Dictionary<string, object>(day.Fields) { ["spendingLimit"] = limit } };
    }

    private static void Spending(ScalarPlan source, ScalarPlan plan)
    {
        bool named = plan.Body.Steps.Any(s => s.Activity.Name == "Div");
        string label = named ? "named" : "Fare";
        string? parent = named ? "Div" : null;
        byte[] am = [0, 3, 0, 3, 8, 7], pm = [0, 2, 3, 9, 8, 7];
        var mixed = Limited(50, am, pm);
        int morning = (int)ScalarRunner.RunChecked(plan, Limited(50, am, []));
        int evening = (int)ScalarRunner.RunChecked(plan, Limited(50, [], pm));
        Check(morning == 60 && evening == 50, "crossing charge and exact stop");
        foreach (var (p, workers, first) in new[] { (source, 1, 0), (plan, 2, 0), (plan, 2, 1) })
        {
            // In the two-worker run the morning loop waits on visit three
            // until evening closes. Its crossing charge is still to come.
            var seen = Gated("limited " + label, p, mixed, workers, 110, first: first, parent: parent, meet: 3,
                inspect: (lane, e) => SpendingPrefix(p, lane, e));
            var (visits, charges) = Charges(p, seen, [5, 4], [2, 2]);
            Console.WriteLine($"    limit 50, morning {morning}, evening {evening}, {visits} visits, {charges} charges, " +
                $"{visits - charges} omitted, {am.Length + pm.Length - visits} unvisited");
        }

        var initial = Gated("initial stop", plan, Limited(0, am, pm), 2, 0, rates: false, meet: 1);
        Charges(plan, initial, [1, 1], [0, 0]);
        var marker = Gated("marker then limit", plan, Limited(50, [255, 8], pm), 2, 50, rates: false, meet: 1);
        Charges(plan, marker, [1, 4], [0, 2]);
        var before = Gated("limited stop before charge", plan, mixed, 2, 110, rates: false, cancel: true);
        Charges(plan, before, [1, 1], [0, 0]);
        var after = Gated("limited stop after charge", plan, mixed, 2, 110, cancel: true, parent: parent, meet: 3);
        Charges(plan, after, [2, 2], [1, 1]);
        var fresh = Gated("limited fresh", plan, Limited(30, am, pm, rides: 2), 2, 75, rates: false);
        Charges(plan, fresh, [3, 3], [1, 1]);
        // The left loop is total even at 255. With the same right input,
        // the final addition is either unvisited or a required failure.
        PublishedRecord HighRate(int limit) => Limited(limit, [1], [254, 1, 20], 8_000_000, 1);
        var tail = Gated("unvisited overflow", plan, HighRate(1), 2, 2_040_000_000, rates: false, meet: 1);
        Charges(plan, tail, [1, 2], [1, 1]);
        var crossing = Gated("required crossing overflow", plan, HighRate(int.MaxValue), 2, Overflow, rates: false, meet: 1);
        Charges(plan, crossing, [1, 3], [1, 3]);
        SpendingObserver(plan, mixed, 110, [5, 4]);
        SpendingMatrix(plan, label);
    }

    // Inspect only the calling lane. Each visit event precedes the step.
    // The final visit compares the subtotal and leaves even the marker
    // predicate untouched, so the comparison count exceeds it by one.
    private static void SpendingPrefix(ScalarPlan plan, LoopMeasurement lane, IterationEvent e)
    {
        if (e.Phase == IterationPhase.Open) return;
        var (site, counts) = lane.ByCaller.Single();
        var step = Step(plan, site);
        bool morning = site == plan.Body.Steps[plan.Body.Result - 1].Activity.Inputs[0];
        ReadOnlySpan<int> charges = morning ? [0, 0, 1, 1, 2, 2] : [0, 0, 1, 2, 2];
        int done = e.Phase == IterationPhase.Close ? e.Visits : e.Visits - 1;
        int comparison = step.Steps.Single(s => s.Activity.Name == "AtLeast").Activity.Id;
        int marker = step.Steps.First(s => s.Activity.Name == "Same").Activity.Id;
        int mul = step.Steps.Single(s => s.Activity.Name == "Mul").Activity.Id;
        Check(done < charges.Length && counts.Visits == done && !counts.Eligible(comparison) &&
            counts.Executions[comparison] == done && counts.Executions[marker] == Math.Min(done, charges.Length - 2) &&
            counts.Executions[mul] == charges[done], $"subtotal prefix {site} {e}");
    }

    private static void SpendingObserver(ScalarPlan plan, PublishedRecord input, int result, int[] visits, int workers = 2)
    {
        var expected = new List<IterationEvent>();
        var actual = new List<IterationEvent>();
        var probe = new PairEvidence();
        Check((int)ScalarRunner.RunChecked(plan, input, default, new(observe: expected.Add)) == result &&
            (int)ScalarRunner.RunPairChecked(plan, input, workers, probe, options: new(observe: actual.Add)) == result &&
            probe.InlineReason != null && actual.SequenceEqual(expected) &&
            actual.Where(e => e.Phase == IterationPhase.Close).Select(e => e.Visits).SequenceEqual(visits),
            "ordered subtotal observation");
        int quota = visits.Sum() - 1;
        actual.Clear();
        probe = new PairEvidence();
        try
        {
            ScalarRunner.RunPairChecked(plan, input, workers, probe, options: new(quota, actual.Add));
            throw new Exception("stopping visit escaped quota");
        }
        catch (IterationLimitException e) when (e.Limit == quota) { }
        Check(probe.InlineReason != null && actual.Count(e => e.Phase == IterationPhase.Close) == visits.Length &&
            actual.Count(e => e.Phase == IterationPhase.Visit) == quota, "limited quota cleanup");
    }

    private static void NoDivision(Plan body, PrimitiveCounts counts)
    {
        foreach (var row in body.Steps)
            if (row.Activity is { Name: "Div", Id: var id })
                Check(counts.Executions[id] == 0 && counts.Hits[id] == 0, "rate demanded at initial stop");
    }

    private static void SpendingMatrix(ScalarPlan plan, string label)
    {
        // Separate sequential oracle, including visits up to a failing
        // operation. Compare outcomes and demand without a rendezvous.
        int cases = 0;
        (byte[] Am, byte[] Pm)[] inputs =
        [
            ([], [3]), ([0, 255, 9], []), ([0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]),
            ([1, 254, 9], [0, 0]), ([1, 1, 1], [1, 254]), ([255, 1], [0, 2, 255, 3])
        ];
        foreach (var (am, pm) in inputs)
        foreach (int limit in new[] { -1, 0, 30, 50, 51, int.MaxValue })
        foreach (var (cost, rides) in new[] { (30, 3), (-29, 3), (30, 0), (int.MinValue, -1),
            (10_000_000, 1), (1_100_000_000, 1) })
        {
            var visits = new List<int>();
            int Shift(byte[] items)
            {
                visits.Add(0);
                int subtotal = 0;
                foreach (byte q in items)
                {
                    visits[^1]++;
                    if (subtotal >= limit || q == 255) break;
                    if (q != 0) subtotal = checked(subtotal + cost / rides * q);
                }
                return subtotal;
            }
            object expected = Outcome(() => checked(Shift(am) + Shift(pm)));
            var input = Limited(limit, am, pm, cost, rides);
            Check(expected.Equals(Outcome(() => ScalarRunner.RunChecked(plan, input))), label + " spending reference");
            foreach (int workers in new[] { 1, 2 })
            {
                var probe = new PairEvidence();
                object actual = Outcome(() => ScalarRunner.RunPairChecked(plan, input, workers, probe));
                bool eligible = am.Length > 0 && pm.Length > 0 && rides != 0 &&
                    Math.Abs((long)cost) * 255 * am.Length <= int.MaxValue;
                var opened = probe.Lanes.SelectMany(l => l.ByCaller).OrderBy(p => p.Key).Select(p => p.Value.Visits);
                Check(actual.Equals(expected) && (probe.InlineReason == null) == eligible && opened.SequenceEqual(visits),
                    $"{label} limit {limit}, {cost}/{rides}, {workers} workers, {actual} vs {expected}");
                if (eligible) Accounting(plan, input, probe);
                if (limit <= 0)
                {
                    foreach (var lane in probe.Lanes)
                    {
                        NoDivision(plan.Body, lane.Parent!);
                        foreach (var (site, counts) in lane.ByCaller)
                            NoDivision(Step(plan, site), counts);
                    }
                }
                cases++;
            }
        }
        Console.WriteLine($"  {label} {cases} ungated spending comparisons");
    }
}
