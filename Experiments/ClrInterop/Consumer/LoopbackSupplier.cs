// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net;

namespace ClrInterop;

internal sealed class LoopbackSupplier : IAsyncDisposable
{
    private readonly WebApplication server;
    private int requests;

    public int Requests => Volatile.Read(ref requests);
    public HttpClient Client { get; }

    private LoopbackSupplier(WebApplication server)
    {
        this.server = server;
        Client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseHeadersLength = 8,
            MaxResponseDrainSize = 0
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public static async Task<LoopbackSupplier> StartAsync(Func<int, HttpContext, Task>? respond = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var server = builder.Build();
        var supplier = new LoopbackSupplier(server);
        server.MapGet("/rates/{units:int}", async (int units, HttpContext context) =>
        {
            Interlocked.Increment(ref supplier.requests);
            await (respond ?? Reply)(units, context);
        });
        try
        {
            await server.StartAsync();
            supplier.Client.BaseAddress = new Uri(server.Urls.Single());
            return supplier;
        }
        catch
        {
            supplier.Client.Dispose();
            await server.DisposeAsync();
            throw;
        }
    }

    internal static Task Reply(int units, HttpContext context) =>
        context.Response.WriteAsJsonAsync(new { rate = units < 20 ? 13 : 11 }, context.RequestAborted);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        try { await server.StopAsync(); }
        finally { await server.DisposeAsync(); }
    }
}
