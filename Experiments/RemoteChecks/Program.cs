// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Remote;

namespace Monad.RemoteChecks;

internal static class Program
{
    // Only a watchdog. Every schedule below is driven by actual state changes.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    public static async Task Main()
    {
        using var http = new HttpEvidence();
        await using var host = await QuoteHost.StartAsync();
        await Admission(host, http);
        await ConcurrentRequests(host, http);
        await ResponseWins(host);
        await InvalidReplies(host);
        await Shutdown(host);
        http.Check(17);
        Console.WriteLine("PASS 18 compiled quotes, 17 loopback requests, cancellation races, isolation and drain");
    }

    // No replacement HTTP client or evaluator. The probes pause the production
    // number provider, supplier handler and handler cleanup independently.
    private sealed class Exchange : IDisposable
    {
        private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<string, TaskCompletionSource> signals = new();
        private readonly TaskCompletionSource number = Gate(), body = Gate(), cleanup = Gate();
        private int starts, cleanups;
        public Task<Quote> Run { get; }

        public Exchange(QuoteHost host, int units, int maxReads = 2, Reply? reply = null)
        {
            Run = host.RunAsync(units, maxReads, new Probe(
                NumberReady: () => number.Task.WaitAsync(Timeout),
                SupplierReady: Supply,
                Cleanup: () =>
                {
                    Interlocked.Increment(ref cleanups);
                    Signal("cleanup-entered");
                    return cleanup.Task.WaitAsync(Timeout);
                },
                Observe: Signal,
                Response: reply));
        }

        private async Task Supply(CancellationToken aborted)
        {
            Interlocked.Increment(ref starts);
            Signal("handler-entered");
            try { await body.Task.WaitAsync(Timeout, aborted); }
            catch (OperationCanceledException) when (aborted.IsCancellationRequested)
            {
                Signal("handler-aborted");
                throw;
            }
        }

        private TaskCompletionSource Event(string key) => signals.GetOrAdd(key, _ => Gate());
        private void Signal(string key) => Event(key).TrySetResult();

        public async Task Until(string key)
        {
            var seen = Event(key).Task;
            await Task.WhenAny(seen, Run).WaitAsync(Timeout);
            if (!seen.IsCompleted)
                throw new InvalidDataException($"Missing {key} in {string.Join(", ", (await Run).Trace)}");
        }

        public void Decide() => number.TrySetResult();
        public void Send() => body.TrySetResult();
        public void Release() => cleanup.TrySetResult();
        public void FailCleanup() => cleanup.SetException(new IOException("cleanup fault"));

        public async Task<Quote> Finish(int requests = 1)
        {
            var quote = await Run.WaitAsync(Timeout);
            Require(starts == requests && cleanups == requests,
                $"Expected {requests} supplier attempts, saw {starts} entries and {cleanups} cleanups");
            foreach (var kind in new[] { "client-send", "server-start", "server-drain" })
                Require(quote.Trace.Count(e => e == kind) == requests, $"Wrong count of {kind}");
            return quote;
        }

        public void Dispose()
        {
            Decide();
            Send();
            Release();
        }
    }

    private static void Check(Quote quote, int? result, string state, int? rate = null,
        bool requested = false, bool queued = false)
    {
        var (report, trace) = quote;
        var events = report.Events;
        var remote = events.Where(e => e.Resource == "remote").ToArray();
        string[] expected = queued ? [state] : requested ? ["start", "cancel-request", state] : ["start", state];
        Require(remote.Select(e => e.Kind).SequenceEqual(expected),
            $"Expected supplier [{string.Join(", ", expected)}], observed [{string.Join(", ", trace)}]");
        Require(remote[^1].Value == rate, "Wrong supplier value");
        if (!queued)
        {
            int drained = Array.IndexOf(trace, "server-drain");
            int terminal = Array.IndexOf(trace, $"remote-{state}");
            Require(drained >= 0 && drained < terminal && terminal < Array.IndexOf(trace, "drain"),
                "Provider or graph settled before server cleanup");
        }
        Require(state != "failed" || !string.IsNullOrWhiteSpace(remote[^1].Error), "Missing supplier error");
        Require(events.Count(e => e.Kind == "failed") == (state == "failed" ? 1 : 0), "Wrong failure count");
        Require(report.Result == result && report.Success == (state != "failed"),
            $"Expected result {result}, remote {state}, got {report.Result}, success {report.Success}");
        int?[] published = result.HasValue ? [result] : [];
        Require(events.Where(e => e.Kind == "publish").Select(e => e.Value).SequenceEqual(published),
            "Lost or repeated publication");
        Require(events.Where(e => e is { Resource: "total", Kind: "ok" }).Select(e => e.Value).SequenceEqual(published),
            "Wrong total write");
        Require(events.Count(e => e.Kind == "drain") == 1 && events[^1] is { Kind: "drain" } &&
            events[^1].Value == result, "Graph did not drain exactly once");
    }

