// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private enum StopAt { None, All, Remote, ReportFault, FinalAdd }

    private static void ThreeGate(ScalarPlan p, bool swap, PublishedRecord input, int leader,
        StopAt mode = StopAt.None, int expectedValue = 298, int remoteVisits = 21)
    {
        var sites = p.Body.Steps.Select(s => s.Activity).Where(a => Iteration.StepName(a.Name) != null).ToArray();
        if (!swap) (sites[1], sites[2]) = (sites[2], sites[1]);
        // Observer identities only: local, adjustment, repairs, remote.
        var names = sites.Select(a => Iteration.StepName(a.Name)!).ToArray();
        using var stop = new CancellationTokenSource();
        using var all = new CountdownEvent(3);
        using var first = new ManualResetEventSlim();
        using var fault = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(12);
        int[] threads = new int[4], opened = new int[4], closed = new int[4], visits = new int[4];
        int active = 0;
        var tail = p.Body.Steps.Select(s => s.Activity).Where(a => a.Id > sites[3].Id &&
            a.Name is "Greater" or "Add" or "Sub" or "AtLeast").ToArray();
        PairEvidence? probe = null;
        probe = new PairEvidence((lane, e) =>
        {
            int i = Array.IndexOf(names, e.Step);
            Check(lane == (i == 3 ? 0 : i), "wrong execution frame");
            switch (e.Phase)
            {
                case IterationPhase.Open:
                    Check(Interlocked.Increment(ref active) <= 3 && Interlocked.Increment(ref opened[i]) == 1,
                        "duplicate or excess worker");
                    threads[i] = Environment.CurrentManagedThreadId;
                    if (i == 3)
                        Check(closed[0] == 1 && closed[1] == 1 && threads[i] == threads[1-leader] &&
                            Volatile.Read(ref closed[2]) == (mode == StopAt.ReportFault ? 1 : 0),
                            "wrong handoff or premature report join");
                    break;
                case IterationPhase.Visit:
                    visits[i]++;
                    if (i == 3)
                    {
                        if (mode == StopAt.Remote) stop.Cancel();
                        return;
                    }
                    if (e.Visits != 1) return;
                    all.Signal();
                    Check(all.Wait(timeout), "three distinct visits did not meet");
                    if (mode == StopAt.All) { stop.Cancel(); return; }
                    if (i == 2)
                    {
                        if (mode != StopAt.ReportFault) Check(done.Wait(timeout), "remote waited for repairs");
                        return;
                    }
                    if (mode == StopAt.ReportFault) Check(fault.Wait(timeout), "repair failure did not settle");
                    if (i != leader) Check(first.Wait(timeout), "first result not published");
                    break;
                case IterationPhase.Close:
                    Interlocked.Decrement(ref active);
                    Check(Interlocked.Increment(ref closed[i]) == 1, "multiple closes");
                    if (i == 3)
                    {
                        // The consumer frame is still on this thread. No
                        // policy operation may run to decide admission.
                        Check(tail.All(a => probe!.Lanes[0].Parent!.Executions[a.Id] == 0),
                            "report condition computed before remote closed");
                        done.Set();
                    }
                    break;
            }
        })
        {
            Settled = lane =>
            {
                if (lane == leader) first.Set();
                if (lane == 2) fault.Set();
            }
        };
        object actual;
        bool cancel = mode is StopAt.All or StopAt.Remote;
        try { actual = Outcome(() => ScalarRunner.RunPairChecked(p, input, 3, probe, stop.Token)); }
        catch (OperationCanceledException e) when (cancel && e.CancellationToken == stop.Token) { actual = "stopped"; }
        bool finalAdd = mode == StopAt.FinalAdd;
        object expected = mode switch { StopAt.ReportFault => DivisionByZero, StopAt.FinalAdd => Overflow, _ => expectedValue };
        Check(Outcome(() => ScalarRunner.RunChecked(p, input)).Equals(expected) &&
            actual.Equals(cancel ? "stopped" : expected) && probe.EarlyStarted && probe.EarlyEligible &&
            probe.TallyBound == 765 && probe.ContinuationBound == new DeltaLimit(finalAdd ? 20_000_000 : 504, 1) &&
            threads.Take(3).Distinct().Count() == 3 && threads[0] == Environment.CurrentManagedThreadId &&
            active == 0 && opened.Sum() == (mode == StopAt.All ? 3 : 4) && opened.SequenceEqual(closed),
            "three-worker outcome, overlap or cleanup");
        if (!cancel)
        {
            int[] expectedVisits = finalAdd ? [1, 3, 1, 1] : [32, 3, mode == StopAt.ReportFault ? 1 : 3, remoteVisits];
            Check(visits.SequenceEqual(expectedVisits), "wrong visit counts");
            int comparison = p.Body.Steps.Select(s => s.Activity)
                .SingleOrDefault(a => a.Name == "Less" && a.Inputs[0] == sites[3].Id)?.Id ?? 0;
            if (comparison != 0)
                Check(probe.Lanes[0].Parent!.Executions[comparison] == 1, "missing real report guard");
            var remaining = p.Body.Steps.Select(s => s.Activity)
                .SingleOrDefault(a => a.Name == "Sub" && a.Inputs[1] == sites[3].Id);
            if (remaining != null)
            {
                var test = p.Body.Steps.Single(s => s.Activity.Name == "AtLeast" &&
                    s.Activity.Inputs[0] == remaining.Id).Activity.Id;
                Check(probe.Lanes[0].Parent!.Executions[remaining.Id] == 1 &&
                    probe.Lanes[0].Parent!.Executions[test] == 1, "checked threshold demand");
            }
            int add = p.Body.Steps.Single(s => s.Activity.Name == "Add" &&
                s.Activity.Inputs[0] == sites[3].Id).Activity.Id;
            Check(probe.Lanes[0].Parent!.Executions[add] == (mode == StopAt.ReportFault ? 0 : 1),
                "final addition demand");
            var ordinary = new LoopMeasurement(false);
            Outcome(() => ScalarRunner.RunWithProof(p, input, null, new(default, null) { Loops = ordinary }));
            var actualCounts = probe.Lanes.SelectMany(l => l.ByCaller).ToDictionary();
            foreach (var (id, counts) in ordinary.ByCaller) CompareCounts(id, counts, actualCounts[id]);
        }
        string order = mode == StopAt.All ? "cancel all" : (leader == 0 ? "local" : "delay") + " ready first";
        Console.WriteLine($"  three live workers, {(swap ? "delay" : "repair")} declared first, " +
            $"{order}, remote visits {visits[3]} -> {actual}");
    }
}
