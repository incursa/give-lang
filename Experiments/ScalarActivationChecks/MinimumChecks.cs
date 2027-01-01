// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void MinimumChecks(string text, Func<string, ScalarPlan> link, byte[] local, byte[] remote)
    {
        Console.WriteLine("Runtime minimum: one saved plan, 600 minutes");
        using var three = CpuExecution.Limit(3);
        var plan = link(text);
        string wire = plan.Write();
        var reversed = link(SwapMiddle(text));
        Check(wire != reversed.Write(), "missing minimum order variant");
        PublishedRecord Day(int minimum, int minutes = 600) => Worklist(local, remote, minutes, minimum: minimum);

        // The first decision can use 600 - 504. At handoff it can use
        // 600 - (144 + 216). Ordinary checked demand sees 600 - 312.
        foreach (int minimum in new[] { 96, 97, 240, 241, 288, 289, 96 })
        {
            bool run = minimum <= 288;
            var proof = VerifyWorkshop(plan, Day(minimum), run ? 326 : 312,
                true, minimum <= 240, run ? 4 : 3, 3);
            Check(proof.EntryBound == new DeltaLimit(504, 1) && proof.EarlyEligible == (minimum <= 96) &&
                (proof.EarlyStarted || proof.ContinuationBound == new DeltaLimit(360, 1)),
                "stale minimum or incorrect bound");
            Console.WriteLine($"  minimum {minimum}: " +
                (proof.EarlyEligible ? "eligible at entry" : proof.EligibleSibling != null ?
                    "eligible after local + delay" : run ? "repairs after remote" : "repairs skipped") +
                $" -> {(run ? 326 : 312)}");
        }

        foreach (bool swap in new[] { false, true })
        {
            var p = swap ? reversed : plan;
            foreach (int leader in new[] { 0, 1 })
            {
                ThreeGate(p, swap, Day(96), leader, expectedValue: 326, remoteVisits: 24);
                WorkshopGate(p, swap, Day(97), leader, false, expected: 326, remoteVisits: 24, bound: 360);
                WorkshopGate(p, swap, Day(240), leader, false, workers: 3, expected: 326, remoteVisits: 24, bound: 360);
            }
            SpendingObserver(p, Day(96), 326, [32, 3, 24, 3], 3);
            SpendingObserver(p, Day(289), 312, [32, 3, 24], 3);
            // Observe the real order when neither admission proof succeeds.
            var loops = p.Body.Steps.Select(s => Iteration.StepName(s.Activity.Name))
                .Where(name => name != null).ToArray();
            foreach (int minimum in new[] { 241, 288, 289 })
            {
                int closed = 0, opened = 0;
                var probe = new PairEvidence((_, e) =>
                {
                    if (e.Step == loops[3] && e.Phase == IterationPhase.Close)
                        Interlocked.Increment(ref closed);
                    if (e.Step == loops[swap ? 2 : 1] && e.Phase == IterationPhase.Open)
                    {
                        Check(Volatile.Read(ref closed) == 1, "repair opened before remote settled");
                        Interlocked.Increment(ref opened);
                    }
                });
                int result = (int)ScalarRunner.RunPairChecked(p, Day(minimum), 3, probe);
                Check(closed == 1 && opened == (minimum <= 288 ? 1 : 0) &&
                    result == 312 + opened * 14, "deferred repair demand");
            }
        }
        ThreeGate(plan, false, Day(96), 0, StopAt.All, 326);
        ThreeGate(plan, false, Day(96), 1, StopAt.Remote, 326);
        WorkshopGate(plan, false, Day(240), 0, true, workers: 3, expected: 326, remoteVisits: 24, bound: 360);

        var fours = Enumerable.Repeat((byte)4, 56).ToArray();
        PublishedRecord Full(int minimum) => Worklist(fours[..32], fours[32..], 505, equipment: 6, minimum: minimum);
        Check(VerifyWorkshop(plan, Full(1), 518, true, true, workers: 3).EarlyEligible, "one minute left");
        VerifyWorkshop(plan, Full(2), 504, true, false, 3, 3);
        // A zero minimum includes exact remote exhaustion. The earlier
        // local return still wins even with a negative minimum.
        VerifyWorkshop(plan, Day(0, 291), 305, true, false, workers: 3);
        VerifyWorkshop(plan, Day(1, 291), 291, true, false, 3, 3);
        VerifyWorkshop(plan, Day(int.MinValue, 144), 144, false, false, 1, 3);
        Console.WriteLine("  505 all fours: minimum 1 -> 518, minimum 2 -> 504");

        const string predicate = "jobs.minutes - used >= jobs.minimum";
        const string choice = "if (" + predicate + ") { maintenance } else { 0 }";
        ScalarPlan When(string expression) => link(text.Replace(predicate, expression));
        Check(VerifyWorkshop(When("jobs.minutes - used >= 96"), Day(289), 326, true, true,
            workers: 3).EarlyEligible, "literal threshold");
        Check(VerifyWorkshop(When("jobs.minutes - used >= jobs.maxLocal"), Day(289), 326, true, true,
            workers: 3).EarlyEligible, "another projected threshold");
        foreach (var equivalent in new[] { When("jobs.minimum <= jobs.minutes - used"),
            link(text.Replace(choice, "if (jobs.minutes - used < jobs.minimum) { 0 } else { maintenance }")),
            link(text.Replace(choice, "if (jobs.minimum > jobs.minutes - used) { 0 } else { maintenance }")) })
        {
            Check(VerifyWorkshop(equivalent, Day(96), 326, true, true, workers: 3).EarlyEligible,
                "equivalent minimum guard");
            VerifyWorkshop(equivalent, Day(289), 312, true, false, 3, 3);
            VerifyWorkshop(equivalent, Full(1), 518, true, true, workers: 3);
        }
        VerifyWorkshop(When("jobs.minutes - used > jobs.minimum"), Day(288), 312, true, false, 3, 3);
        VerifyWorkshop(When("used - jobs.minutes >= jobs.minimum"), Day(96), 312, true, false, 3, 3);
        VerifyWorkshop(When("jobs.minutes - (used + 200) >= jobs.minimum"), Day(96), 312, true, false, 3, 3);
        VerifyWorkshop(When(predicate + " && jobs.setup == 0"), Day(96), 312, true, false, 3, 3);
        VerifyWorkshop(When(predicate + " + 1"), Day(int.MaxValue), Overflow, true, false, 3, 3);
        var wrongLimit = When("jobs.maxRemote - used >= jobs.minimum");
        VerifyWorkshop(wrongLimit, Worklist(local, remote, 600, equipment: 600, minimum: 96),
            326, true, false, workers: 3);
        VerifyWorkshop(wrongLimit, Day(96), 312, true, false, 3, 3);
        VerifyWorkshop(link(text.Replace("public int main", "public serial int main")),
            Day(96), 326, false, false, workers: 3);

        var risky = link(text.Replace("PickMinutes(jobs.setup, jobs.perUnit, pieces)", "1 / (pieces - 2)"));
        ThreeGate(risky, false, Day(96), 1, StopAt.ReportFault, remoteVisits: 24);
        VerifyWorkshop(risky, Day(240), DivisionByZero, true, true, workers: 3);
        VerifyWorkshop(risky, Day(288), DivisionByZero, true, false, workers: 3);
        VerifyWorkshop(risky, Day(289), 312, true, false, 3, 3);
        VerifyWorkshop(risky, Full(2), 504, true, false, 3, 3);
        // Both picking steps succeed. Only the final subtraction fails.
        // One more unit of headroom makes that subtraction safe even at equality.
        PublishedRecord Negative(int headroom, int minimum) => Worklist([1], [1], int.MaxValue - headroom,
            unit: -1, setup: 0, safety: 1, minimum: minimum);
        var fault = VerifyWorkshop(risky, Negative(1, int.MinValue), Overflow, true, false, 3, 3);
        VerifyWorkshop(plan, Negative(1, 1), Overflow, true, false, 3, 3);
        int remaining = risky.Body.Steps.Last(s => s.Activity.Name == "Sub").Activity.Id;
        Check(fault.Lanes[0].Parent!.Executions[remaining] == 1, "remaining-time overflow was bypassed");
        VerifyWorkshop(risky, Negative(2, int.MinValue), DivisionByZero, true, true, workers: 3);
        VerifyWorkshop(plan, Negative(2, int.MaxValue), -8, true, false, workers: 3);
        Console.WriteLine("  final subtraction overflow before repairs, one more minute of headroom -> repair fault");
        SpareMatrix(plan, reversed, local, remote, runtimeMinimum: true);
        ThreeGate(plan, false, Day(96), 0, expectedValue: 326, remoteVisits: 24);
        Check(wire == plan.Write(), "runtime threshold altered the saved plan");
    }
}
