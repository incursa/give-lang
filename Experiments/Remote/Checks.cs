// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Remote;

internal static class Checks
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly Probe Immediate = new(() => Task.CompletedTask, _ => Task.CompletedTask);

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Verify(Quote quote, int? result, bool success, params string[] order)
    {
        var trace = quote.Trace;
        string detail = string.Join(", ", trace);
        Require(quote.Report.Success == success && quote.Report.Result == result &&
            quote.Report.Events[^1].Kind == "drain" && trace[^1] == "drain", detail);
        int prior = -1;
        foreach (var name in order)
        {
            int index = Array.IndexOf(trace, name);
            Require(index > prior && index == Array.LastIndexOf(trace, name), $"Expected {name} after {prior}: {detail}");
            prior = index;
        }
    }

    public static async Task Test()
    {
        await using var host = await QuoteHost.StartAsync();
        await Admission(host);
        await Isolation(host);
        await CancelBeforeBody(host, fail: false);
        await CancelBeforeBody(host, fail: true);
        await CancelAfterBody(host, fail: false);
        await CancelAfterBody(host, fail: true);
        await CompletedBeforeDecision(host);
        await Protocol(host);
        await Shutdown(host);
        Console.WriteLine("PASS real loopback quotes, queue, cancellation races, late faults, bounded replies and isolation");
    }

    private static async Task Admission(QuoteHost host)
    {
        foreach (int count in new[] { 4, 10 })
        {
            var number = Gate();
            var pending = host.RunAsync(count, 1, Immediate with { NumberReady = () => number.Task });
            number.SetResult();
            var q = await pending;
            if (count == 4)
            {
                Verify(q, 48, true, "number-ok", "remote-canceled", "drain");
                Require(q.Report.Events.Single(e => e.Resource == "remote").Error == "unused before start" &&
                    !q.Trace.Contains("client-send") && !q.Trace.Contains("cancel-request"), "Queued lookup started");
            }
            else Verify(q, 140, true, "number-ok", "client-send", "server-start", "client-response", "remote-ok", "drain");
        }
    }

    private static async Task Isolation(QuoteHost host)
    {
        var entered = Gate();
        var release = Gate();
        var held = host.RunAsync(11, probe: Immediate with
        {
            SupplierReady = token => { entered.SetResult(); return release.Task.WaitAsync(Watchdog, token); },
            Response = new("""{"rate":20}""")
        });
        try
        {
            await entered.Task.WaitAsync(Watchdog);
            var other = await host.RunAsync(10, probe: Immediate);
            Verify(other, 140, true, "client-response", "remote-ok", "publish");
            Require(!held.IsCompleted, "Sibling invocation released a held supplier");
        }
        finally { release.TrySetResult(); }
        Verify(await held, 231, true, "server-start", "server-drain", "remote-ok");
    }

    private static async Task CancelBeforeBody(QuoteHost host, bool fail)
    {
        var entered = Gate();
        var canceled = Gate();
        var cleaning = Gate();
        var release = Gate();
        var pending = host.RunAsync(4, probe: new(
            NumberReady: () => entered.Task.WaitAsync(Watchdog),
            SupplierReady: async token =>
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token).WaitAsync(Watchdog); }
                catch (OperationCanceledException) when (fail) { throw new IOException("late supplier fault"); }
            },
            Cleanup: async () =>
            {
                cleaning.SetResult();
                await release.Task.WaitAsync(Watchdog);
                if (fail) throw new IOException("late cleanup fault");
            },
            Observe: name => { if (name == "client-canceled") canceled.SetResult(); }));
        try
        {
            await Task.WhenAll(canceled.Task, cleaning.Task).WaitAsync(Watchdog);
            Require(!pending.IsCompleted, "HTTP cancellation detached supplier cleanup");
        }
        finally { release.TrySetResult(); }
        var q = await pending;
        Verify(q, 48, !fail, "server-start", "publish", "cancel-request", fail ? "server-failed" : "server-canceled",
            "server-drain", fail ? "remote-failed" : "remote-canceled", "drain");
        if (fail)
        {
            var error = q.Report.Events.Single(e => e.Kind == "failed").Error!;
            Require(error.Contains("late supplier fault") && error.Contains("late cleanup fault"), error);
        }
    }

    private static async Task CancelAfterBody(QuoteHost host, bool fail)
    {
        var received = Gate();
        var requested = Gate();
        var q = await host.RunAsync(4, probe: Immediate with
        {
            NumberReady = () => received.Task.WaitAsync(Watchdog),
            Cleanup = async () =>
            {
                await requested.Task.WaitAsync(Watchdog);
                if (fail) throw new IOException("cleanup after response");
            },
            Observe = name =>
            {
                if (name == "client-response") received.SetResult();
                if (name == "cancel-request") requested.SetResult();
            }
        });
        Verify(q, 48, !fail, "client-response", "publish", "cancel-request", "server-drain",
            fail ? "remote-failed" : "remote-ok", "drain");
        Require(!q.Trace.Contains("server-canceled") && !q.Trace.Contains("client-canceled"), "Rewrote a response");
    }

    private static async Task CompletedBeforeDecision(QuoteHost host)
    {
        var done = Gate();
        var q = await host.RunAsync(4, probe: Immediate with
        {
            NumberReady = () => done.Task.WaitAsync(Watchdog),
            Observe = name => { if (name == "remote-ok") done.SetResult(); }
        });
        Verify(q, 48, true, "client-response", "remote-ok", "number-ok", "publish");
        Require(!q.Trace.Contains("cancel-request"), "Canceled a settled read");
    }

    private static async Task Protocol(QuoteHost host)
    {
        const string valid = """{"rate":13}""";
        var q = await host.RunAsync(10, probe: Immediate with { Response = new(valid.PadRight(1024)) });
        Verify(q, 140, true, "client-response", "remote-ok");
        foreach (var bad in new Reply[]
        {
            new(valid, 503), new(valid, 302), new(valid, 201), new(valid, ContentType: "text/plain"),
            new(valid, ContentType: "application/json; charset=utf-16"), new(valid.PadRight(1025)),
            new("null"), new("{}"), new("{"), new(valid + "{}"), new("""{"Rate":13}"""),
            new("""{"rate":0,"rate":13}"""), new("""{"rate":1,"extra":1}"""), new("""{"rate":"13"}"""),
            new("""{"rate":13.0}"""), new("""{"rate":-1}"""), new("""{"rate":2147483648}""")
        })
        {
            var failed = await host.RunAsync(10, probe: Immediate with { Response = bad });
            Verify(failed, null, false, "client-failed", "remote-failed", "drain");
            Require(!failed.Trace.Contains("publish"), "Published an invalid price");
        }
    }

    private static async Task Shutdown(QuoteHost host)
    {
        var entered = Gate();
        var release = Gate();
        var last = host.RunAsync(10, probe: Immediate with
        {
            Cleanup = () => { entered.SetResult(); return release.Task.WaitAsync(Watchdog); }
        });
        await entered.Task.WaitAsync(Watchdog);
        var close = host.DisposeAsync().AsTask();
        Require(!close.IsCompleted, "Disposed before cleanup");
        release.SetResult();
        await close.WaitAsync(Watchdog);
        Verify(await last, 140, true, "server-drain", "remote-ok", "drain");
        try { await host.RunAsync(4); }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("Accepted a call after shutdown");
    }
}