    private static async Task Admission(QuoteHost host, HttpEvidence http)
    {
        foreach (bool bulk in new[] { false, true })
        {
            using var call = new Exchange(host, bulk ? 10 : 4, maxReads: 1);
            await call.Until("number-start");
            http.Check(0);
            call.Send();
            call.Release();
            call.Decide();
            var quote = await call.Finish(bulk ? 1 : 0);
            http.Check(bulk ? 1 : 0);
            var events = quote.Report.Events;
            int decision = events.FindIndex(e => e is { Resource: "number", Kind: "ok" });
            Require(decision >= 0 && decision < events.FindIndex(e => e.Resource == "remote"),
                "Supplier bypassed the occupied slot");
            if (bulk) Check(quote, 140, "ok", 13);
            else
            {
                Check(quote, 48, "canceled", queued: true);
                Require(events.Single(e => e.Resource == "remote").Error == "unused before start",
                    "Queue removal misreported as provider cancellation");
            }
        }
    }

    private static async Task ConcurrentRequests(QuoteHost host, HttpEvidence http)
    {
        using var retail = new Exchange(host, 4);
        using var bulk = new Exchange(host, 11, reply: new Reply("""{"rate":21}"""));
        using var failed = new Exchange(host, 12, reply: new Reply(Status: 503));
        Exchange[] calls = [retail, bulk, failed];
        // All three actual handlers have entered, and none can send a body yet.
        await Task.WhenAll(calls.Select(c => c.Until("handler-entered")));
        http.Check(4, active: 3); // One previous request, three handlers still waiting.
        foreach (var call in calls) call.Decide();
        await retail.Until("handler-aborted");
        await retail.Until("cleanup-entered");
        Require(!bulk.Run.IsCompleted && !failed.Run.IsCompleted, "A stop crossed request boundaries");
        bulk.Send();
        failed.Send();
        await Task.WhenAll(calls.Select(c => c.Until("cleanup-entered")));
        // All client HTTP tasks have ended. None may detach its server's cleanup.
        await Task.WhenAll(retail.Until("client-canceled"), bulk.Until("client-response"), failed.Until("client-failed"));
        http.Check(4);
        Require(calls.All(c => !c.Run.IsCompleted), "Run escaped pending server cleanup");
        failed.Release();
        var error = await failed.Finish();
        Check(error, null, "failed");
        Require(error.Report.Events.Single(e => e.Kind == "failed").Error!.Contains("503"), "Lost HTTP status");
        bulk.Release();
        Check(await bulk.Finish(), 242, "ok", 21);
        Require(!retail.Run.IsCompleted, "Canceled invocation detached the supplier");
        retail.Release();
        var canceled = await retail.Finish();
        Check(canceled, 48, "canceled", requested: true);
        foreach (var kind in new[] { "cancel-request", "client-canceled", "server-canceled" })
            Require(canceled.Trace.Count(e => e == kind) == 1, $"Missing or repeated {kind}");
    }

    private static async Task ResponseWins(QuoteHost host)
    {
        foreach (string cutoff in new[] { "settled", "accepted", "cleanup fault" })
        {
            using var call = new Exchange(host, 3);
            call.Send();
            if (cutoff == "settled")
            {
                call.Release();
                await call.Until("remote-ok");
                call.Decide();
            }
            else
            {
                await call.Until("client-response");
                await call.Until("cleanup-entered");
                call.Decide();
                await call.Until("cancel-request");
                Require(!call.Run.IsCompleted, "Stop discarded an accepted response before cleanup");
                if (cutoff == "cleanup fault") call.FailCleanup();
                else call.Release();
            }
            var quote = await call.Finish();
            if (cutoff == "cleanup fault")
            {
                Check(quote, 36, "failed", requested: true);
                Require(quote.Trace.Contains("cleanup-failed") && quote.Report.Events.Single(e =>
                    e.Kind == "failed").Error?.Contains("cleanup fault") == true, "Lost cleanup failure");
            }
            else Check(quote, 36, "ok", 13, requested: cutoff == "accepted");
            Require(!quote.Trace.Any(e => e is "server-canceled" or "client-canceled"),
                "Accepted body mislabeled as canceled");
        }
    }

    private static async Task InvalidReplies(QuoteHost host)
    {
        const string valid = """{"rate":17}""";
        foreach (var reply in new[] {
            new Reply(valid, ContentType: "text/plain"), new Reply("""{"rate":-1}"""),
            new Reply("""{"rate":2147483648}"""), new Reply("""{"rate":13,"rate":14}"""),
            new Reply("""{"rate":"13"}"""), new Reply("""{"rate":13,"more":0}"""),
            new Reply("{"), new Reply(valid.PadRight(1025))
        })
        {
            using var call = new Exchange(host, 2, reply: reply);
            call.Send();
            call.Release();
            await call.Until("remote-failed");
            call.Decide();
            Check(await call.Finish(), 24, "failed");
        }

        // A valid boundary response must still work after the rejected requests.
        using var boundary = new Exchange(host, 10, reply: new Reply(valid.PadRight(1024)));
        boundary.Send();
        boundary.Release();
        boundary.Decide();
        Check(await boundary.Finish(), 180, "ok", 17);
    }

    private static async Task Shutdown(QuoteHost host)
    {
        using var call = new Exchange(host, 14);
        call.Decide();
        call.Send();
        await call.Until("client-response");
        await call.Until("cleanup-entered");
        var closing = host.DisposeAsync().AsTask();
        try
        {
            await host.RunAsync(1).WaitAsync(Timeout);
            throw new InvalidDataException("Admitted another quote after shutdown began");
        }
        catch (ObjectDisposedException) { }
        Require(!closing.IsCompleted, "Shutdown detached admitted supplier work");
        call.Release();
        Check(await call.Finish(), 196, "ok", 13);
        await closing.WaitAsync(Timeout);
    }
}
