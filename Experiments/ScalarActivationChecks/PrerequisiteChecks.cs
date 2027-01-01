// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void PrerequisiteChecks(string text, Func<string, ScalarPlan> link, byte[] local, byte[] remote)
    {
        Console.WriteLine("Local picks and adjustment together, remote after both");
        var plan = link(text);
        string wire = plan.Write();
        static Activity[] Calls(ScalarPlan program) => program.Body.Steps.Select(s => s.Activity)
            .Where(a => Iteration.StepName(a.Name) != null).ToArray();
        var sites = Calls(plan);
        Check(sites.Length == 3, "missing prerequisite");
        string remoteStep = Iteration.StepName(sites[2].Name)!;

        PublishedRecord Jobs(int minutes = 289, byte[]? delays = null, byte[]? queue = null,
            int cap = 5, int unit = 2, int safety = 4, byte[]? morning = null)
        {
            var jobs = Picks(morning ?? local, queue ?? remote, 5, cap, 1, unit, minutes, safety);
            return jobs with { Fields = new Dictionary<string, object>(jobs.Fields)
                { ["delays"] = delays ?? new byte[] { 1, 0, 1 } } };
        }

        int Prices(int index, PairEvidence proof)
        {
            var site = sites[index];
            int mul = Step(plan, site.Id).Steps.Single(s => s.Activity.Name == "Mul").Activity.Id;
            return proof.Lanes[0].ByCaller[site.Id].Executions[mul];
        }
        var input = Jobs();
        foreach (int leader in new[] { 0, 1 })
        {
            var seen = Gated(leader == 0 ? "local ready first" : "adjustment ready first",
                plan, input, 2, 284, rates: false, first: leader, suffix: [remoteStep], closeFirst: leader);
            Check(seen.Fork == (sites[1].Id, new DeltaLimit(288, 1)) && seen.DeltaBound == null &&
                seen.Lanes[0].ByCaller[sites[0].Id].Visits == 32 &&
                seen.Lanes[1].ByCaller[sites[1].Id].Visits == 3 &&
                seen.Lanes[0].ByCaller[sites[2].Id].Visits == 21 &&
                Prices(0, seen) == 16 && Prices(2, seen) == 21, "wrong handoff");
            int adjust = plan.Body.Steps.Single(s => s.Activity.Name == "Sub").Activity.Id;
            Check(seen.Lanes[0].Parent!.Executions[adjust] == 1 &&
                seen.Lanes[1].Parent!.Executions[adjust] == 0, "adjustment reevaluated");
            Console.WriteLine("    local 144 (16/32 priced), adjustment 2, remote 140 (20 accepted, 21 priced)");
        }

        // The ordinary evaluator opens remote before its first capture,
        // then closes the nested adjustment first. Preserve visible order.
        SpendingObserver(plan, input, 284, [32, 3, 21]);
        foreach (var (minutes, delays, expected, split) in new (int, byte[], int, bool)[]
        {
            (288, [1, 0, 1], 284, false), (289, [1, 0, 1], 284, true),
            (289, [1, 1, 1], 144, true), (144, [1, 0, 1], 144, false),
            (289, [1, 0, 1], 284, true), (480, [1, 0, 1], 312, true)
        })
        foreach (int workers in new[] { 1, 2 })
        {
            var day = Jobs(minutes, delays);
            var seen = new PairEvidence();
            Check((int)ScalarRunner.RunChecked(plan, day) == expected &&
                  (int)ScalarRunner.RunPairChecked(plan, day, workers, seen) == expected &&
                  seen.Fork.HasValue == (workers == 2 && split) &&
                  (seen.InlineReason == null) == seen.Fork.HasValue, "handoff boundary");
            int opened = seen.Lanes.Sum(l => l.ByCaller.Count);
            Check(opened == (minutes == 144 ? 1 : 3), "exhaustion");
            if (workers == 2)
                Console.WriteLine($"    budget {minutes}, adjustment {delays.Sum(b => (int)b)}, " +
                    $"{(split ? "local bound 288 fits" : "ordered")}, {opened} opened -> {expected}");
        }

        OrderedFilter(plan, Jobs(queue: []), 144);
        OrderedFilter(plan, Jobs(delays: []), 284, 3);
        OrderedFilter(plan, Jobs(morning: []), 168, 3);
        OrderedFilter(link(text.Replace("public int main", "public serial int main")), input, 284, 3);
        var depends = link(text.Replace("var extra = 0;", "var extra = used;"));
        OrderedFilter(depends, input, 144, 3);
        var needsLocal = link(text.Replace("extra + delay", "extra + delay + used"));
        OrderedFilter(needsLocal, input, 144, 3);

        const string expression = "jobs.maxRemote - extra";
        string bad = text.Replace("extra + delay", "extra + 1 / delay");
        var fault = link(bad);
        OrderedFilter(fault, Jobs(144), 144, 1);
        OrderedFilter(fault, Jobs(queue: []), 144);
        OrderedFilter(fault, Jobs(unit: int.MaxValue), Overflow, 1);
        OrderedFilter(link(bad.Replace(expression, "(jobs.maxRemote + 1) - extra")),
            Jobs(cap: int.MaxValue), Overflow);
        OrderedFilter(link(bad.Replace(expression, "jobs.maxRemote - Recover(extra, 2)")), input, 284, 3);
        var optional = link(bad.Replace(expression,
            "if (jobs.safety < jobs.maxRemote) { jobs.maxRemote } else { extra }"));
        OrderedFilter(optional, input, 284);
        OrderedFilter(optional, Jobs(cap: 4), DivisionByZero, 3);

        // An unknown item can stop the first visit before the capture.
        const string loop = "foreach (var count in jobs.remote) {";
        var guarded = link(bad.Replace(loop, loop + " if (count == 3) { continue; }"));
        OrderedFilter(guarded, input, 144);
        OrderedFilter(guarded, Jobs(queue: [3, 2]), DivisionByZero, 3);
        // Arbitrary first-use arithmetic is preserved after the join.
        Gated("remote cutoff overflow", plan, Jobs(cap: int.MinValue), 2, Overflow,
            rates: false, suffix: [remoteStep]);
        // A different tally and a shifted call site, without the helper.
        var credits = link(text.Replace("var extra = 0;", "var extra = 1;")
            .Replace("extra + delay", "extra - delay * jobs.setup")
            .Replace("Tighter(jobs.safety, jobs.maxRemote - extra)", "jobs.maxRemote + extra")
            .Replace("extra", "correction"));
        Gated("credit adjustment", credits, input, 2, 284, rates: false,
            suffix: [Iteration.StepName(Calls(credits)[2].Name)!]);
        Gated("cancel both before remote", plan, input, 2, 284, rates: false, cancel: true, suffix: [remoteStep]);
        HandoffStops(plan, fault, input, remoteStep);
        Gated("fresh handoff", plan, input, 2, 284, rates: false, suffix: [remoteStep]);
        // Independent arithmetic and demand oracle. In particular, no
        // subtraction from a signed minimum unless the first remote item
        // survives the early return and actually requests its cutoff.
        int cases = 0, forks = 0;
        foreach (int minutes in new[] { 0, 144, 288, 289, 480, int.MaxValue })
        foreach (int cap in new[] { int.MinValue, 2, 5, int.MaxValue })
        foreach (int unit in new[] { -2, 0, 2, int.MaxValue })
        foreach (byte[] queue in new byte[][] { [], [0], [255, 0, 3, 2] })
        {
            var day = Jobs(minutes, queue: queue, cap: cap, unit: unit);
            bool requested = false;
            object Reference()
            {
                int spent = 0;
                void Consume(byte[] entries, int limit)
                {
                    foreach (byte n in entries)
                    {
                        if (spent >= minutes) break;
                        if (n == 0 || n > limit) continue;
                        int amount = checked(1 + n * unit);
                        if (amount > checked(minutes - spent)) break;
                        spent = checked(spent + amount);
                    }
                }
                Consume(local, 4);
                if (spent < minutes && queue.Length != 0)
                {
                    requested = true;
                    Consume(queue, Math.Min(4, checked(cap - 2)));
                }
                return spent;
            }
            object expected = Outcome(Reference);
            Check(Outcome(() => ScalarRunner.RunChecked(plan, day)).Equals(expected), "adjusted oracle");
            foreach (int workers in new[] { 1, 2 })
            {
                var seen = new PairEvidence();
                object actual = Outcome(() => ScalarRunner.RunPairChecked(plan, day, workers, seen));
                Check(actual.Equals(expected) && seen.Lanes.Count(l => l.ByCaller.ContainsKey(sites[1].Id)) ==
                    (requested ? 1 : 0), $"adjusted {minutes}/{cap}/{unit}/{queue.Length} -> {actual}");
                if (seen.Fork != null)
                {
                    Check(workers == 2 && requested, "unneeded fork");
                    forks++;
                }
                cases++;
            }
        }
        Check(forks > 0 && plan.Write() == wire, "handoff admission or saved plan");
        Console.WriteLine($"    {cases} signed and empty comparisons, {forks} admitted pairs");
    }

    private static void HandoffStops(ScalarPlan plan, ScalarPlan fault, PublishedRecord input, string remoteStep)
    {
        // A required reduction can itself fail. There is no incoming
        // remote state on that path. The producer still has to drain.
        int opened = 0, closed = 0;
        var events = new PairEvidence((_, e) =>
        {
            if (e.Phase == IterationPhase.Open) Interlocked.Increment(ref opened);
            if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closed);
        });
        Check(Outcome(() => ScalarRunner.RunChecked(fault, input)).Equals(DivisionByZero) &&
            Outcome(() => ScalarRunner.RunPairChecked(fault, input, 2, events)).Equals(DivisionByZero) &&
            events.Fork.HasValue && opened == 2 && closed == 2, "required fault did not drain");
        foreach (bool duringRemote in new[] { false, true })
        {
            opened = closed = 0;
            using var stop = new CancellationTokenSource();
            events = new PairEvidence((_, e) =>
            {
                if (e.Phase == IterationPhase.Open) Interlocked.Increment(ref opened);
                if (e.Phase == IterationPhase.Close && Interlocked.Increment(ref closed) == 2 && !duringRemote)
                    stop.Cancel();
                if (duringRemote && e.Step == remoteStep && e.Phase == IterationPhase.Visit) stop.Cancel();
            });
            try
            {
                ScalarRunner.RunPairChecked(plan, input, 2, events, stop.Token);
                throw new Exception("missed handoff cancellation");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
            Check(events.Fork.HasValue && opened == (duringRemote ? 3 : 2) && opened == closed, "handoff drain");
        }
    }
}
