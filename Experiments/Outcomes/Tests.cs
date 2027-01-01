// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Data;
using static Monad.Outcomes.DependencyKind;

namespace Monad.Outcomes;

internal static class Tests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private static DataNode N(int id, string op, TextKind kind, params int[] inputs) =>
        new(id, op, kind, [.. inputs], new TextSpan(10 * id, 2));
    private static DataNode Read(int id, string resource) =>
        N(id, "ReadText", TextKind.Text) with { Resource = resource };

    internal static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static void Causes(DataOutcome result, int id, params BlockCause[] expected)
    {
        var block = result.Blocked.Single(b => b.Node.Id == id);
        Require(block.Causes.SequenceEqual(expected), $"Unexpected blockers for node {id}.");
    }

    private static void Roots(DataOutcome result, int id, params int[] expected) =>
        Require(result.RootFaults(id).Select(f => f.Node.Id).SequenceEqual(expected), $"Wrong roots for {id}.");

    internal static async Task Run()
    {
        await ConcurrentFailures();
        await LateSettlement();
        await GuardAndDiamond();
        await TwoRoots();
        await Choice();
        await Publication();
        await DeepFailure();
        await RejectInvalid();
        Console.WriteLine("PASS concurrent faults, late settlement, causal chains, publication and malformed reports");
    }

    private static async Task ConcurrentFailures()
    {
        // Both reads are admitted before either fails. On the first pass both
        // tasks fault together. On the second pass node 1 faults after the block.
        var graph = new DataGraph([
            Read(1, "one") with { Span = new(90, 2), CallSites = [new(7, 1)] },
            Read(2, "two"), N(3, "Concat", TextKind.Text, 1, 2),
            N(4, "Copy", TextKind.Text, 0) with { After = [3] }
        ], 4);
        foreach (bool together in new[] { true, false })
        {
            var one = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var two = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            Task<string> Supplier(string key, CancellationToken _)
            {
                if (++calls == 2)
                {
                    if (together) one.SetException(new IOException("one failed"));
                    two.SetException(new IOException("two failed"));
                }
                return key == "one" ? one.Task : two.Task;
            }
            void Observe(DataEvent e)
            {
                if (!together && e is { Kind: "blocked", Id: 3 }) one.SetException(new IOException("one failed"));
            }

            var report = await DataRuntime.RunAsync(graph, "", Supplier, Observe).WaitAsync(Limit);
            var result = DataOutcome.From(graph, report);
            Require(calls == 2 && result is DataOutcome.Failed &&
                result.Faults is [{ Node.Id: 2, Message: "two failed" }, { Node.Id: 1, Message: "one failed" }] &&
                result.Faults[1].Node.CallSites.SequenceEqual([new TextSpan(7, 1)]),
                "Both independent faults must retain their origins in source order.");
            int first = together ? 1 : 2;
            Require(result.Faults.MinBy(f => f.EventIndex)!.Node.Id == first, "Unexpected settlement order.");
            Causes(result, 3, new BlockCause(first, Input));
            Causes(result, 4, new BlockCause(3, After));
            Roots(result, 4, first);
            Roots(result, 1, 1);
        }
    }

    private static async Task LateSettlement()
    {
        var graph = new DataGraph([
            Read(1, "rate"), N(2, "Length", TextKind.Int, 0), N(3, "Select", TextKind.Text, 2, 0, 1)
        ], 3);
        foreach (string end in new[] { "failed", "canceled", "ok" })
        {
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<string> Supplier(string key, CancellationToken stop)
            {
                using var registration = stop.Register(() => stopped.TrySetResult());
                await release.Task;
                if (end == "failed") throw new IOException("cleanup failed");
                if (end == "canceled") stop.ThrowIfCancellationRequested();
                return "late";
            }

            string text = new('x', 500);
            var run = DataRuntime.RunAsync(graph, text, Supplier, mode: DemandMode.Prefetch);
            try
            {
                await stopped.Task.WaitAsync(Limit);
                Require(!run.IsCompleted, "Cancellation request cannot settle a provider.");
            }
            finally { release.TrySetResult(); }
            var report = await run.WaitAsync(Limit);
            var result = DataOutcome.From(graph, report);
            int published = report.Events.Single(e => e.Kind == "publish").Index;
            Require(report.Events.Single(e => e.Kind == end && e.Id == 1).Index > published,
                "Provider must settle after publication.");
            if (end == "failed")
                Require(result is DataOutcome.Partial p && p.Value == text &&
                    p.Faults is [{ AfterPublication: true, Message: "cleanup failed" }],
                    "Losing provider failure must preserve the full publication.");
            else Require(result is DataOutcome.Success s && s.Value == text && s.Faults.IsEmpty,
                "Late success or acknowledged cancellation must preserve success.");
            Roots(result, graph.Result);
        }
    }

    private static async Task GuardAndDiamond()
    {
        var graph = new DataGraph([
            N(1, "ParseInt", TextKind.Int, 0),
            N(2, "Copy", TextKind.Text, 0) with { Guards = [-1] },
            N(3, "Copy", TextKind.Text, 0) with { After = [2] },
            N(4, "Select", TextKind.Text, 1, 0, 0),
            N(5, "Concat", TextKind.Text, 3, 4)
        ], 5);
        var report = await DataRuntime.RunAsync(graph, "bad", mode: DemandMode.Eager);
        var result = DataOutcome.From(graph, report);
        Require(result is DataOutcome.Failed && result.Faults.Length == 1 &&
            Program.Display(result) == "Headline unavailable", "Do not recover a bad conversion as a missing feed.");
        Causes(result, 2, new BlockCause(1, DependencyKind.Guard));
        Causes(result, 3, new BlockCause(2, After));
        Causes(result, 4, new BlockCause(1, Predicate));
        Causes(result, 5, new(3, Input), new(4, Input));
        Roots(result, 5, 1);
        Roots(result, 0);

        var success = DataOutcome.From(graph, await DataRuntime.RunAsync(graph, "1", mode: DemandMode.Eager));
        Require(success is DataOutcome.Success { Value: "11" } && success.Blocked.IsEmpty,
            "A skipped negative guard is neutral for After.");
    }

    private static async Task TwoRoots()
    {
        // The guard holds admission until both eager conversions have failed.
        // Unlike a later fault, both are actual blockers when step 4 is examined.
        var graph = new DataGraph([
            N(1, "Unhex", TextKind.Bytes, 0) with { Span = new(20, 4) },
            N(2, "Unhex", TextKind.Bytes, 0),
            N(3, "Const", TextKind.Int) with { Literal = 1 },
            N(4, "ConcatBytes", TextKind.Bytes, 1, 2) with { Guards = [3] },
            N(5, "Hex", TextKind.Text, 4) with { Guards = [3] },
            N(6, "Select", TextKind.Text, 3, 5, 0)
        ], 6);
        var report = await DataRuntime.RunAsync(graph, "zz", mode: DemandMode.Eager);
        var result = DataOutcome.From(graph, report);
        Causes(result, 4, new(1, Input), new(2, Input));
        Causes(result, 5, new BlockCause(4, Input));
        Causes(result, 6, new BlockCause(5, SelectedInput));
        Roots(result, 6, 2, 1);
        // Outcomes do not retain the report's mutable event array.
        Array.Clear(report.Events);
        Roots(result, 6, 2, 1);
    }

    private static async Task Choice()
    {
        foreach (int flag in new[] { -1, 0 })
        {
            var graph = new DataGraph([
                N(1, "ParseInt", TextKind.Int, 0), N(2, "FormatInt", TextKind.Text, 1),
                N(3, "Unhex", TextKind.Bytes, 0) with { Span = new(10, 2) },
                N(4, "Hex", TextKind.Text, 3), N(5, "Const", TextKind.Int) with { Literal = flag },
                N(6, "Select", TextKind.Text, 5, 2, 4)
            ], 6);
            var report = await DataRuntime.RunAsync(graph, "zz", mode: DemandMode.Eager);
            var result = DataOutcome.From(graph, report);
            Require(result.Faults is [{ Node.Id: 1 }, { Node.Id: 3 }], "Break equal source spans by node ID.");
            Causes(result, 6, new BlockCause(flag != 0 ? 2 : 4, SelectedInput));
            Roots(result, 6, flag != 0 ? 1 : 3);
        }
    }

    private static async Task Publication()
    {
        var identity = new DataGraph([], 0);
        Require(DataOutcome.From(identity, await DataRuntime.RunAsync(identity, "")) is DataOutcome.Success { Value: "" },
            "An empty input can be a publication.");
        var graph = new DataGraph([N(1, "ParseInt", TextKind.Int, 0), N(2, "Copy", TextKind.Text, 0)], 2);
        var report = await DataRuntime.RunAsync(graph, "", mode: DemandMode.Eager);
        var result = DataOutcome.From(graph, report);
        Require(result is DataOutcome.Partial { Value: "", Faults: [{ AfterPublication: false }] },
            "An unrelated earlier error does not preclude publication.");
        Roots(result, graph.Result);
    }

    private static void Reject(DataGraph graph, DataReport report)
    {
        try { DataOutcome.From(graph, report); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("Accepted a malformed report.");
    }

    private static DataEvent[] Reindex(IEnumerable<DataEvent> events) =>
        [.. events.Select((e, i) => e with { Index = i })];

    private static async Task DeepFailure()
    {
        var graph = new DataGraph([Read(1, "feed"),
            .. Enumerable.Range(2, 255).Select(i => N(i, "Copy", TextKind.Text, i - 1))], 256);
        var error = new InvalidDataException(new string('x', 200));
        var report = await DataRuntime.RunAsync(graph, "", (_, _) => throw error);
        var result = DataOutcome.From(graph, report);
        Require(result is DataOutcome.Failed && result.Blocked.Length == 255 &&
            result.Faults is [{ Message.Length: 100 }], "Clipped provider error must retain the full chain.");
        Roots(result, 256, 1);
        int middle = report.Events.Single(e => e.Id == 128).Index;
        Reject(graph, report with { Events = Reindex(report.Events.Where(e => e.Id != 128)) });
        // Replacing a blocked step with a fabricated independent fault would
        // truncate the chain even though every node still has a terminal event.
        Reject(graph, report with { Events = Reindex([
            .. report.Events[..middle], new(0, "start", 128), new(0, "failed", 128, Error: "invented"),
            .. report.Events[(middle + 1)..]]) });

        // The same exception from host telemetry escapes after drain.
        try { await DataRuntime.RunAsync(new([], 0), "", observe: _ => throw error); }
        catch (InvalidDataException e) when (ReferenceEquals(e, error)) { return; }
        throw new InvalidDataException("Observer failure became a graph outcome.");
    }

    private static async Task RejectInvalid()
    {
        var graph = new DataGraph([N(1, "Trim", TextKind.Text, 0)], 1);
        var good = await DataRuntime.RunAsync(graph, " abc ");
        Reject(graph, good with { Events = good.Events[..^1] });
        Reject(graph, good with { Success = false });
        Reject(graph, good with { Result = null });
        Reject(graph, good with { Events = [.. good.Events.Select(e => e.Kind == "start" ? e with { Kind = "blocked" } : e)] });
        Reject(graph, good with { Events = [.. good.Events.Select(e => e.Kind == "ok" ? e with { Index = 99 } : e)] });
        Reject(graph, good with { Events = Reindex([good.Events[0], new(0, "unknown", 1), .. good.Events[1..]]) });
    }
}
