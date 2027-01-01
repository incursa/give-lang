// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Data;

namespace Monad.DataRemote;

internal static class Checks
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);
    private static readonly Fixture Immediate = new(Ready: _ => Task.CompletedTask);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Verify(Quote quote, string? result, bool success, params string[] order)
    {
        var trace = quote.Trace;
        var report = quote.Report;
        string detail = string.Join(", ", trace);
        Require(report.Result == result && report.Success == success && report.Events[^1] is { Kind: "drain", Live: 0 }
            && trace[^1] == "drain" && trace.Count(e => e == "server-drain") == 1, detail);
        int previous = -1;
        foreach (var name in order)
        {
            int index = Array.IndexOf(trace, name);
            Require(index > previous && index == Array.LastIndexOf(trace, name), $"Expected {name} in {detail}");
            previous = index;
        }
    }

    public static async Task Test()
    {
        var graph = Program.Compile(false);
        var serial = Program.Compile(true);
        Require(graph.Nodes.Any(n => n.Op == "Select") && graph.Nodes.Any(n => n.Op == "ParseInt")
            && serial.Nodes.Any(n => !n.After.IsEmpty), "Expected compiled branches and serial dependencies");

        var local = await Program.RunAsync(graph, "4", Immediate with { Status = 503 });
        Require(local.Report is { Success: true, Result: "48" } &&
            local.Trace.Contains("rate-skipped") && !local.Trace.Contains("client-send") &&
            !local.Trace.Contains("server-start"), "Deferred retail contacted the supplier.");
        var eager = await Program.RunAsync(graph, "4", Immediate with { Status = 503 }, mode: DemandMode.Eager);
        Verify(eager, "48", false, "publish", "rate-failed", "drain");
        var bulk = await Program.RunAsync(graph, "10", Immediate);
        Verify(bulk, "140", true, "client-response", "rate-ok", "publish", "drain");
        var retail = await Program.RunAsync(serial, "4", Immediate);
        Verify(retail, "48", true, "server-start", "server-drain", "rate-ok", "publish", "drain");
        Require(!retail.Trace.Contains("cancel-request") && !bulk.Trace.Contains("cancel-request"),
            "Canceled a necessary supplier");
        var serialFailure = await Program.RunAsync(serial, "4", Immediate with { Status = 503 });
        Verify(serialFailure, null, false, "client-failed", "rate-failed", "drain");

        foreach (bool afterBody in new[] { false, true })
        foreach (bool fail in new[] { false, true })
            await Race(graph, afterBody, fail);

        await Isolation(graph);
        await Boundaries(graph);
        Console.WriteLine("PASS compiled mixed quotes, serial retention, HTTP cancellation, cleanup races, bounds and isolation");
    }

    private static async Task Race(DataGraph graph, bool afterBody, bool fail)
    {
        var reading = Gate();
        var requested = Gate();
        var clientDone = Gate();
        var cleaning = Gate();
        var release = Gate();
        var fixture = new Fixture(
            Ready: async abort =>
            {
                if (afterBody) return;
                try { await Task.Delay(Timeout.Infinite, abort).WaitAsync(Watchdog); }
                catch (OperationCanceledException) when (fail) { throw new IOException("late supplier"); }
            },
            Cleanup: async () =>
            {
                cleaning.SetResult();
                await release.Task.WaitAsync(Watchdog);
                if (fail) throw new IOException("late cleanup");
            });

        // Only this test pauses the synchronous observer on a test worker.
        // The runtime publishes before requesting cancellation. Hold that boundary
        // until a body read is in flight, or until the client accepted the full body.
        void Signal(string name)
        {
            if (name == "client-reading") reading.SetResult();
            if (name == "publish") (afterBody ? clientDone : reading).Task.WaitAsync(Watchdog).GetAwaiter().GetResult();
            if (name == "cancel-request") requested.SetResult();
            if (name is "client-canceled" or "client-response") clientDone.SetResult();
        }

        var pending = Task.Run(() => Program.RunAsync(graph, "4", fixture, Signal, DemandMode.Prefetch));
        try
        {
            await Task.WhenAll(requested.Task, clientDone.Task, cleaning.Task).WaitAsync(Watchdog);
            Require(!pending.IsCompleted, "HTTP completion detached supplier cleanup");
        }
        finally { release.TrySetResult(); }

        var q = await pending.WaitAsync(Watchdog);
        Verify(q, "48", !fail, "publish", "cancel-request", "server-drain",
            fail ? "rate-failed" : afterBody ? "rate-ok" : "rate-canceled", "drain");
        if (afterBody)
        {
            Verify(q, "48", !fail, "client-response", "cancel-request", "server-drain");
            Require(!q.Trace.Contains("client-canceled") && !q.Trace.Contains("server-canceled"), "Reversed delivery");
        }
        else
        {
            Verify(q, "48", !fail, "client-reading", "cancel-request", "client-canceled", "drain");
            Verify(q, "48", !fail, "server-start", fail ? "server-failed" : "server-canceled", "server-drain");
        }
        if (fail)
        {
            var message = q.Report.Events.Single(e => e.Kind == "failed").Error!;
            Require(message.Contains("late cleanup") && (afterBody || message.Contains("late supplier")), message);
        }
    }

    private static async Task Isolation(DataGraph graph)
    {
        var entered = Gate();
        var release = Gate();
        var held = Program.RunAsync(graph, "10", new(
            Ready: token => { entered.SetResult(); return release.Task.WaitAsync(Watchdog, token); },
            Body: "9"u8.ToArray()));
        try
        {
            await entered.Task.WaitAsync(Watchdog);
            var other = await Program.RunAsync(graph, "4", new(
                Ready: token => Task.Delay(Timeout.Infinite, token).WaitAsync(Watchdog)), mode: DemandMode.Prefetch);
            Verify(other, "48", true, "publish", "cancel-request", "server-canceled", "server-drain", "drain");
            Require(!held.IsCompleted, "Cross-invocation cancellation");
        }
        finally { release.TrySetResult(); }
        Verify(await held, "100", true, "client-response", "rate-ok", "publish");
    }

    private static async Task Boundaries(DataGraph graph)
    {
        foreach (string invalid in new[] { "", "+1", "-1", "01", "1 ", "2147483648", "12345678901" })
        {
            try { await Program.RunAsync(graph, invalid, Immediate); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Accepted invalid unit count '{invalid}'");
        }

        foreach (var invalid in new[]
        {
            Immediate with { ContentType = "application/json" }, Immediate with { Status = 302 },
            Immediate with { Body = [0xFF] }, Immediate with { Body = [] }, Immediate with { Body = new byte[12] }
        })
        {
            var q = await Program.RunAsync(graph, "10", invalid);
            Verify(q, null, false, "client-failed", "rate-failed", "drain");
        }
        var malformed = await Program.RunAsync(graph, "10", Immediate with { Body = "013"u8.ToArray() });
        Verify(malformed, null, false, "client-response", "rate-ok", "drain");
        int id = malformed.Report.Events.Single(e => e.Kind == "failed").Id;
        Require(graph.Nodes[id - 1].Op == "ParseInt", "Expected the compiled graph to validate the decimal");
        var boundary = await Program.RunAsync(graph, "10", Immediate with { Body = "-2147483648"u8.ToArray() });
        Verify(boundary, "10", true, "client-response", "publish");
    }
}
