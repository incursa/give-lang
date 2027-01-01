// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void MiddleLoop(string text, Func<string, ScalarPlan> link, ScalarPlan two, PublishedRecord mixed)
    {
        Console.WriteLine("Intervening source loops and actual demand");
        static PublishedRecord Delays(PublishedRecord day) =>
            day with { Fields = new Dictionary<string, object>(day.Fields) { ["delays"] = new byte[] { 2, 0, 5 } } };
        var input = Delays(mixed);
        var local = (byte[])mixed.Fields["local"];
        var remote = (byte[])mixed.Fields["remote"];
        PublishedRecord Day(int minutes, int safety) => Delays(Picks(local, remote, 5, 3, 1, 2, minutes, safety));
        static Activity[] Cursors(ScalarPlan p) => p.Body.Steps.Select(s => s.Activity)
            .Where(a => a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal)).ToArray();
        static string[] Suffix(ScalarPlan p) => Cursors(p)[1..^1].Select(a => Iteration.StepName(a.Name)!).ToArray();

        const string tail = "return used + extra;";
        var unused = link(text.Replace(tail, "return used;"));
        Check(Cursors(unused).Length == 2, "unused loop remained demanded");
        Gated("unused tally erased", unused, input, 2, 312, rates: false, first: 1);

        var plan = link(text);
        string wire = plan.Write();
        var calls = Cursors(plan);
        Check(calls.Length == 3, "missing delay tally");
        var suffix = Suffix(plan);
        SpendingObserver(plan, input, 319, [32, 24, 3]);
        foreach (int first in new[] { 0, 1 })
        {
            var seen = Gated("delays after pair", plan, input, 2, 319, rates: false, first: first, suffix: suffix);
            CheckLimits(plan, seen, 54);
            Check(seen.Lanes[0].ByCaller[calls[1].Id].Visits == 3, "lost delays");
        }
        foreach (var (safety, minutes, answer) in new[] { (4, 480, 319), (5, 480, 481), (4, 144, 144), (4, 480, 319) })
        foreach (int workers in new[] { 1, 2 })
        {
            var day = Day(minutes, safety);
            var check = new PairEvidence();
            bool split = workers == 2 && minutes == 480 && safety == 4;
            Check((int)ScalarRunner.RunChecked(plan, day) == answer &&
                (int)ScalarRunner.RunPairChecked(plan, day, workers, check) == answer &&
                (check.DeltaBound != null) == split, "delay policy change");
            var opened = check.Lanes.SelectMany(l => l.ByCaller).ToDictionary();
            Check(opened.Count == (minutes == 144 ? 1 : 3) && opened[calls[0].Id].Visits == 32 &&
                (minutes != 144 || Comparisons(plan, check.Lanes[0]) == 1), "exhaustion failed to skip");
            if (workers == 2)
                Console.WriteLine($"    safety {safety}, minutes {minutes}, loops opened {opened.Count} -> {answer}");
        }
        Check(Cursors(two).Length == 4, "missing extra tally");
        Gated("two independent tallies and Report", two, input, 2, 670, rates: false, first: 1, suffix: Suffix(two));

        // The pair itself fits. A failure in the reporting helper must
        // suppress the independent final tally, even after real overlap.
        foreach (byte delay in new byte[] { 1, 2 })
        {
            var edge = Picks([1], [1], 1, 1, 0, 536_870_911, 1_073_741_824, 1);
            edge = edge with { Fields = new Dictionary<string, object>(edge.Fields) { ["delays"] = new[] { delay } } };
            var seen = Gated($"Report, delay {delay}", two, edge, 2, delay == 1 ? int.MaxValue : Overflow,
                rates: false, meet: 1, suffix: delay == 1 ? Suffix(two) : Suffix(two)[..1]);
            Check(seen.DeltaBound == new DeltaLimit(1_073_741_822, 1) &&
                seen.Lanes[0].ByCaller.ContainsKey(Cursors(two)[2].Id) == (delay == 1),
                "speculative reporting operand");
        }

        // The delay total is now a prerequisite of the second cutoff.
        var dependent = link(text.Replace("Tighter(jobs.safety, jobs.maxRemote)", "jobs.maxRemote - extra"));
        Gated("remote requires delay, then report", dependent, input, 2, 151, rates: false,
            suffix: [Iteration.StepName(Cursors(dependent)[2].Name)!]);
        var assignment = link(text.Replace("Tighter(jobs.safety, jobs.maxRemote)", "jobs.maxRemote / extra"));
        var zero = input with { Fields = new Dictionary<string, object>(input.Fields) { ["delays"] = new byte[] { 0 } } };
        Gated("remote divides by tally", assignment, zero, 2, DivisionByZero, rates: false,
            meet: 1, suffix: [Iteration.StepName(Cursors(assignment)[2].Name)!]);
        OrderedFilter(link(text.Replace(tail, "return extra + used;")), input, 319, 3);
        OrderedFilter(link(text.Replace("public int main", "public serial int main")), input, 319, 3);
        var fault = link(text.Replace("extra + delay", "extra + 1 / delay"));
        OrderedFilter(link(text.Replace("extra + delay", "extra + 1 / delay").Replace(tail, "return extra + used;")),
            input, DivisionByZero, 2);
        Gated("delayed failure", fault, input, 2, DivisionByZero, rates: false, suffix: Suffix(fault));
        OrderedFilter(fault, Day(144, 4), 144, 1);
        var bad = Delays(Picks([2], [1], 5, 3, 1, int.MaxValue, 480, 4));
        OrderedFilter(fault, bad, Overflow, 1);

        Gated("cancel before delay", plan, input, 2, 319, rates: false, cancel: true, suffix: suffix);
        using var stop = new CancellationTokenSource();
        int closed = 0;
        var probe = new PairEvidence((_, e) =>
        {
            if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closed);
            if (e.Step == suffix.Single() && e.Phase == IterationPhase.Visit) stop.Cancel();
        });
        try
        {
            ScalarRunner.RunPairChecked(plan, input, 2, probe, stop.Token);
            throw new Exception("delay cancellation was lost");
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
        Check(closed == 3 && probe.DeltaBound != null && wire == plan.Write(), "delay drain");
        Gated("fresh after delay cancellation", plan, input, 2, 319, rates: false, suffix: suffix);
    }
}
