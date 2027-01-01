// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static PublishedRecord Worklist(byte[] left, byte[] right, int minutes, byte[]? repairs = null,
        byte[]? delays = null, int equipment = 5, int unit = 2, int setup = 1, int safety = 4, int? minimum = null)
    {
        var jobs = Picks(left, right, 5, equipment, setup, unit, minutes, safety);
        var fields = new Dictionary<string, object>(jobs.Fields)
            { ["delays"] = delays ?? new byte[] { 1, 0, 1 }, ["repairs"] = repairs ?? new byte[] { 2, 0, 4 } };
        if (minimum.HasValue) fields.Add("minimum", minimum.Value);
        return jobs with { Fields = fields };
    }

    private static string SwapMiddle(string text)
    {
        int start = text.IndexOf("    var maintenance", StringComparison.Ordinal);
        int next = text.IndexOf("    var extra", StringComparison.Ordinal);
        int end = text.IndexOf("    var remoteLimit", StringComparison.Ordinal);
        return text[..start] + text[next..end] + text[start..next] + text[end..];
    }

    // Compare exact site demand with ordinary checked execution.
    private static PairEvidence VerifyWorkshop(ScalarPlan p, PublishedRecord input, object expected,
        bool split, bool eligible, int opened = 4, int workers = 2, bool callerOnly = false)
    {
        var ordinary = new LoopMeasurement(false);
        var session = new IterationSession(default, null) { Loops = ordinary };
        var baseline = Outcome(() => ScalarRunner.RunWithProof(p, input, null, session));
        int caller = Environment.CurrentManagedThreadId;
        var probe = new PairEvidence(callerOnly || workers == 1 ? (_, _) =>
            Check(Environment.CurrentManagedThreadId == caller, "unexpected helper") : null);
        var actual = Outcome(() => ScalarRunner.RunPairChecked(p, input, workers, probe));
        Check(expected.Equals(baseline) && actual.Equals(baseline) &&
            probe.Fork.HasValue == split && probe.EligibleSibling.HasValue == eligible &&
            (probe.InlineReason == null) == split && ordinary.ByCaller.Count == opened,
            $"workshop expected {expected}/{opened}/{split}/{eligible}, got {baseline}/{actual}/" +
            $"{ordinary.ByCaller.Count}/{probe.Fork}/{probe.EligibleSibling} {probe.InlineReason}");
        var byCaller = probe.Lanes.SelectMany(l => l.ByCaller).ToDictionary();
        Check(byCaller.Count == opened, "lost or extra loop");
        foreach (var (slot, counts) in byCaller) CompareCounts(slot, ordinary.ByCaller[slot], counts);
        return probe;
    }

    private static void Workshop(string text, Func<string, ScalarPlan> link, byte[] local, byte[] remote)
    {
        Console.WriteLine("Workshop: remote picks finish while repairs are still open");
        PublishedRecord Jobs(int minutes = 289, byte[]? repairs = null, byte[]? delays = null,
            int equipment = 5, int unit = 2, int setup = 1, int safety = 4, byte[]? left = null, byte[]? right = null)
            => Worklist(left ?? local, right ?? remote, minutes, repairs, delays, equipment, unit, setup, safety);

        var plan = link(text);
        string wire = plan.Write();
        var reversed = link(SwapMiddle(text));
        Check(reversed.Write() != wire, "missing order variant");
        var day = Jobs();
        foreach (bool swap in new[] { false, true })
        {
            var p = swap ? reversed : plan;
            foreach (int leader in new[] { 0, 1 })
                WorkshopGate(p, swap, day, leader, false);
            SpendingObserver(p, day, 298, [32, 3, 21, 3]);
        }
        WorkshopGate(plan, false, day, 1, true);

        static Activity[] Calls(ScalarPlan p) => p.Body.Steps.Select(s => s.Activity)
            .Where(a => Iteration.StepName(a.Name) != null).ToArray();
        VerifyWorkshop(plan, day, 298, false, false, workers: 1);
        using (CpuExecution.Limit(1))
        {
            var inline = VerifyWorkshop(plan, day, 298, true, true, callerOnly: true);
            Check(inline.Lanes[1].ByCaller.Count == 2, "logical lanes with busy worker budget");
        }
        VerifyWorkshop(plan, Jobs(144), 144, false, false, 1);
        VerifyWorkshop(plan, Jobs(288), 298, false, false);
        VerifyWorkshop(plan, Jobs(480), 326, true, true);
        VerifyWorkshop(plan, Jobs(delays: [1, 1, 1]), 158, true, true);
        VerifyWorkshop(plan, Jobs(right: []), 158, false, false, 3);
        VerifyWorkshop(plan, Jobs(repairs: []), 284, true, false);
        VerifyWorkshop(plan, Jobs(int.MaxValue - 504), 326, true, true);
        VerifyWorkshop(plan, Jobs(int.MaxValue - 503), 326, true, false);
        VerifyWorkshop(plan, Jobs(int.MaxValue - 287), 326, false, false);
        VerifyWorkshop(plan, Jobs(unit: int.MaxValue), Overflow, false, false, 1);
        VerifyWorkshop(link(text.Replace("public int main", "public serial int main")), day, 298, false, false);

        // Remote failure suppresses a second, distinct fault in repairs.
        const string repair = "PickMinutes(jobs.setup, jobs.perUnit, pieces)";
        var risky = link(text.Replace(repair, "1 / (pieces - 2)"));
        VerifyWorkshop(risky, Jobs(equipment: int.MinValue), Overflow, true, false, 3);
        VerifyWorkshop(risky, day, DivisionByZero, true, true);
        VerifyWorkshop(risky, Jobs(144), 144, false, false, 1);
        PublishedRecord Negative(int headroom) => Jobs(int.MaxValue - headroom, [2], [1], 2,
            -1, 0, 1, [1], [1, 1]);
        VerifyWorkshop(plan, Negative(3), -5, true, true);
        VerifyWorkshop(plan, Negative(2), -5, true, false);
        VerifyWorkshop(risky, Negative(1), Overflow, true, false, 3); // remaining time at second remote pick
        Console.WriteLine("  negative terms: 3 spare admits repairs, 2 defers, 1 faults before repairs");
        // Moving a failing expression to the left of the final add or
        // making repair time depend on earlier work prevents this split.
        const string total = "RecordMinutes(used, maintenance)";
        var conditional = link(text.Replace(total,
            "RecordMinutes(used, if (used >= jobs.minutes) { 0 } else { maintenance })"));
        VerifyWorkshop(conditional, day, 298, true, false);
        VerifyWorkshop(conditional, Jobs(291), 291, true, false, 3);
        Console.WriteLine("  conditional repairs: deferred at 289, skipped on exact fit at 291");
        VerifyWorkshop(link(text.Replace(total, "RecordMinutes(maintenance, used)")), day, 298, false, false);
        VerifyWorkshop(link(text.Replace(total, "RecordMinutes(used / (jobs.setup - 1), maintenance)")),
            day, DivisionByZero, true, false, 3);
        VerifyWorkshop(link(text.Replace(repair, "(pieces + used)")), day, 578, true, false);
        // Two successive updates of the incoming accumulator are outside
        // the supported single-update reduction shape.
        VerifyWorkshop(link(text.Replace(repair, "pieces + used")), day, 578, false, false);
        VerifyWorkshop(link(text.Replace("jobs.maxRemote - extra", "jobs.maxRemote - extra - maintenance")),
            day, 158, false, false);

        // Same failure kind, three different origins. A recorded final
        // Add distinguishes an overflow after the loops from one inside.
        var calls = Calls(plan);
        int add = plan.Body.Steps.Single(s => s.Activity.Name == "Add").Activity.Id;
        foreach (var (pieces, cap, expected, opened, adds) in new (byte, int, object, int, int)[]
        {
            (1, 2, 2_000_000_000, 4, 1), (2, 2, Overflow, 4, 1),
            (3, 2, Overflow, 4, 0), (3, int.MinValue, Overflow, 3, 0)
        })
        {
            var edge = Jobs(1_000_000_001, [pieces], [1], cap, 1_000_000_000, 0, 1, [1], [1]);
            var seen = VerifyWorkshop(plan, edge, expected, true, false, opened);
            Check(seen.Lanes[0].Parent!.Executions[add] == adds &&
                  seen.Lanes[0].ByCaller.ContainsKey(calls[1].Id) == (opened == 4), "wrong failure location");
        }
        // Vary the adjustment and the proof boundary independently.
        // Use signed arithmetic, both declaration orders, and the same
        // already linked callers. These inputs keep every debit in range.
        using var three = CpuExecution.Limit(3);
        int cases = 0;
        foreach (var p in new[] { plan, reversed })
        foreach (int unit in new[] { -2, 0, 2 })
        foreach (int minutes in new[] { 144, 288, 289, 291, 480, int.MaxValue - 504, int.MaxValue - 503 })
        foreach (byte adjustment in new byte[] { 0, 2, 3, 255 })
        {
            int spent = 0;
            void Pick(byte[] queue, int limit)
            {
                foreach (int n in queue)
                {
                    if (spent >= minutes) break;
                    if (n == 0 || n > limit) continue;
                    int duration = checked(1 + n * unit);
                    if (duration > checked(minutes - spent)) break;
                    spent = checked(spent + duration);
                }
            }
            Pick(local, 4);
            bool early = spent >= minutes;
            if (!early)
            {
                Pick(remote, Math.Min(4, 5 - adjustment));
                spent = checked(spent + 2 + unit * 6);
            }
            int bound = 1 + Math.Abs(unit) * 4;
            bool fork = 32 * bound < minutes && 32 * bound <= int.MaxValue - minutes;
            foreach (int workers in new[] { 1, 2, 3 })
            {
                bool admit = workers >= 2 && fork;
                bool overlap = admit && 56 * bound <= int.MaxValue - minutes;
                var proof = VerifyWorkshop(p, Jobs(minutes, delays: [adjustment], unit: unit), spent, admit,
                    overlap, early ? 1 : 4, workers);
                Check(proof.EarlyEligible == (overlap && workers == 3) &&
                    (!proof.EarlyStarted || proof.EarlyEligible), "early proof disagreed with signed bounds");
                cases++;
            }
        }
        Console.WriteLine($"  {cases} checked comparisons across declaration orders, thresholds and signs");
        VerifyWorkshop(plan, day, 298, true, true);
        Console.WriteLine("Three workers: local, adjustment and repairs");
        foreach (bool swap in new[] { false, true })
        {
            var p = swap ? reversed : plan;
            foreach (int leader in new[] { 0, 1 }) ThreeGate(p, swap, day, leader);
            SpendingObserver(p, day, 298, [32, 3, 21, 3], 3);
        }
        ThreeGate(plan, false, day, 0, StopAt.All);
        ThreeGate(plan, false, day, 1, StopAt.Remote);
        ThreeGate(risky, false, day, 1, StopAt.ReportFault);

        // The two equal-length delay inputs are indistinguishable at
        // admission. Only after settlement may the cutoff be bounded.
        const int near = int.MinValue + 764;
        var late = VerifyWorkshop(plan, Jobs(equipment: near), 158, true, true, workers: 3);
        var cutoff = VerifyWorkshop(plan, Jobs(equipment: near, delays: [255,255,255]), Overflow,
            true, false, 3, workers: 3);
        Check(late.TallyBound == 765 && cutoff.TallyBound == 765 &&
            !late.EarlyEligible && !cutoff.EarlyEligible, "used actual delay in advance");
        WorkshopGate(plan, false, Jobs(equipment: near), 0, false, workers: 3, expected: 158, remoteVisits: 24);
        Console.WriteLine("  same delay length: late overlap -> 158, cutoff overflow -> no repairs");

        var seeded = link(text.Replace("var extra = 0;", "var extra = 1;")
            .Replace("extra + delay", "extra + delay * jobs.setup"));
        var seededProof = VerifyWorkshop(seeded, day, 158, true, true, workers: 3);
        Check(seededProof.TallyBound == 766 && seededProof.EarlyEligible, "seed or input capture missing");
        var uncertain = link(text.Replace("extra + delay", "extra + 1 / delay"));
        var after = VerifyWorkshop(uncertain, Jobs(delays: [1,1]), 298, true, true, workers: 3);
        Check(!after.EarlyEligible && after.TallyBound == null, "unproved divisor");
        var failed = new PairEvidence();
        Check(Outcome(() => ScalarRunner.RunChecked(uncertain, day)).Equals(DivisionByZero) &&
            Outcome(() => ScalarRunner.RunPairChecked(uncertain, day, 3, failed)).Equals(DivisionByZero) &&
            failed.Lanes.Sum(l => l.ByCaller.Count) == 2 && !failed.EarlyEligible, "failed tally ran successor");
        var heavy = link(text.Replace("extra + delay", "extra + delay * 4000000"));
        var deferred = VerifyWorkshop(heavy, Jobs(delays: [0,0,0]), 298, true, true, workers: 3);
        Check(!deferred.EarlyEligible && deferred.TallyBound == null, "missed prefix overflow risk");
        VerifyWorkshop(conditional, Jobs(291), 291, true, false, 3, workers: 3);
        VerifyWorkshop(plan, Jobs(144), 144, false, false, 1, workers: 3);
        VerifyWorkshop(plan, Jobs(288), 298, false, false, workers: 3);
        VerifyWorkshop(plan, Jobs(int.MaxValue - 503), 326, true, false, workers: 3);
        VerifyWorkshop(risky, Negative(1), Overflow, true, false, 3, workers: 3);
        VerifyWorkshop(link(text.Replace("public int main", "public serial int main")), day, 298, false, false, workers: 3);

        foreach (int budget in new[] { 1, 2 })
        {
            using var cap = CpuExecution.Limit(budget);
            var limited = VerifyWorkshop(plan, day, 298, true, true, workers: 3, callerOnly: budget == 1);
            Check(limited.EarlyEligible && !limited.EarlyStarted && limited.Lanes[2].ByCaller.Count == 0,
                "helper limit bypassed");
            if (budget == 2) WorkshopGate(plan, false, day, 1, false, workers: 3);
        }
        CollectionExecution.Map(new[] { 0 }, _ =>
        {
            var nested = VerifyWorkshop(plan, day, 298, true, true, workers: 3, callerOnly: true);
            Check(!nested.EarlyStarted, "nested admission");
            return 0;
        }, 3);

        // A separate caller shares this exact budget. Its map holds
        // both spare permits until index zero returns, even if the
        // helpers finish first. Workshop must progress without waiting.
        using (var claimed = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var timeout = TimeSpan.FromSeconds(12);
            var holder = Task.Run(() => CollectionExecution.Map(new[] { 0, 1, 2 }, i =>
            {
                if (i != 0) return i;
                claimed.Set();
                Check(release.Wait(timeout), "workshop waited for busy helpers");
                return i;
            }, 3));
            try
            {
                Check(claimed.Wait(timeout), "busy budget setup");
                var busy = VerifyWorkshop(plan, day, 298, true, true, workers: 3, callerOnly: true);
                Check(busy.EarlyEligible && !busy.EarlyStarted && busy.Lanes[2].ByCaller.Count == 0,
                    "workshop bypassed busy helpers");
            }
            finally
            {
                release.Set();
                holder.GetAwaiter().GetResult();
            }
            Console.WriteLine("  both helpers held by another caller, caller alone -> 298");
        }

        foreach (byte pieces in new byte[] { 212, 213, 215 })
        {
            var edge = Jobs(100_000_000, [pieces], [1,0,1], 5, 10_000_000, 0, 1, [1], [1]);
            var seen = VerifyWorkshop(plan, edge, pieces == 212 ? 2_140_000_000 : Overflow, true, true, workers: 3);
            Check(seen.EarlyEligible && seen.Lanes[0].Parent!.Executions[add] == (pieces == 215 ? 0 : 1),
                "late overflow attribution");
            if (pieces == 213) ThreeGate(plan, false, edge, 0, StopAt.FinalAdd);
        }
        ThreeGate(plan, false, day, 0);
        Check(plan.Write() == wire, "saved workshop plan changed");
    }

    private static void WorkshopGate(ScalarPlan p, bool swap, PublishedRecord input, int leader, bool cancel,
        int workers = 2, int expected = 298, int remoteVisits = 21, int bound = 504)
    {
        var sites = p.Body.Steps.Select(s => s.Activity).Where(a => Iteration.StepName(a.Name) != null).ToArray();
        Check(sites.Length == 4, "four workshop loops");
        if (!swap) (sites[1], sites[2]) = (sites[2], sites[1]);
        // Identities in this test are local, required, repair, remote.
        var names = sites.Select(a => Iteration.StepName(a.Name)!).ToArray();
        using var stop = new CancellationTokenSource();
        using var ready = new CountdownEvent(2);
        using var firstClosed = new ManualResetEventSlim();
        using var repairHeld = new ManualResetEventSlim();
        using var remoteDone = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(12);
        int[] threads = new int[4], opened = new int[4], closed = new int[4], visits = new int[4];
        int active = 0;
        var probe = new PairEvidence((lane, e) =>
        {
            int i = Array.IndexOf(names, e.Step);
            Check(lane == (i is 0 or 3 ? 0 : 1), "wrong lane");
            if (e.Phase == IterationPhase.Open)
            {
                Check(Interlocked.Increment(ref active) <= 2 && Interlocked.Increment(ref opened[i]) == 1,
                    "over budget or duplicate cursor");
                if (i >= 2) Check(Volatile.Read(ref closed[0]) == 1 && Volatile.Read(ref closed[1]) == 1,
                    "work before both prerequisites");
                threads[i] = Environment.CurrentManagedThreadId;
            }
            else if (e.Phase == IterationPhase.Visit)
            {
                visits[i]++;
                if (i == 3 && e.Visits == 1) Check(repairHeld.Wait(timeout), "report did not start");
                if (e.Visits != 2) return;
                if (i < 2)
                {
                    ready.Signal();
                    Check(ready.Wait(timeout), "prerequisites did not meet");
                    if (i != leader) Check(firstClosed.Wait(timeout), "prerequisite order");
                }
                else if (i == 2)
                {
                    repairHeld.Set();
                    Check(remoteDone.Wait(timeout), "remote waited for report");
                }
                else if (cancel) stop.Cancel();
            }
            else
            {
                Interlocked.Decrement(ref active);
                Check(Interlocked.Increment(ref closed[i]) == 1, "duplicate close");
                if (i == leader) firstClosed.Set();
                if (i == 3)
                {
                    Check(Volatile.Read(ref closed[2]) == 0, "report finished before remote");
                    remoteDone.Set();
                }
            }
        });
        object result;
        try { result = ScalarRunner.RunPairChecked(p, input, workers, probe, stop.Token); }
        catch (OperationCanceledException e) when (cancel && e.CancellationToken == stop.Token) { result = "stopped"; }
        Check(active == 0 && opened.All(n => n == 1) && closed.All(n => n == 1) &&
            threads[0] != threads[1] && threads[2] != threads[3] &&
            probe.Fork == (sites[1].Id, new DeltaLimit(288, 1)) &&
            probe.ContinuationBound == new DeltaLimit(bound, 1) && probe.EligibleSibling == sites[2].Id &&
            !probe.EarlyStarted && result.Equals(cancel ? "stopped" : expected), "workshop overlap or drain");
        if (!cancel)
        {
            Check(visits.SequenceEqual([32, 3, 3, remoteVisits]), "visit totals");
            var counts = probe.Lanes[1].ByCaller[sites[2].Id];
            int mul = Step(p, sites[2].Id).Steps.Single(s => s.Activity.Name == "Mul").Activity.Id;
            Check(counts.Executions[mul] == 2, "zero repair priced");
        }
        Console.WriteLine($"  {(swap ? "adjustment" : "repairs")} declared first, " +
            $"{(leader == 0 ? "local" : "adjustment")} finished first, remote under held report -> {result}");
    }
}
