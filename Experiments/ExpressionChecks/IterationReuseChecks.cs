// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Source-free parity for request-local prepared iteration frame reuse.
internal static class IterationReuseChecks
{
    private const string Route = "Reuse.Run", Step = "Reuse.Step";
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Num(int id, int value) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);

    private static EntryRunner Runner(bool capture = false, int? calls = null)
    {
        var root = capture ? Plan.Create([Arg(1), Num(2, 0), Num(3, 2),
            Op(4, "Iterate." + Step, "int", 1, 2, 3)], 4) :
            Plan.Create([Arg(1), Num(2, 0), Op(3, "Iterate." + Step, "int", 1, 2)], 3);
        var step = capture ? Plan.Create([
            Arg(1), Arg(2), Arg(3), Num(4, 3), Op(5, "Same", "bool", 2, 4),
            Op(6, "Add", "int", 1, 3), Op(7, "IterationResult", "iteration.int", 5, 6)
        ], 7) : Plan.Create([
            Arg(1), Arg(2), Num(3, 1), Num(4, 3), Op(5, "Same", "bool", 2, 4),
            Op(6, "Flag", "int", 5),
            Op(7, "Add", "int", 1, 3) with { Guards = [-6] },
            new Activity(8, Form.Select, "Select", "int", [6, 1, 7], [], []),
            Op(9, "IterationResult", "iteration.int", 5, 8)
        ], 9);
        var package = EntryPackage.Read(new EntryPackage([new(Route, root), new(Step, step)], [Route]).Write());
        return new(package.Link([Route], [])[Route], (_, _) => throw new Exception("Unexpected host"),
            null, 65536, calls);
    }

    internal static int Test()
    {
        int checks = 0;
        var runner = Runner(calls: 0);
        foreach (var (bound, expected) in new[] { (-1, 0), (0, 0), (1, 1), (2, 2), (3, 3),
            (4, 3), (99, 3), (2, 2) })
        {
            var preparedEvents = new List<IterationEvent>();
            var checkedEvents = new List<IterationEvent>();
            var prepared = runner.Run([bound], default, new(null, preparedEvents.Add));
            var reference = runner.RunChecked([bound], default, new(null, checkedEvents.Add));
            if ((int)prepared != expected || !Equals(prepared, reference) ||
                !preparedEvents.SequenceEqual(checkedEvents))
                throw new Exception("Counted iteration changed value or observer order.");
            checks++;
        }
        var firstLog = new ApplicationLog();
        var secondLog = new ApplicationLog();
        if ((int)runner.RunObserved([4], firstLog) != 3 ||
            (int)runner.RunObserved([4], secondLog) != 3 ||
            !firstLog.Events.SequenceEqual(secondLog.Events))
            throw new Exception("Prepared step recording changed across requests.");
        checks++;

        var quotaEvents = new List<IterationEvent>();
        try { runner.Run([99], default, new(2, quotaEvents.Add)); throw new Exception("Missing visit quota."); }
        catch (IterationLimitException) { checks++; }
        if (quotaEvents.LastOrDefault() is not { Phase: IterationPhase.Close, Visits: 2 })
            throw new Exception("Quota did not close the counted cursor.");
        using var cancel = new CancellationTokenSource();
        var cancellationEvents = new List<IterationEvent>();
        try
        {
            runner.Run([99], cancel.Token, new(null, e =>
            {
                cancellationEvents.Add(e);
                if (e is { Phase: IterationPhase.Visit, Visits: 2 }) cancel.Cancel();
            }));
            throw new Exception("Missing visit cancellation.");
        }
        catch (OperationCanceledException) { checks++; }
        if (cancellationEvents.LastOrDefault() is not { Phase: IterationPhase.Close, Visits: 2 })
            throw new Exception("Cancellation did not close the counted cursor.");

        int reentered = 0;
        var result = runner.Run([4], default, new(null, e =>
        {
            if (e is { Phase: IterationPhase.Visit, Visits: 1 } && reentered++ == 0 &&
                (int)runner.Run([1]) != 1) throw new Exception("Reentrant invocation shared a step frame.");
        }));
        if ((int)result != 3 || reentered == 0) throw new Exception("Reentrant observer changed outer state.");
        checks++;

        // An ordinary captured step stays on the original allocation path.
        var captured = Runner(capture: true);
        if ((int)captured.Run([2]) != 4 || (int)captured.RunChecked([2]) != 4)
            throw new Exception("Captured iteration changed when reuse was disabled.");
        checks++;
        return checks;
    }
}
