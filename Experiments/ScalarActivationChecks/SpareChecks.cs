// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void SpareChecks(string text, Func<string, ScalarPlan> link, byte[] local, byte[] remote)
    {
        Console.WriteLine("Conditional repairs: only when picking leaves time");
        using var three = CpuExecution.Limit(3);
        var plan = link(text);
        string wire = plan.Write();
        var reversed = link(SwapMiddle(text));
        Check(wire != reversed.Write(), "missing conditional order variant");
        PublishedRecord Day(int minutes) => Worklist(local, remote, minutes);
        var spare = Day(505);
        foreach (bool swap in new[] { false, true })
        {
            var p = swap ? reversed : plan;
            foreach (int leader in new[] { 0, 1 })
            {
                ThreeGate(p, swap, spare, leader, expectedValue: 326, remoteVisits: 24);
                WorkshopGate(p, swap, spare, leader, false, expected: 326, remoteVisits: 24, bound: 360);
                // The entry proof fails at 480. Only after local actually
                // costs 144 can the two remaining loops start together.
                WorkshopGate(p, swap, Day(480), leader, false, workers: 3, expected: 326, remoteVisits: 24, bound: 360);
            }
            SpendingObserver(p, spare, 326, [32, 3, 24, 3], 3);
            SpendingObserver(p, Day(291), 291, [32, 3, 22], 3);
        }
        ThreeGate(plan, false, spare, 0, StopAt.All, 326);
        ThreeGate(plan, false, spare, 1, StopAt.Remote, 326);
        WorkshopGate(plan, false, Day(480), 0, true, workers: 3, expected: 326, remoteVisits: 24, bound: 360);
        // Equal input lengths. At entry the cutoff could overflow even
        // though picking would leave room. Only a settled tally can help.
        const int near = int.MinValue + 764;
        var late = Worklist(local, remote, 505, equipment: near);
        var decision = VerifyWorkshop(plan, late, 158, true, true, workers: 3);
        Check(!decision.EarlyEligible && decision.EntryBound == null && decision.TallyBound == 765,
            "early cutoff proof read the delays");
        WorkshopGate(plan, false, late, 0, false, workers: 3, expected: 158, remoteVisits: 24, bound: 360);
        VerifyWorkshop(plan, Worklist(local, remote, 505, delays: [255,255,255], equipment: near),
            Overflow, true, false, 3, 3);

        // All fours attain the upper bound. One remaining minute allows
        // the entire repair report, even though it costs fourteen.
        var fullLocal = Enumerable.Repeat((byte)4, 32).ToArray();
        var fullRemote = Enumerable.Repeat((byte)4, 24).ToArray();
        PublishedRecord Full(int minutes) => Worklist(fullLocal, fullRemote, minutes, equipment: 6);
        foreach (var (day, label, expected, loops, fork, early, overlap) in new[]
        {
            (spare, "505", 326, 4, true, true, true),
            (Day(504), "504", 326, 4, true, false, true),
            (Day(480), "480", 326, 4, true, false, true),
            (Day(360), "360", 326, 4, true, false, false),
            (Day(289), "289", 298, 4, true, false, false),
            (Day(291), "291", 291, 3, true, false, false),
            (Day(144), "144", 144, 1, false, false, false),
            (Full(504), "504 all fours", 504, 3, true, false, false),
            (Full(505), "505 all fours", 518, 4, true, true, true)
        })
        {
            var proof = VerifyWorkshop(plan, day, expected, fork, overlap, loops, 3);
            Check(proof.EarlyEligible == early && (!fork || proof.EntryBound == new DeltaLimit(504, 1)),
                "incorrect spare-time decision at " + label);
            int comparison = plan.Body.Steps.Last(s => s.Activity.Name == "Less").Activity.Id;
            Check(proof.Lanes.Sum(l => l.Parent!.Executions[comparison]) == (loops == 1 ? 0 : 1),
                "spare-time comparison demand at " + label);
            Console.WriteLine($"  {label}: " + (early ? "eligible at entry" : overlap ? "eligible after local + delay"
                : loops == 4 ? "repairs after remote" : "repairs skipped") + $" -> {expected}");
        }

        const string predicate = "used < jobs.minutes";
        const string choice = "if (used < jobs.minutes) { maintenance } else { 0 }";
        ScalarPlan When(string expression) => link(text.Replace(predicate, expression));
        foreach (var equivalent in new[] { When("jobs.minutes > used"),
            link(text.Replace(choice, "if (used >= jobs.minutes) { 0 } else { maintenance }")),
            link(text.Replace(choice, "if (jobs.minutes <= used) { 0 } else { maintenance }")) })
        {
            Check(VerifyWorkshop(equivalent, spare, 326, true, true, workers: 3).EarlyEligible,
                "reversed condition or operands");
            VerifyWorkshop(equivalent, Full(504), 504, true, false, 3, 3);
        }
        VerifyWorkshop(When("used >= jobs.minutes"), spare, 312, true, false, 3, 3);
        VerifyWorkshop(When("used <= jobs.minutes"), Full(504), 518, true, false, workers: 3);
        VerifyWorkshop(When("used + 200 < jobs.minutes"), spare, 312, true, false, 3, 3);
        VerifyWorkshop(When("used + 2147483647 < jobs.minutes"), spare, Overflow, true, false, 3, 3);
        VerifyWorkshop(When("used < jobs.minutes && jobs.setup == 0"), spare, 312, true, false, 3, 3);
        var different = When("used < jobs.maxRemote");
        VerifyWorkshop(different, Worklist(local, remote, 505, equipment: 505), 326, true, false, workers: 3);
        VerifyWorkshop(different, spare, 312, true, false, 3, 3);
        VerifyWorkshop(link(text.Replace("public int main", "public serial int main")), spare, 326,
            false, false, workers: 3);

        var risky = link(text.Replace("PickMinutes(jobs.setup, jobs.perUnit, pieces)", "1 / (pieces - 2)"));
        ThreeGate(risky, false, spare, 0, StopAt.ReportFault, remoteVisits: 24);
        VerifyWorkshop(risky, Day(291), 291, true, false, 3, 3);
        VerifyWorkshop(risky, Full(504), 504, true, false, 3, 3);
        VerifyWorkshop(risky, Day(144), 144, false, false, 1, 3);
        VerifyWorkshop(risky, Worklist(local, remote, 505, equipment: int.MinValue), Overflow, true, false, 3, 3);
        VerifyWorkshop(risky, Day(289), DivisionByZero, true, false, workers: 3);
        var lateFault = VerifyWorkshop(risky, Day(480), DivisionByZero, true, true, workers: 3);
        Check(!lateFault.EarlyEligible, "late repair fault started before handoff");
        var fallback = link(text.Replace("else { 0 }", "else { 1 / (jobs.setup - 1) }"));
        VerifyWorkshop(fallback, spare, 326, true, true, workers: 3);
        VerifyWorkshop(fallback, Full(504), DivisionByZero, true, false, 3, 3);
        // Signed state: subtracting -1 still fits on visit one, but
        // subtracting -2 on visit two overflows before the report.
        var negative = Worklist([1], [1, 1], int.MaxValue - 1, unit: -1, setup: 0, safety: 1);
        VerifyWorkshop(risky, negative, Overflow, true, false, 3, 3);
        // The direct comparison still succeeds when computing the final
        // remaining time would overflow. See MinimumChecks for the contrast.
        VerifyWorkshop(plan, Worklist([1], [1], int.MaxValue - 1, unit: -1, setup: 0, safety: 1),
            -8, true, false, workers: 3);
        // A demanded empty list opens a cursor but visits no items.
        VerifyWorkshop(plan, Worklist(local, remote, 505, repairs: []), 312, true, false, 4, 3);
        VerifyWorkshop(plan, Worklist(local, [], 505), 158, false, false, 3, 3);
        VerifyWorkshop(plan, Worklist(local, remote, 505, delays: []), 326, false, false, 4, 3);
        SpareMatrix(plan, reversed, local, remote);
        ThreeGate(plan, false, spare, 1, expectedValue: 326, remoteVisits: 24);
        Check(wire == plan.Write(), "conditional plan changed");
    }

    private static void SpareMatrix(ScalarPlan plan, ScalarPlan reversed, byte[] local, byte[] remote,
        bool runtimeMinimum = false)
    {
        int cases = 0;
        int[] shifts = runtimeMinimum ? [144, 291, 600, int.MaxValue - 360] :
            [144, 288, 289, 291, 360, 361, 480, 504, 505, int.MaxValue - 504, int.MaxValue - 360, int.MaxValue - 359];
        int[] thresholds = runtimeMinimum ? [int.MinValue, -1, 0, 1, 96, 97, 240, 241, 288, 289, int.MaxValue] : [1];
        foreach (var p in new[] { plan, reversed })
        foreach (int unit in new[] { -2, 0, 2 })
        foreach (int minutes in shifts)
        foreach (int minimum in thresholds)
        {
            // Independent sequential answer, including when repairs
            // should remain unopened. The fixture's three delays sum to 2.
            int used = 0;
            void Pick(byte[] queue, int cap)
            {
                foreach (int count in queue)
                {
                    if (used >= minutes) break;
                    if (count == 0 || count > cap) continue;
                    int price = checked(1 + unit * count);
                    if (price > checked(minutes - used)) break;
                    used = checked(used + price);
                }
            }
            Pick(local, 4);
            int initial = used;
            if (initial < minutes) Pick(remote, 3);
            bool repairs = initial < minutes &&
                (runtimeMinimum ? checked(minutes - used) >= minimum : used < minutes);
            int opened = initial >= minutes ? 1 : repairs ? 4 : 3;
            if (opened == 4) used = checked(used + 2 + 6 * unit);
            int priceBound = 1 + 4 * Math.Abs(unit);
            int headroom = int.MaxValue - minutes;
            bool LeavesTime(int bound) => bound <= headroom && minutes - bound >= minimum;
            var jobs = Worklist(local, remote, minutes, unit: unit, minimum: runtimeMinimum ? minimum : null);
            foreach (int workers in new[] { 1, 2, 3 })
            {
                bool fork = workers > 1 && local.Length * priceBound <= Math.Min(minutes - 1, headroom);
                bool early = fork && workers == 3 && LeavesTime((local.Length + remote.Length) * priceBound);
                bool late = fork && LeavesTime(Math.Abs(initial) + remote.Length * priceBound);
                var proof = VerifyWorkshop(p, jobs, used, fork, late, opened, workers);
                Check(proof.EarlyEligible == early && (!proof.EarlyStarted || early),
                    "conditional scheduling boundary");
                cases++;
            }
        }
        Console.WriteLine($"  {cases} conditional comparisons, signed costs, both declarations, 1-3 workers");
    }
}
