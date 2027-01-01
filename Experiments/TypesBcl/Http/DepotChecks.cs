// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Give.Http;

internal static class DepotChecks
{
    private const string Refill = "Depot.Refill";
    private const string Twice = "Example.ReadTwice";
    // Only a hang guard. All state transitions below use explicit signals.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    internal static async Task Run()
    {
        var sources = new[] { "Protocol", "Request", "Headers", "Http", "Example", "Depot" };
        var package = new GivePackage([.. sources.Select(HttpHost.Source)], entries: [Refill, Twice]);
        var app = EntryPackage.Read(package.Model.Write());
        foreach (bool check in new[] { false, true })
        {
            await Decision(app, check, Refill, 42, 201, "GET /items/42", "closed /items/42", "POST /orders 42", "closed /orders");
            await Decision(app, check, Refill, 43, 0, "GET /items/43", "closed /items/43");
            await Decision(app, check, Refill, 44, 503, "GET /items/44", "closed /items/44");
            // No data dependency between these two GETs. Only the ordered claim sequences them.
            await Decision(app, check, Twice, 0, 200201, "GET /source", "closed /source", "GET /greeting", "closed /greeting");
            await Withdraw(app, check);
            await MissingConfirmation(app, check);
            await TypedPost(check);
        }
    }

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Depot: " + why);
    }

    private static async Task Decision(EntryPackage app, bool check, string root, int sku, int expected,
        params string[] events)
    {
        object[] args = root == Twice ? [] : [sku];
        using var reference = new Handler();
        reference.Release.SetResult();
        Require((int)reference.Host().Run(app, root, args, check) == expected, "synchronous " + root);
        reference.Expect(events);

        using var immediate = new Handler();
        immediate.Release.SetResult();
        Require((int)await immediate.Host().RunAsync(app, root, args, check).WaitAsync(Guard) == expected,
            "immediate " + root);
        immediate.Expect(events);

        using var fake = new Handler();
        var log = new AsyncEntryLog();
        var result = fake.Host().RunAsync(app, root, args, check, log: log);
        try
        {
            await fake.Started.Task.WaitAsync(Guard);
            Require(!result.IsCompleted && log.Read().Events.Count(e => e.Phase == "pending") == 1,
                "the caller must get a pending task before the first reply");
            fake.Expect(events[0]);
        }
        finally { fake.Release.TrySetResult(); }
        Require((int)await result.WaitAsync(Guard) == expected, "asynchronous " + root);
        fake.Expect(events);
    }

    private static async Task Canceled(Task task, CancellationToken token)
    {
        try { await task.WaitAsync(Guard); }
        catch (OperationCanceledException e) when (e.CancellationToken == token && token.IsCancellationRequested) { return; }
        throw new InvalidOperationException("Expected the caller's cancellation");
    }

    private static async Task TypedPost(bool check)
    {
        using var fake = new Handler();
        var host = fake.Host();
        var effects = new EffectDomain();
        using var active = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var log = new AsyncEntryLog();
        var first = host.PostAsync("orders", "42"u8.ToArray(), 0, token: active.Token, effects: effects,
            fullyChecked: check, log: log);
        Task<PublishedRecord> next;
        try
        {
            await fake.Started.Task.WaitAsync(Guard);
            Require(!first.IsCompleted && log.Read().Events.Any(e => e.Phase == "pending" &&
                e.Provider == "host.Give.Http.SendV3"), "typed POST should suspend");
            var canceled = host.GetTextAsync("source", 0, token: waiting.Token, effects: effects, fullyChecked: check);
            Require(effects.Scope("http").Waiting == 1, "typed GET did not queue");
            waiting.Cancel();
            await Canceled(canceled, waiting.Token);
            fake.Expect("POST /orders 42");

            byte[] body = "73"u8.ToArray();
            next = host.PostAsync("orders", body, 0, effects: effects, fullyChecked: check);
            body[0] = (byte)'9';
            active.Cancel();
            await fake.Observed.Task.WaitAsync(Guard);
            Require(!first.IsCompleted && !next.IsCompleted && !log.Read().Finished &&
                effects.Scope("http").Waiting == 1, "receiver released during late reply");
            var other = await host.GetTextAsync("greeting", 0, fullyChecked: check).WaitAsync(Guard);
            Require(other.Fields["status"] is 201 && other.Fields["body"] is "", "independent typed GET");
            fake.Expect("POST /orders 42", "GET /greeting", "closed /greeting");
        }
        finally { fake.Release.TrySetResult(); }
        await Canceled(first, active.Token);
        Require(first.IsCanceled && log.Read().Finished && (await next.WaitAsync(Guard)).Fields["status"] is 201,
            "canceled POST or next result");
        fake.Expect("POST /orders 42", "GET /greeting", "closed /greeting", "closed /orders",
            "POST /orders 73", "closed /orders");
    }

    private static async Task Withdraw(EntryPackage app, bool check)
    {
        using var fake = new Handler();
        var host = fake.Host();
        var effects = new EffectDomain();
        var scope = effects.Scope("http");
        using var active = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var log = new AsyncEntryLog();
        var first = host.RunAsync(app, Refill, [42], check, active.Token, effects, log);
        Task<object> successor;
        try
        {
            await fake.Started.Task.WaitAsync(Guard);
            var queued = host.RunAsync(app, Refill, [44], check, waiting.Token, effects);
            Require(scope.Waiting == 1 && !queued.IsCompleted, "second request should be queued");
            waiting.Cancel();
            await Canceled(queued, waiting.Token);
            Require(scope.Waiting == 0, "withdraw queued caller");
            fake.Expect("GET /items/42");

            successor = host.RunAsync(app, Refill, [43], check, effects: effects);
            active.Cancel();
            await fake.Observed.Task.WaitAsync(Guard);
            Require(scope.Waiting == 1 && !successor.IsCompleted && !first.IsCompleted && !log.Read().Finished,
                "keep the claim while a canceled transport drains");
            // An independent default domain must still be able to make progress.
            Require((int)await host.RunAsync(app, Refill, [44], check).WaitAsync(Guard) == 503,
                "unrelated request");
            fake.Expect("GET /items/42", "GET /items/44", "closed /items/44");
        }
        finally { fake.Release.TrySetResult(); }
        await Canceled(first, active.Token);
        Require(log.Read().Finished && fake.LateClosed, "canceled before the late response was disposed");
        Require((int)await successor.WaitAsync(Guard) == 0 && scope.Waiting == 0, "surviving waiter");
        fake.Expect("GET /items/42", "GET /items/44", "closed /items/44", "closed /items/42",
            "GET /items/43", "closed /items/43");
    }

    private static async Task MissingConfirmation(EntryPackage app, bool check)
    {
        foreach (bool sync in new[] { true, false })
        {
            using var fake = new Handler { Lost = new HttpRequestException("Confirmation unavailable") };
            fake.Release.SetResult();
            var host = fake.Host();
            try
            {
                if (sync) host.Run(app, Refill, [42], check);
                else await host.RunAsync(app, Refill, [42], check).WaitAsync(Guard);
                throw new InvalidOperationException("Missing POST confirmation became a result");
            }
            catch (HttpRequestException error) when (error == fake.Lost) { }
            // Dispatch is all this journal proves. No receipt, retry or assertion of remote commit.
            fake.Expect("GET /items/42", "closed /items/42", "POST /orders 42");
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal HttpRequestException? Lost { get; init; }
        private readonly ConcurrentQueue<string> journal = new();
        private bool disposed;
        internal bool LateClosed => journal.Contains("closed /items/42");

        internal HttpHost Host() => new(this, [
            new(Verb.Get, "source", new("https://stock.invalid/source")),
            new(Verb.Get, "greeting", new("https://stock.invalid/greeting")),
            new(Verb.Post, "orders", new("https://stock.invalid/orders"))
        ], TimeSpan.FromMinutes(1), [new OriginGrant(HttpMethod.Get, new("https://stock.invalid"))]);

        internal void Expect(params string[] expected) =>
            Require(!disposed && journal.SequenceEqual(expected), "transport ownership or events: " + string.Join(", ", journal));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var address = request.RequestUri!;
            Require(address.GetLeftPart(UriPartial.Authority) == "https://stock.invalid", "destination");
            string path = address.PathAndQuery;
            string body = request.Content == null ? "" : " " + await request.Content.ReadAsStringAsync(token);
            journal.Enqueue(request.Method + " " + path + body);
            if (Started.TrySetResult())
            {
                using var registration = token.Register(() => Observed.TrySetResult());
                // Observe cancellation but deliberately deliver a late response for disposal.
                await Release.Task.WaitAsync(Guard).ConfigureAwait(false);
            }
            if (request.Method == HttpMethod.Post && Lost != null) throw Lost;
            var (status, text) = path switch
            {
                "/items/42" => (200, "low"),
                "/items/43" => (200, "full"),
                "/items/44" => (503, "low"),
                "/source" => (200, ""),
                "/orders" or "/greeting" => (201, ""),
                _ => throw new InvalidDataException("Unexpected path")
            };
            return new Reply((HttpStatusCode)status, () => journal.Enqueue("closed " + path))
                { Content = new StringContent(text) };
        }

        protected override void Dispose(bool disposing)
        {
            disposed = true;
            base.Dispose(disposing);
        }

        private sealed class Reply(HttpStatusCode status, Action close) : HttpResponseMessage(status)
        {
            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if (disposing) close();
            }
        }
    }
}
