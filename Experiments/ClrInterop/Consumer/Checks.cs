// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using Acme;

namespace ClrInterop;

internal static class Checks
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private const string Valid = """{"rate":13}""";

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static async Task<T> Reject<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    public static async Task Run()
    {
        await Json();
        await Prices();
        await Pair(serial: false);
        await Pair(serial: true);
        await Errors();
        await Interrupt(deadline: false);
        await Interrupt(deadline: true);
        Console.WriteLine("PASS JSON, HTTP, shared demand, overlap, serial gates, failure, bounds, cancellation and deadline");
    }

    private static async Task Json()
    {
        Require(Quotes.PriceJson(4, "pending", _ => throw new Exception("Unexpected parse")) == 48, "Retail");
        Require(Quotes.PriceJson(10, Valid, RateJson.Parse) == Program.DirectPrice(10, Valid), "JSON baseline");
        Require(Quotes.PriceJson(10, Valid, _ => 8) == 90, "Per-call parser ignored");
        foreach (var bad in new[]
        {
            "", "null", "[]", "{}", "{", Valid + Valid, """{"Rate":13}""", """{"rate":"13"}""",
            """{"rate":13.0}""", """{"rate":13e0}""", """{"rate":-1}""", """{"rate":2147483648}""",
            """{"rate":1,"rate":13}""", """{"rate":1,"\u0072ate":13}""", """{"rate":13,"other":1}""",
            """{"rate":null}""", """{"rate":{}}""", Valid.PadRight(RateJson.MaxBytes + 1)
        })
            await Reject<InvalidDataException>(() => Task.FromResult(Quotes.PriceJson(10, bad, RateJson.Parse)));
    }

    private static async Task Prices()
    {
        await using var host = await LoopbackSupplier.StartAsync();
        var rates = new RateClient(host.Client, Deadline);
        int retail = await Quotes.Price(4, RateJson.Parse, rates.Fetch, default);
        Require(retail == 48 && host.Requests == 0, "Retail requested a supplier rate");
        int bulk = await Quotes.Price(10, RateJson.Parse, rates.Fetch, default);
        Require(bulk == 140 && host.Requests == 1, "Bulk request");
        int shared = await Quotes.Shared(10, RateJson.Parse, rates.Fetch, default);
        Require(shared == 294 && host.Requests == 2, "Expected one read for both prices");
        Require(await Quotes.Shared(4, RateJson.Parse, rates.Fetch, default) == 108 && host.Requests == 2,
            "Two retail orders requested a rate");
        // Simultaneous calls share a transport but retain their own delegates and values.
        var results = await Task.WhenAll(
            Quotes.Price(10, _ => 5, rates.Fetch, default),
            Quotes.Price(20, RateJson.Parse, rates.Fetch, default));
        Require(results.SequenceEqual([60, 240]) && host.Requests == 4, "Cross-invocation state");

        var canceled = new CancellationToken(true);
        await Reject<OperationCanceledException>(() => Quotes.Price(10, RateJson.Parse,
            (_, _) => throw new InvalidOperationException("Pre-canceled callback ran"), canceled));
        Require(host.Requests == 4, "Pre-canceled call admitted a request");
    }

    private static async Task Pair(bool serial)
    {
        var first = Gate();
        var second = Gate();
        var release = Gate();
        await using var host = await LoopbackSupplier.StartAsync(async (units, context) =>
        {
            if (units == 10)
            {
                first.SetResult();
                await release.Task.WaitAsync(Watchdog, context.RequestAborted);
            }
            else second.SetResult();
            await LoopbackSupplier.Reply(units, context);
        });
        var rates = new RateClient(host.Client, Deadline);
        bool firstReturned = false;
        async Task<string> Fetch(int units, CancellationToken token)
        {
            if (serial && units == 20) Require(Volatile.Read(ref firstReturned), "Early serial admission");
            string body = await rates.Fetch(units, token);
            if (units == 10) Volatile.Write(ref firstReturned, true);
            return body;
        }
        var run = serial
            ? Quotes.SerialPair(10, 20, RateJson.Parse, Fetch, default)
            : Quotes.Pair(10, 20, RateJson.Parse, Fetch, default);
        try
        {
            await first.Task.WaitAsync(Watchdog);
            if (serial) Require(!second.Task.IsCompleted, "Serial calls overlapped");
            else await second.Task.WaitAsync(Watchdog);
            Require(!run.IsCompleted, "Returned before the held rate");
        }
        finally { release.TrySetResult(); }
        Require(await run == 24 && host.Requests == 2, "Expected rates 13 and 11");
    }

    private static async Task Errors()
    {
        await using var host = await LoopbackSupplier.StartAsync(async (units, context) =>
        {
            var reply = context.Response;
            reply.ContentType = "application/json";
            switch (units)
            {
                case 10: reply.StatusCode = 503; break;
                case 11: await reply.WriteAsync("""{"rate":false}"""); break;
                case 12: reply.ContentType = "text/plain"; await reply.WriteAsync(Valid); break;
                case 13: await reply.Body.WriteAsync(new byte[] { 0xff }); break;
                case 14: await reply.WriteAsync(Valid.PadRight(RateJson.MaxBytes)); break;
                case 15:
                case 16:
                    if (units == 15) reply.ContentLength = RateJson.MaxBytes + 1;
                    await reply.Body.FlushAsync();
                    await reply.WriteAsync(Valid.PadRight(RateJson.MaxBytes + 1));
                    break;
                case 17: reply.Redirect("/rates/20"); break;
                default: await LoopbackSupplier.Reply(units, context); break;
            }
        });
        var rates = new RateClient(host.Client, Deadline);
        var error = await Reject<HttpRequestException>(() => Quotes.SerialPair(10, 20, RateJson.Parse, rates.Fetch, default));
        Require(error.StatusCode == HttpStatusCode.ServiceUnavailable && host.Requests == 1, "Successor ran after HTTP fault");
        await Reject<InvalidDataException>(() => Quotes.SerialPair(11, 20, RateJson.Parse, rates.Fetch, default));
        Require(host.Requests == 2, "Successor ran after parse failure");
        await Reject<HttpRequestException>(() => Quotes.Pair(10, 20, RateJson.Parse, rates.Fetch, default));
        Require(host.Requests == 4, "Independent supplier suppressed by sibling failure");

        foreach (int count in new[] { 12, 13, 15, 16 })
            await Reject<InvalidDataException>(() => Quotes.Price(count, RateJson.Parse, rates.Fetch, default));
        var redirect = await Reject<HttpRequestException>(() => Quotes.Price(17, RateJson.Parse, rates.Fetch, default));
        Require(redirect.StatusCode == HttpStatusCode.Found, "Followed redirect");
        Require(await Quotes.Price(14, RateJson.Parse, rates.Fetch, default) == 196, "Rejected exact body limit");
    }

    private static async Task Interrupt(bool deadline)
    {
        var entered = Gate();
        var disconnected = Gate();
        await using var host = await LoopbackSupplier.StartAsync(async (_, context) =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.Body.FlushAsync();
            entered.SetResult();
            var abort = context.RequestAborted;
            try { await Task.Delay(Timeout.Infinite, abort).WaitAsync(Watchdog); }
            catch (OperationCanceledException) when (abort.IsCancellationRequested) { disconnected.SetResult(); }
        });
        using var caller = new CancellationTokenSource();
        var rates = new RateClient(host.Client, deadline ? TimeSpan.FromSeconds(1) : Deadline);
        var pending = Quotes.Price(10, RateJson.Parse, rates.Fetch, caller.Token);
        await entered.Task.WaitAsync(Watchdog);
        if (deadline)
        {
            await Reject<TimeoutException>(() => pending);
            Require(!caller.IsCancellationRequested && pending.IsFaulted, "Deadline canceled the caller");
        }
        else
        {
            caller.Cancel();
            var error = await Reject<OperationCanceledException>(() => pending);
            Require(error.CancellationToken == caller.Token && pending.IsCanceled, "Lost caller token");
        }
        await disconnected.Task.WaitAsync(Watchdog);
    }
}
