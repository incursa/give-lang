// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void Constraints(ScalarPlan plan, string text, Func<string, ScalarPlan> link,
        byte[] local, byte[] remote)
    {
        Console.WriteLine("Safety and equipment limits, one reopened warehouse plan");
        string original = plan.Write();
        void Shift(int safety, int left, int right, int minutes, int expected, int? first = null) =>
            VerifyPicks(plan, local, remote, left, right, 1, 2, minutes, expected, first, safety);

        // Move through a tie and back. Then change just the loose limit,
        // cross the other limit, and swap which queue has tighter equipment.
        Shift(4, 5, 3, 480, 312, 0);
        Shift(5, 5, 3, 480, 474);
        Shift(4, 5, 3, 480, 312, 1);
        Shift(4, 8, 3, 480, 312);
        Shift(4, 4, 3, 480, 312);
        Shift(4, 3, 3, 480, 168);
        Shift(4, 3, 5, 480, 168, 0);
        Shift(4, 3, 2, 480, 0);
        Shift(5, 4, 3, 480, 312);
        Shift(6, 4, 3, 480, 312, 1);
        Shift(6, 5, 3, 480, 474);
        Shift(6, 4, 3, 480, 312, 0);
        Shift(4, 5, 3, 456, 312);
        Shift(4, 5, 3, 457, 312, 1);
        Shift(5, 5, 3, 520, 488);
        Shift(5, 5, 3, 521, 488, 0);

        var input = Picks(local, remote, 5, 3, 1, 2, 480, 4);
        SpendingObserver(plan, input, 312, [32, 24]);
        foreach (int meet in new[] { 1, 2 })
        {
            var stopped = Gated("constrained cancellation", plan, input, 2, 312, rates: false, cancel: true, meet: meet);
            Check(stopped.Lanes.All(l => l.ByCaller.Single().Value.Visits == meet - 1), "extra visit on stop");
        }
        Shift(4, 5, 3, 480, 312, 1);
        int cases = 0;
        foreach (int safety in new[] { int.MinValue, -1, 0, 3, 4, 5, 6, 255, int.MaxValue })
        foreach (var (left, right) in new[] { (5, 3), (3, 5), (4, 4), (int.MinValue, int.MaxValue), (255, 0) })
        foreach (int minutes in new[] { 0, 30, 456, 457, 480, 520, 521, int.MaxValue - 456, int.MaxValue })
        {
            VerifyPicks(plan, local, remote, left, right, 1, 2, minutes, safety: safety);
            cases += 2;
        }
        Console.WriteLine($"    {cases} safety and equipment comparisons, one and two workers");
        Check(plan.Write() == original, "constrained plan changed");

        ScalarPlan Variant(string rule)
        {
            string variant = text;
            foreach (string cap in new[] { "jobs.maxLocal", "jobs.maxRemote" })
                variant = variant.Replace("count > jobs.safety || count > " + cap, rule.Replace("equipment", cap));
            return link(variant);
        }
        var separate = link(text.Replace(" || count > jobs.max", ") { continue; } if (count > jobs.max"));
        foreach (var other in new[] { separate,
            Variant("equipment < count || jobs.safety < count"),
            Variant("!(count <= jobs.safety && count <= equipment)"),
            Variant("count > jobs.safety || (count > equipment || count == 0)") })
        {
            foreach (int safety in new[] { 4, 5 })
                VerifyPicks(other, local, remote, 5, 3, 1, 2, 480, safety: safety);
        }

        // Acceptance by either limit needs the wider upper bound. Using
        // the smaller bound would wrongly admit 488 minutes of work.
        foreach (string rule in new[] { "count > jobs.safety && count > equipment",
            "!(count <= jobs.safety || count <= equipment)" })
        {
            var either = Variant(rule);
            VerifyPicks(either, local, remote, 5, 3, 1, 2, 480, 474, safety: 4, either: true);
            VerifyPicks(either, local, remote, 5, 3, 1, 2, 569, 488, 1, 4, either: true);
        }

        // Nested alternatives: max(min(safety, equipment), 4) permits
        // every four, even though neither queue permits five here.
        var nested = Variant("(count > jobs.safety || count > equipment) && count > 4");
        var fours = Enumerable.Repeat((byte)4, 56).ToArray();
        var filled = Picks(fours[..32], fours[32..], 5, 3, 1, 2, 480, 3);
        var blocked = OrderedFilter(nested, filled, 477);
        Check(blocked.Candidate?.Total == new DeltaLimit(504, 1), "nested path bound");
        var extra = Picks(fours[..32], fours[32..], 5, 3, 1, 2, 505, 3);
        Gated("nested alternatives", nested, extra, 2, 504, rates: false, first: 1);

        // A skip must dominate the price, and actually constrain this byte.
        VerifyPicks(plan, [255], [1], 255, 3, 2, 10_000_000, 100_000_000, 10_000_002, safety: 4);
        VerifyPicks(plan, [255], [1], 255, 3, 2, 10_000_000, 100_000_000, Overflow, safety: 255);
        var high = Picks([255], [1], 255, 3, 2, 10_000_000, 100_000_000, 4);
        OrderedFilter(Variant("jobs.setup > jobs.safety || count > equipment"), high, Overflow, 1);
        OrderedFilter(Variant("(count > jobs.safety && jobs.setup == 0) || count > equipment"), high, Overflow, 1);
        // The RHS of this test specifically demands the high byte.
        OrderedFilter(Variant("count > jobs.safety && count * jobs.perUnit > 0"), high, Overflow, 1);
        const string price = "var duration = PickMinutes(jobs.setup, jobs.perUnit, count);";
        var early = link(text.Replace(price, "").Replace("if (count > jobs.safety",
            price + " if (duration < 0) { break; } if (count > jobs.safety"));
        OrderedFilter(early, high, Overflow, 1);
        // An unknown, potentially faulting RHS is never evaluated by admission.
        var risky = Variant("count > jobs.safety || count > equipment / (count - 5)");
        OrderedFilter(risky, Picks([5], [5], 5, 3, 1, 2, 480, 4), 0);
        OrderedFilter(risky, Picks([5], [5], 5, 3, 1, 2, 480, 5), DivisionByZero, 1);
    }
}
