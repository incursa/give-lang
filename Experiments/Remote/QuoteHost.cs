// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Net;
using Monad.Apps;

namespace Monad.Remote;

public sealed record Quote(Report Report, string[] Trace);
public sealed record Reply(string Body = """{"rate":13}""", int Status = 200, string ContentType = "application/json");

/// <summary>In-process test controls. Observers can be called concurrently and should return promptly.</summary>
public sealed record Probe(Func<Task>? NumberReady = null, Func<CancellationToken, Task>? SupplierReady = null,
    Func<Task>? Cleanup = null, Action<string>? Observe = null, Reply? Response = null);

public sealed class QuoteHost : IAsyncDisposable
{
    private readonly WebApplication server;
    private readonly HttpClient client;
    private readonly Package app;
    private readonly Func<int, int, int, int> eval;
    private readonly ConcurrentDictionary<Guid, Exchange> reservations = new();
    private readonly object gate = new();
    private readonly TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int running;
    private Task? closing;

    private QuoteHost(WebApplication server, Package app, byte[] cil)
    {
        this.server = server;
        this.app = app;
        eval = Package.Load(cil);
        client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            MaxResponseHeadersLength = 8
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 1024
        };
    }

    public static async Task<QuoteHost> StartAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "samples", "slow-quote.msf");
        var (app, cil, _, _) = Package.Compile(path);
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var server = builder.Build();
        var host = new QuoteHost(server, app, cil);
        server.MapGet("/rate/{id:guid}", async (Guid id, HttpContext context) =>
        {
            // Exactly one party consumes the reservation. A late arrival cannot
            // start supplier work after the client has closed admission.
            if (!host.reservations.TryRemove(id, out var call))
            {
                context.Response.StatusCode = 404;
                return;
            }
            await call.Serve(context);
        });
        try
        {
            await server.StartAsync();
            host.client.BaseAddress = new Uri(server.Urls.Single());
            return host;
        }
        catch
        {
            host.client.Dispose();
            await server.DisposeAsync();
            throw;
        }
    }

    public async Task<Quote> RunAsync(int number, int maxReads = 256, Probe? probe = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing != null, this);
            running++;
        }
        try
        {
            var values = app.Manifest.Inputs.ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal);
            values["number"] = number;
            var trace = new ConcurrentQueue<string>();
            Exception? observerError = null;
            void Mark(string name)
            {
                trace.Enqueue(name);
                try { probe?.Observe?.Invoke(name); }
                catch (Exception error) { Interlocked.CompareExchange(ref observerError, error, null); }
            }

            void Record(Transition e)
            {
                if (e.Kind is "publish" or "cancel-request" or "drain") Mark(e.Kind);
                else if (e.Resource is "number" or "remote") Mark($"{e.Resource}-{e.Kind}");
            }

            async Task<int> Read(Input input, int value, CancellationToken stop)
            {
                if (input.Name == "number")
                {
                    await (probe?.NumberReady?.Invoke() ?? Task.Delay(input.DelayMs, stop));
                    return value;
                }
                if (input.Name != "remote") throw new InvalidDataException("Unexpected supplier input.");
                var exchange = new Exchange(input.DelayMs, probe, Mark);
                return await exchange.Fetch(client, reservations, stop);
            }

            var report = await Runtime.Run(app.Graph, app.Manifest, eval, values, new(MaxReads: maxReads), Record, Read);
            if (observerError != null) throw new InvalidOperationException("Trace observer failed.", observerError);
            return new(report, trace.ToArray());
        }
        finally
        {
            lock (gate)
            {
                if (--running == 0 && closing != null) idle.TrySetResult();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new(closing ??= Close());
    }

    private async Task Close()
    {
        if (running != 0) await idle.Task;
        client.Dispose();
        try { await server.StopAsync(); }
        finally { await server.DisposeAsync(); }
    }
}
