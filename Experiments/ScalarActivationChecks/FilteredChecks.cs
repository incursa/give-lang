// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void FilteredBudget(string text, ScalarPlan source, ScalarPlan plan, Func<string, ScalarPlan> link,
        byte[] am, byte[] pm, bool named)
    {
        string label = named ? "named" : "Fare";
        var mixed = Limited(601, am, pm);
        SpendingObserver(plan, mixed, 110, [6, 6]);
        var trace = ScalarRunner.TraceChecked(plan, mixed);
        string[] Values(string op) => trace.Events.Where(e => e is { Phase: "value" } && e.Operation == op)
            .Select(e => e.Value).ToArray();
        var totals = Values("Add");
        Check(!trace.Truncated && trace.Failure == null && Values("Mul") is ["30", "30", "20", "30"] &&
            totals is ["30", "60", "80", "110"], "filtered spending order");
        int morning = int.Parse(totals[1], System.Globalization.CultureInfo.InvariantCulture);
        int evening = int.Parse(totals[3], System.Globalization.CultureInfo.InvariantCulture) - morning;

        foreach (var (limit, workers) in new[] { (600, 2), (601, 1) })
        {
            var probe = new PairEvidence();
            int answer = (int)ScalarRunner.RunPairChecked(plan, Limited(limit, am, pm), workers, probe);
            Check(answer == 110 && probe.InlineReason != null && probe.DeltaBound == null &&
                probe.Lanes[1].ByCaller.Count == 0 && PairRates(plan, probe) == (1, 3, named ? 0 : 1),
                "filtered ordered control");
            Console.WriteLine($"  filtered {label}, budget {limit}, ceiling {workers}, ordered -> {answer}");
        }

        foreach (int first in new[] { 0, 1 })
        {
            var p = first == 0 ? source : plan;
            var seen = Gated($"filtered {label}, budget 601", p, mixed, 2, 110, first: first, meet: 3,
                rates: false, inspect: (lane, e) =>
                {
                    if (e.Phase == IterationPhase.Visit && e.Visits <= 2)
                        Check(Rates(p, lane) == (0, 0, 0), "rate before demand");
                });
            var rates = PairRates(p, seen);
            var bound = seen.DeltaBound ?? throw new InvalidOperationException("missing filter bound");
            Check(bound == new DeltaLimit(1800, 3) && seen.StateEdge != null &&
                rates == (1, 3, 1) && Rates(p, seen.Lanes[first]).Runs == 1, "filtered sharing");
            var (visits, prices) = Charges(p, seen, [6, 6], [2, 2], [2, 2]);
            Console.WriteLine($"    bound {bound.Numerator} / {bound.Denominator}, morning {morning}, evening {evening}, " +
                $"{visits} visits, {prices} prices, one division by loop {first}, " +
                $"{rates.Cross} sibling hit, {rates.Hits - rates.Cross} local hits");
        }
        foreach (int meet in new[] { 1, 3 })
        {
            var stop = Gated("filtered canceled", plan, mixed, 2, 110, rates: false, cancel: true, meet: meet);
            Charges(plan, stop, [meet - 1, meet - 1], [meet / 3, meet / 3]);
        }
        var skipped = Gated("filtered skipped", plan, Limited(601, [6, 0, 255, 2], [254, 9, 7]), 2, 0,
            rates: false, meet: 1);
        Charges(plan, skipped, [3, 3], [0, 0]);
        var signed = Gated("filtered signed", plan, Limited(601, am, pm, 30, -3), 2, -110,
            rates: false, first: 1, meet: 3);
        Charges(plan, signed, [6, 6], [2, 2]);

        // One unfiltered high item could overflow on multiplication. Its
        // guard excludes it, while the second cursor still needs a price.
        var high = Limited(200_000_000, [254], [1], 10_000_000, 1);
        Charges(plan, Gated("filtered large term", plan, high, 2, 10_000_000,
            rates: false, meet: 1), [1, 1], [0, 1]);
        FilterVariants(text, link, am, pm, named, high);
    }

    private static PairEvidence OrderedFilter(ScalarPlan p, PublishedRecord input, object expected, int opened = 2)
    {
        var probe = new PairEvidence();
        var result = Outcome(() => ScalarRunner.RunPairChecked(p, input, 2, probe));
        Check(Outcome(() => ScalarRunner.RunChecked(p, input)).Equals(expected) && result.Equals(expected) &&
            probe.InlineReason != null && probe.DeltaBound == null && probe.Lanes[0].ByCaller.Count == opened &&
            probe.Lanes[1].ByCaller.Count == 0, $"filter expected ordered {expected}, got {result} {probe.DeltaBound}");
        return probe;
    }

    private static void FilterVariants(string text, Func<string, ScalarPlan> link, byte[] am, byte[] pm,
        bool named, PublishedRecord high)
    {
        const string test = "quantity > 5";
        const string filter = "if (" + test + ") { continue; }";
        int start = text.IndexOf("foreach (var quantity in day.evening)", StringComparison.Ordinal);
        string morning = text[..start], evening = text[start..];

        void Ordered(string variant, PublishedRecord input, object expected, int opened = 2) =>
            OrderedFilter(link(variant), input, expected, opened);

        // Test each independently established ceiling right at the cut.
        void Boundary(string variant, int left, int right, int total)
        {
            int bound = 10 * (am.Length * left + pm.Length * right);
            Ordered(variant, Limited(bound, am, pm), total);
            var p = link(variant);
            var probe = new PairEvidence();
            var input = Limited(bound + 1, am, pm);
            Check((int)ScalarRunner.RunChecked(p, input) == total &&
                (int)ScalarRunner.RunPairChecked(p, input, 2, probe) == total &&
                probe.DeltaBound == new DeltaLimit(3 * bound, 3), $"filter cut {left}/{right}");
        }

        Boundary(text.Replace(test, "quantity > 2"), 2, 2, 20);
        Boundary(text.Replace(test, "quantity >= 6"), 5, 5, 110);
        Boundary(text.Replace(test, "5 < quantity"), 5, 5, 110);
        Boundary(morning + evening.Replace(test, "quantity > 7"), 5, 7, 180);
        Boundary(morning.Replace(filter, "") + evening, 255, 5, 260);
        Boundary(morning + evening.Replace(filter, ""), 5, 255, 350);

        // Each side would separately spend 400, but only the first fits.
        var competing = Limited(601, [40], [40]);
        Ordered(text.Replace(test, "quantity <= 5"), competing, 400);
        Ordered(text.Replace(test, "day.rides > 5"), competing, 400);
        Ordered(text.Replace(filter, "if (quantity > 5) { if (quantity == 6) { continue; } }"), competing, 400);
        Ordered(text.Replace(test, "quantity > 7"), Limited(601, am, pm), 250);

        // A price used by a condition before the filter keeps its full
        // range. A later continue cannot undo that earlier overflow.
        string charge = named ? "var charge = rate * quantity;" : "var charge = Fare(day.cost, day.rides, quantity);";
        string early = text.Replace(charge, "").Replace(filter, charge + " if (charge < 0) { break; } " + filter);
        Ordered(early, Limited(601, am, pm), 110);
        Ordered(early, high, Overflow, 1);
        // The opposite arm of the very same test can see a large byte.
        Ordered(text.Replace(filter, "if (quantity > 5) { if (quantity * day.cost < 0) { break; } continue; }"),
            high, Overflow, 1);
    }
}
