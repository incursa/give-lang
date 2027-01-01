// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static PublishedRecord WithCap(PublishedRecord day, int cap) =>
        day with { Fields = new Dictionary<string, object>(day.Fields) { ["maxQuantity"] = cap } };

    private static void RuntimeBudget(string text, ScalarPlan source, ScalarPlan plan,
        Func<string, ScalarPlan> link, byte[] am, byte[] pm, bool named)
    {
        var mixed = Limited(601, am, pm);
        var small = WithCap(mixed, 5);
        SpendingObserver(plan, small, 110, [6, 6]);
        Check((int)ScalarRunner.RunChecked(source, small) == 110, "editable runtime cap");
        string label = named ? "named" : "Fare";

        // Change only the request, using the same deserialized graph. The
        // uniform inputs make stale admission observable in the result.
        foreach (bool uniform in new[] { false, true })
        {
            var day = uniform ? Limited(601, [6, 6, 6, 6, 6, 6], [6, 6, 6, 6, 6, 6]) : mixed;
            int answer = uniform ? 0 : 110;
            int prices = uniform ? 0 : 2;
            string trip = uniform ? "sixes" : "mixed";
            void Split(int first)
            {
                var seen = Gated($"runtime {label} {trip}, cap 5, budget 601", plan, WithCap(day, 5), 2, answer,
                    rates: false, first: first, meet: uniform ? 1 : 3);
                Check(seen.DeltaBound == new DeltaLimit(1800, 3) &&
                    (uniform || Rates(plan, seen.Lanes[first]).Runs == 1), "runtime bound and first division");
                Charges(plan, seen, [6, 6], [prices, prices], [prices, prices]);
                var rates = PairRates(plan, seen);
                Console.WriteLine($"    prices {2 * prices}, divisions {rates.Runs}, hits {rates.Hits}");
            }
            Split(0);
            var probe = OrderedFilter(plan, WithCap(day, 6), uniform ? 600 : 110);
            int Count(string op) => probe.Lanes[0].ByCaller.Sum(pair =>
                pair.Value.Executions[Step(plan, pair.Key).Steps.Single(s => s.Activity.Name == op).Activity.Id]);
            Check(Count("Mul") == (uniform ? 11 : 4) && Count("Add") == (uniform ? 10 : 4) &&
                PairRates(plan, probe).Runs == 1, "changed cutoff price attempts");
            Console.WriteLine($"  runtime {label} {trip}, cap 6, budget 601, ordered, " +
                $"{Count("Mul")} prices, {Count("Add")} accepted -> {(uniform ? 600 : 110)}");
            Split(1);
        }
        foreach (int first in new[] { 0, 1 })
        {
            var six = WithCap(Limited(721, [6, 6, 6, 6, 6, 6], [6, 6, 6, 6, 6, 6]), 6);
            var seen = Gated($"runtime {label} sixes, cap 6, budget 721", plan, six, 2, 720, rates: false, first: first);
            Charges(plan, seen, [6, 6], [6, 6], [6, 6]);
            Check(seen.DeltaBound == new DeltaLimit(2160, 3) && Rates(plan, seen.Lanes[first]).Runs == 1,
                "runtime six bound");
        }
        foreach (int meet in new[] { 1, 3 })
        {
            var stop = Gated("runtime canceled", plan, small, 2, 110, rates: false, cancel: true, meet: meet);
            Charges(plan, stop, [meet - 1, meet - 1], [meet / 3, meet / 3]);
        }

        // Missing, mistyped and mutated requests must not inherit the last
        // proof. Reuse the caller's dictionary only between completed calls.
        var fields = new Dictionary<string, object>(mixed.Fields);
        var request = mixed with { Fields = fields };
        foreach (object? value in new object?[] { null, 5L, 5, 6, 5 })
        {
            if (value != null) fields["maxQuantity"] = value;
            var check = new PairEvidence();
            var actual = Outcome(() => ScalarRunner.RunPairChecked(plan, request, 2, check));
            if (value is int cap)
                Check(actual.Equals(110) && check.DeltaBound.HasValue == (cap == 5), "stale field snapshot");
            else
                Check(actual.Equals(InvalidValue) && check.StateEdge == null &&
                    check.Lanes.All(l => l.ByCaller.Count == 0), "invalid threshold reached admission");
        }

        const string test = "quantity > day.maxQuantity";
        // A second, exclusive limit on the same byte. Its false arm
        // implies quantity < stopAt. Both checks precede the lazy rate.
        var capped = link(text.Replace("int maxQuantity;", "int maxQuantity; int stopAt;")
            .Replace(test, test + " || quantity >= day.stopAt"));
        PublishedRecord TwoLimits(int cap, int stopAt, int rides = 3)
        {
            var input = WithCap(Limited(601, am, pm, rides: rides), cap);
            return input with { Fields = new Dictionary<string, object>(input.Fields) { ["stopAt"] = stopAt } };
        }
        foreach (int first in new[] { 0, 1 })
        {
            var both = first == 0 ? TwoLimits(5, 9) : TwoLimits(8, 6);
            var probe = Gated("two fare limits " + label, capped, both, 2, 110, rates: false, first: first, meet: 3);
            Charges(capped, probe, [6, 6], [2, 2]);
            Check(probe.DeltaBound == new DeltaLimit(1800, 3) && PairRates(capped, probe) == (1, 3, 1),
                "combined guards lost rate sharing");
        }
        OrderedFilter(capped, TwoLimits(6, 7), 110);
        var dormant = OrderedFilter(capped, TwoLimits(6, 2, 0), 0);
        Check(PairRates(capped, dormant).Runs == 0, "combined guard demanded unused division");
        OrderedFilter(capped, TwoLimits(6, 3, 0), DivisionByZero);

        var strict = link(text.Replace(test, "day.maxQuantity <= quantity"));
        Charges(strict, Gated("reversed strict", strict, WithCap(mixed, 6), 2, 110,
            rates: false, meet: 3), [6, 6], [2, 2]);
        OrderedFilter(strict, WithCap(mixed, int.MinValue), 0);
        OrderedFilter(link(text.Replace(test, "quantity > day.cost")), small, 500);
        OrderedFilter(link(text.Replace(test, "quantity > day.maxQuantity + 1")), WithCap(mixed, 4), 110);
        OrderedFilter(link(text.Replace(test, "quantity > quantity")), small, 500);
        OrderedFilter(link(text.Replace(test, "quantity <= day.maxQuantity")), small, 390);
        var computed = link(text.Replace(test, "quantity > day.maxQuantity / day.rides"));
        OrderedFilter(computed, WithCap(Limited(601, [255], [255], rides: 0), 5), 0);
        OrderedFilter(computed, WithCap(Limited(601, [1], [255], rides: 0), 5), DivisionByZero, 1);
        const string filter = "if (" + test + ") { continue; }";
        string charge = named ? "var charge = rate * quantity;" : "var charge = Fare(day.cost, day.rides, quantity);";
        var early = link(text.Replace(charge, "").Replace(filter, charge + " if (charge < 0) { break; } " + filter));
        var high = Limited(200_000_000, [254], [1], 10_000_000, 1);
        OrderedFilter(early, WithCap(high, 5), Overflow, 1);
        Charges(plan, Gated("runtime skipped overflow", plan, WithCap(high, 5), 2, 10_000_000,
            rates: false, meet: 1), [1, 1], [0, 1]);
        OrderedFilter(plan, WithCap(high, 254), Overflow, 1);
    }
}
