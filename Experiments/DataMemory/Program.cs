// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Data;

namespace Monad.DataMemory;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        if (args is not ([] or ["--allocations"]))
            throw new ArgumentException("Expected no arguments or --allocations.");

        int cases = 0, events = 0, controls = 0;
        Console.WriteLine("case             input-utf8  hold-peak  model-peak  live-peak  hold-sum  live-sum");
        foreach (var test in Example.All())
        {
            try
            {
                var report = await Run(test);
                var model = LastUse.Measure(test.Graph, report.Events, test.Truth);
                int[] expected = model.Profile();
                LastUse.Verify(report, expected);
                controls += CheckControls(test, report, model, expected);
                events += report.Events.Length;
                cases++;
                Console.WriteLine($"{test.Name,-16} {Encoding.UTF8.GetByteCount(test.Source),10} " +
                    $"{model.HoldAll.Max(),10} {expected.Max(),11} {report.PeakLive,10} " +
                    $"{model.HoldAll.Sum(),9} {report.Events.Sum(e => e.Live),9}");
            }
            catch (Exception e) { throw new InvalidOperationException(test.Name, e); }
        }
        Require(controls == 6, "Missing negative control.");
        Console.WriteLine($"PASS {cases} cases, {events} events, {controls} rejected controls");
        if (args.Length > 0) await Allocations();
    }

    private static async Task<DataReport> Run(Example test)
    {
        int calls = 0;
        async Task<string> Read(string resource, CancellationToken stop)
        {
            calls++;
            Require(resource == "rate" && test.ProviderEnd != null, "Unexpected read.");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = stop.Register(() => gate.TrySetResult());
            await gate.Task;
            if (test.ProviderEnd == "canceled") stop.ThrowIfCancellationRequested();
            if (test.ProviderEnd == "failed") throw new IOException("late failure");
            return "late";
        }

        var report = await DataRuntime.RunAsync(test.Graph, test.Source, Read, mode: DemandMode.Prefetch).WaitAsync(TimeSpan.FromSeconds(15));
        var trace = report.Events;
        int result = test.Graph.Result;
        bool publishes = test.Result != null;
        Require(report.Result == test.Result && report.Success == (publishes && test.ProviderEnd != "failed"),
            "Wrong outcome.");
        Require(trace[0] is { Kind: "input", Id: 0 } && trace[^1].Kind == "drain" && trace[^1].Id == result,
            "Missing input or drain.");
        var publications = trace.Where(e => e.Kind == "publish").ToArray();
        Require(publishes ? publications.Length == 1 && publications[0].Id == result : publications.Length == 0,
            "Unexpected publication.");
        foreach (var node in test.Graph.Nodes)
        {
            string terminal = test.Skipped.Contains(node.Id) ? "skipped"
                : node.Op == "ReadText" ? test.ProviderEnd!
                : node.Id == test.FailedPrerequisite ? "failed"
                : !publishes && node.Id == result ? "blocked"
                : "ok";
            int endIndex = At(trace, terminal, node.Id);
            int[] starts = trace.Where(e => e.Kind == "start" && e.Id == node.Id).Select(e => e.Index).ToArray();
            Require(terminal is "skipped" or "blocked" ? starts.Length == 0
                : starts.Length == 1 && starts[0] < endIndex, $"Unexpected admission for {node.Id}.");
        }
        Require(calls == (test.ProviderEnd == null ? 0 : 1), "Unexpected provider count.");
        var requests = trace.Where(e => e.Kind == "cancel-request").ToArray();
        if (test.ProviderEnd is { } end)
        {
            Require(requests is [{ Id: 1 }] && At(trace, "start", 1) < At(trace, "start", 2) &&
                publications[0].Index < requests[0].Index && requests[0].Index < At(trace, end, 1),
                "Expected eager read, publication, stop request and provider settlement in order.");
        }
        else Require(requests.Length == 0, "Unexpected stop.");
        if (test.FailedPrerequisite is int prior)
            Require(At(trace, "failed", prior) < At(trace, "blocked", result), "Expected serial failure.");
        return report;
    }

    // Feed counterfactual reports through exactly the same verifier, including
    // defects that preserve the peak. All modifications are local copies.
    private static int CheckControls(Example test, DataReport report, LastUse model, int[] expected)
    {
        var trace = report.Events;
        int rejected = 0;
        void Reject(DataReport changed)
        {
            try { LastUse.Verify(changed, expected); }
            catch (LastUse.Mismatch) { rejected++; return; }
            throw new InvalidDataException("Undetected retention defect.");
        }

        void ChangeEnd(int slot, int through)
        {
            var ends = (int[])model.End.Clone();
            ends[slot] = through;
            int[] counts = (model with { End = ends }).Profile();
            if (test.Name == "fanout") Require(counts.Max() == report.PeakLive, "Control must preserve peak.");
            Substitute(counts);
        }

        void Substitute(int[] counts)
        {
            Reject(report with
            {
                Events = trace.Select(e => e with { Live = counts[e.Index] }).ToArray(),
                PeakLive = counts.Max()
            });
        }

        switch (test.Name)
        {
            case "fanout":
                // Incorrectly free the lines at their first consumer.
                ChangeEnd(1, At(trace, "ok", 2));
                Reject(report with { PeakLive = report.PeakLive + 1 });
                break;
            case "after":
                // Pin a value when only successful completion is required.
                ChangeEnd(2, At(trace, "ok", 3));
                break;
            case "collapse":
                Require(At(trace, "ok", 2) < At(trace, "ok", 3) &&
                    At(trace, "ok", 3) < At(trace, "start", 4), "Missing early materialization.");
                ChangeEnd(2, At(trace, "ok", 5));
                break;
            case "collapse-shared":
                // A lost edge need not be the final consumer.
                ChangeEnd(2, At(trace, "ok", 3));
                break;
            case "repeat-256":
                Substitute(model.HoldAll);
                break;
        }
        return rejected;
    }

    private static async Task Allocations()
    {
        Console.WriteLine("Separate process-wide managed allocation delta in bytes (median of 5, two warmups)");
        foreach (var test in Example.All().Where(t => t.Name == "repeat-64"))
        {
            var samples = new long[5];
            for (int i = -2; i < samples.Length; i++)
            {
                long before = GC.GetTotalAllocatedBytes(precise: true);
                var report = await DataRuntime.RunAsync(test.Graph, test.Source);
                long delta = GC.GetTotalAllocatedBytes(precise: true) - before;
                Require(report.Success && report.Result == test.Source, "Allocation probe failed.");
                if (i >= 0) samples[i] = delta;
            }
            Array.Sort(samples);
            Console.WriteLine($"{test.Name} input-utf8={Encoding.UTF8.GetByteCount(test.Source)} median={samples[2]}");
        }
    }

    private static int At(DataEvent[] trace, string kind, int id) =>
        trace.Single(e => e.Kind == kind && e.Id == id).Index;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
