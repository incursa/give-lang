// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Http;

internal static class AsyncExchangeChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(1);
    private const string Inspect = "Example.InspectOnce";

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("Async HTTP: " + reason);
    }

    private static async Task<T> Error<T>(Task work) where T : Exception
    {
        try { await work.WaitAsync(Limit); }
        catch (T error) when (work.IsCompleted) { return error; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }

    internal static async Task Run(EntryPackage app, EntryPackage extra, Grant[] grants)
    {
        foreach (bool strict in new[] { false, true })
        {
            await Client(grants, strict);
            await QueuedFields(grants, strict);
            await Immediate(app, extra, grants, strict);
            await Body(app, grants, strict, timeout: false);
            await Body(app, grants, strict, timeout: true);
        }
        Console.WriteLine("PASS HTTP typed async client, queued snapshots, two-send limit, body drain and deadlines");
    }

    private static async Task Client(Grant[] grants, bool strict)
    {
        using var transport = new Fake();
        var host = new HttpHost(transport, grants, Limit);
        var none = new HttpHost(transport, [], Limit);
        await Error<InvalidDataException>(none.GetAsync("source", 1, fullyChecked: strict));
        await Error<UnauthorizedAccessException>(host.GetAsync(grants[0].Destination.AbsoluteUri, 1,
            fullyChecked: strict));
        await Error<UnauthorizedAccessException>(host.PostAsync("source", [], 1, fullyChecked: strict));
        await Error<ArgumentException>(host.SendAsync(HttpMethod.Patch, "settings", 1,
            mediaType: "text/plain", fullyChecked: strict));
        await Error<InvalidDataException>(host.SendWithHeadersAsync(HttpMethod.Get, "source",
            [new("Host", "other.invalid")], 1, fullyChecked: strict));
        var invalid = await Error<Exception>(host.SendAsync(HttpMethod.Get, "source", 1, [],
            fullyChecked: strict));
        Check(ScalarRunner.Classify(invalid) == ScalarFailure.Contract, "Give request contract bypassed");
        await Error<InvalidDataException>(host.PostAsync("inbox", new byte[(1 << 20) + 1], 0,
            fullyChecked: strict));
        var stop = new CancellationToken(canceled: true);
        var pre = await Error<OperationCanceledException>(host.SendWithHeadersAsync(HttpMethod.Get,
            "source", [new("X", "bad\nvalue")], 0, token: stop, fullyChecked: strict));
        Check(pre.CancellationToken == stop && transport.Sent.Count == 0, "preflight or cancellation");

        transport.Queue(404, [0xef, 0xbb, 0xbf, 0]);
        var text = await host.GetTextAsync("greeting", 4, fullyChecked: strict);
        Check(text.Fields.Count == 4 && text.Fields["status"] is 404 && text.Fields["success"] is false &&
            text.Fields["body"] is "\uFEFF\0" && HttpHost.ResponseHeaders(text).Count == 0, "text error body");
        transport.Queue(200, [0xc0, 0xaf]);
        await Error<InvalidDataException>(host.GetTextAsync("greeting", 2, fullyChecked: strict));
        var large = transport.Fragment([1, 2, 3, 4]);
        await Error<InvalidDataException>(host.GetAsync("source", 2, fullyChecked: strict));
        Check(large.Closed && large.Calls == 3, "body limit and disposal");

        transport.Queue(204, []);
        var noneSent = await host.SendAsync(HttpMethod.Delete, "inbox", 0, fullyChecked: strict);
        Check(noneSent.Fields["status"] is 204 && transport.Sent.Last().Body == null, "omitted content");
        transport.Queue(201, []);
        var empty = await host.SendAsync(HttpMethod.Patch, "settings", 0, [], fullyChecked: strict);
        Check(empty.Fields["success"] is true && transport.Sent.Last().Body is { Length: 0 } &&
            transport.Sent.Last().Kind == "application/octet-stream", "empty binary content");

        var lost = new HttpRequestException("POST dispatched, reply lost");
        transport.Replies.Enqueue(_ => throw lost);
        var failure = await Error<HttpRequestException>(host.PostAsync("inbox", [7], 0, fullyChecked: strict));
        Check(failure == lost && transport.Sent.Count == 6 && transport.Sent.Last().Method == HttpMethod.Post &&
            transport.Replies.Count == 0 && !transport.Closed, "POST fault, retry or transport disposal");
    }

    // A byte buffer and a lazily enumerated header list both change while
    // the first exchange still owns the receiver.
    private static async Task QueuedFields(Grant[] grants, bool strict)
    {
        const string url = "https://api.example.invalid:8443/write?q=1";
        using var transport = new Fake();
        var host = new HttpHost(transport, grants, Limit,
            [new OriginGrant(HttpMethod.Patch, new Uri("https://api.example.invalid:8443"))]);
        var effects = new EffectDomain();
        var held = new HeldBody();
        var first = new Counted(held);
        transport.Replies.Enqueue(_ => first);
        byte[] responseBytes = [255, 0];
        HttpResponseMessage Reply()
        {
            var reply = new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new ByteArrayContent(responseBytes) };
            reply.Headers.TryAddWithoutValidation("Set-Cookie", new[] { "first=a,b", "second=2" });
            reply.Headers.TryAddWithoutValidation("X-Empty", "");
            return reply;
        }
        transport.Replies.Enqueue(_ => {
            Check(held.Closed && first.Disposals == 1, "next send before disposal");
            return Reply();
        });
        int enumerations = 0;
        var headers = new List<KeyValuePair<string, string>> { new("X-Tag", "A"), new("x-tag", "B") };
        IEnumerable<KeyValuePair<string, string>> Fields()
        {
            enumerations++;
            foreach (var field in headers) yield return field;
        }
        byte[] body = [1, 2];
        var log = new AsyncEntryLog();
        var get = host.GetAsync("source", 0, effects: effects, fullyChecked: strict);
        Task<PublishedRecord> queued;
        try
        {
            await held.Entered.Task.WaitAsync(Limit);
            queued = host.SendWithHeadersAsync(HttpMethod.Patch, url, Fields(), 2, body, "text/plain",
                effects: effects, fullyChecked: strict, log: log);
            Check(!get.IsCompleted && !queued.IsCompleted && effects.Scope("http").Waiting == 1 &&
                transport.Sent.Count == 1 && enumerations == 1, "caller did not return during queue wait");
            body[0] = 9;
            headers.Clear();
        }
        finally { held.Release.TrySetResult(); }
        var ok = await get.WaitAsync(Limit);
        var result = await queued.WaitAsync(Limit);
        var request = transport.Sent.Last();
        Check(ok.Fields["status"] is 200 && log.Read().Finished && transport.Sent.Count == 2 &&
            request.Method == HttpMethod.Patch && request.Uri.AbsoluteUri == url && request.Kind == "text/plain" &&
            request.Body is [1, 2] && enumerations == 1 && transport.LastHeaders["X-Tag"].SequenceEqual(["A", "B"]),
            "mutated caller input or extra send");
        transport.Replies.Enqueue(_ => Reply());
        var reference = host.SendWithHeaders(HttpMethod.Patch, url, [new("X-Tag", "A"), new("X-Tag", "B")],
            2, [1, 2], "text/plain");
        responseBytes[0] = 0;
        Check(result.Type == reference.Type && result.Fields.Count == 4 && result.Fields["status"] is 409 &&
            result.Fields["success"] is false && result.Fields["body"] is byte[] and [255, 0] &&
            HttpHost.ResponseHeaders(result).SequenceEqual(HttpHost.ResponseHeaders(reference)) &&
            HttpHost.ResponseHeaders(result).Count(h => h.Key == "Set-Cookie") == 2, "owned response fields");
    }

    private static async Task Immediate(EntryPackage app, EntryPackage extra, Grant[] grants, bool strict)
    {
        using var transport = new Fake();
        var none = new HttpHost(transport, [], Limit);
        await Error<InvalidDataException>(none.RunAsync(app, Inspect, [], strict));
        Check(transport.Sent.Count == 0, "ungranted transport");

        var host = new HttpHost(transport, grants, Limit);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var pre = await Error<OperationCanceledException>(host.RunAsync(app, Inspect, [], strict, stop.Token));
        Check(pre.CancellationToken == stop.Token && transport.Sent.Count == 0, "pre-cancellation");
        Check(await host.RunAsync(app, "Example.Copy", [false], strict) is 0 && transport.Sent.Count == 0,
            "untaken requests");
        foreach (int status in new[] { 200, 404, 503 })
        {
            transport.Queue(status, [1, 2, 3]);
            var expected = host.Run(app, Inspect, [], strict);
            transport.Queue(status, [1, 2, 3]);
            Check(expected.Equals(await host.RunAsync(app, Inspect, [], strict)), "status or length changed");
        }
        transport.Queue(200, []);
        transport.Queue(200, []);
        int before = transport.Sent.Count;
        var budget = await Error<InvalidOperationException>(host.RunAsync(extra, "Give.Http.Three", [], strict));
        Check(budget.Message.Contains("budget", StringComparison.Ordinal) && transport.Sent.Count == before + 2,
            "third exchange escaped");

        foreach (long? declared in new long?[] { null, 130, 1 })
        {
            var bytes = new byte[129];
            if (declared == 1) bytes = [1, 2];
            var direct = transport.Fragment(bytes, declared);
            Exception? expected = null;
            try { host.Run(app, Inspect, [], strict); }
            catch (InvalidDataException error) { expected = error; }
            var pending = transport.Fragment(bytes, declared);
            var actual = await Error<InvalidDataException>(host.RunAsync(app, Inspect, [], strict));
            Check(direct.Closed && pending.Closed && direct.Calls == pending.Calls && expected?.Message == actual.Message,
                "invalid response length or disposal");
        }

        var packet = new byte[] { 0xa1, 0x2b };
        transport.Queue(200, packet);
        transport.Queue(201, []);
        var original = (byte[])host.Run(extra, "Give.Http.Legacy", [], strict);
        transport.Queue(200, packet);
        transport.Queue(201, []);
        var copied = (byte[])await host.RunAsync(extra, "Give.Http.Legacy", [], strict);
        Check(original.SequenceEqual(copied) && transport.Sent.Last().Body!.SequenceEqual(packet),
            "legacy fetch and submit");
        Check(!transport.Closed && transport.Replies.Count == 0, "transport ownership");
    }

    // The stream acknowledges cancellation but does not return until released.
    // No delay is used to infer progress. Each deadline assertion waits on the
    // actual token or request and has a separate, longer hang guard.
    private static async Task Body(EntryPackage app, Grant[] grants, bool strict, bool timeout)
    {
        using var transport = new Fake();
        var independent = new HttpHost(transport, grants, Limit);
        var expiring = new HttpHost(transport, grants, Deadline);
        var effects = new EffectDomain();
        using var caller = new CancellationTokenSource();
        var body = new HeldBody();
        var response = new Counted(body);
        transport.Replies.Enqueue(_ => response);
        var log = new AsyncEntryLog();
        var request = (timeout ? expiring : independent).RunAsync(app, "Example.Copy", [true],
            strict, caller.Token, effects, log);
        await body.Entered.Task.WaitAsync(Limit);
        Check(!request.IsCompleted && transport.Sent.Count == 1 && response.Disposals == 0, "body not held");

        if (!timeout)
        {
            var queued = new AsyncEntryLog();
            var expired = expiring.RunAsync(app, Inspect, [], strict, effects: effects, log: queued);
            var typed = expiring.GetAsync("source", 1, effects: effects, fullyChecked: strict);
            var reason = await Error<TimeoutException>(expired);
            var typedReason = await Error<TimeoutException>(typed);
            Check(reason.InnerException is OperationCanceledException && typedReason.InnerException is OperationCanceledException &&
                queued.Read().Events.All(e => e.Phase != "started") && queued.Read().Finished &&
                transport.Sent.Count == 1 && !request.IsCompleted, "deadline missed queue wait");
            caller.Cancel();
        }
        await body.Canceled.Task.WaitAsync(Limit);
        Check(!request.IsCompleted && !log.Read().Finished && response.Disposals == 0, "cleanup abandoned");

        transport.Replies.Enqueue(_ => {
            Check(response.Disposals == 1 && body.Closed, "receiver released before response disposal");
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([7]) };
        });
        var next = independent.RunAsync(app, Inspect, [], strict, effects: effects);
        Check(!next.IsCompleted && transport.Sent.Count == 1, "cancellation released the receiver early");
        body.Release.SetResult();
        if (timeout)
        {
            var expired = await Error<TimeoutException>(request);
            Check(expired.InnerException is OperationCanceledException && !caller.IsCancellationRequested,
                "deadline escaped as caller cancellation");
        }
        else
        {
            var canceled = await Error<OperationCanceledException>(request);
            Check(canceled.CancellationToken == caller.Token && request.IsCanceled, "caller token lost");
        }
        Check(await next.WaitAsync(Limit) is 201, "next request did not progress");
        Check(response.Disposals == 1 && body.Closed && body.Reads == 1 && !transport.Closed &&
            transport.Sent.Count == 2 && transport.Sent.All(s => s.Method == HttpMethod.Get),
            "abandoned body, unexpected write or extra send");
        var final = log.Read();
        Check(final.Finished && !final.Truncated && final.Events.Last().Phase == "canceled" &&
            final.Events.Count(e => e.Phase == "started") == 1, "missing drain evidence");
    }

    private sealed class Counted : HttpResponseMessage
    {
        public int Disposals;
        public Counted(HeldBody body) : base(HttpStatusCode.OK) => Content = new StreamContent(body);
        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref Disposals);
            base.Dispose(disposing);
        }
    }

    private sealed class HeldBody : MemoryStream
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanSeek => false;
        public bool Closed;
        public int Reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Reads++;
            using var registration = token.Register(() => Canceled.TrySetResult());
            Entered.SetResult();
            await Release.Task.WaitAsync(Limit).ConfigureAwait(false);
            return 0; // non-cooperating late reply
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }
}
