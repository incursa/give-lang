// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text;

namespace Monad.DataRemote;

// Only tests replace supplier timing, cleanup and reply bytes.
internal sealed record Fixture(Func<CancellationToken, Task>? Ready = null, Func<Task>? Cleanup = null,
    byte[]? Body = null, int Status = 200, string ContentType = "text/plain; charset=utf-8");

/// <summary>One loopback endpoint for the single rate read in one quote invocation.</summary>
internal sealed class Supplier : IAsyncDisposable
{
    private const int MaxBytes = 11; // Longest canonical signed i32 in UTF-8.
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly TaskCompletionSource<string?> settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WebApplication server;
    private readonly Fixture fixture;
    private readonly Action<string> mark;
    private readonly string path = $"/rate/{Guid.NewGuid():N}";
    private int admission;
    private const int Open = 0, Claimed = 1, Closed = 2;

    private Supplier(WebApplication server, Fixture fixture, Action<string> mark)
    {
        this.server = server;
        this.fixture = fixture;
        this.mark = mark;
    }

    internal static async Task<Supplier> StartAsync(Action<string> mark, Fixture? fixture = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var supplier = new Supplier(app, fixture ?? new(), mark);
        app.MapGet(supplier.path, supplier.Serve);
        try
        {
            await app.StartAsync();
            return supplier;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task Serve(HttpContext context)
    {
        if (Interlocked.CompareExchange(ref admission, Claimed, Open) != Open)
        {
            context.Response.StatusCode = 404;
            return;
        }

        var abort = context.RequestAborted;
        string? failure = null;
        try
        {
            mark("server-start");
            context.Response.StatusCode = fixture.Status;
            context.Response.ContentType = fixture.ContentType;
            // Headers acknowledge admission. The rate is produced asynchronously afterwards.
            await context.Response.Body.FlushAsync(abort);
            await (fixture.Ready?.Invoke(abort) ?? Task.Delay(900, abort));
            await context.Response.Body.WriteAsync(fixture.Body ?? "13"u8.ToArray(), abort);
            await context.Response.CompleteAsync();
        }
        catch (OperationCanceledException ex) when (abort.IsCancellationRequested && ex.CancellationToken == abort)
        {
            mark("server-canceled");
        }
        catch (Exception error)
        {
            failure = $"supplier: {error.Message}";
            mark("server-failed");
        }
        finally
        {
            try
            {
                if (fixture.Cleanup != null) await fixture.Cleanup();
            }
            catch (Exception error)
            {
                failure = (failure == null ? "" : failure + "; ") + $"cleanup: {error.Message}";
                mark("cleanup-failed");
            }
            mark("server-drain");
            settled.SetResult(failure);
        }
    }

    internal async Task<string> ReadAsync(string resource, CancellationToken stop)
    {
        if (resource != "rate") throw new InvalidDataException("Only input.rate is available.");
        stop.ThrowIfCancellationRequested();
        string? value = null;
        Exception? failure = null;
        try
        {
            value = await Fetch(stop);
            mark("client-response");
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested && ex.CancellationToken == stop)
        {
            failure = ex;
            mark("client-canceled");
        }
        catch (Exception error)
        {
            failure = new InvalidDataException($"HTTP rate: {error.Message}", error);
            mark("client-failed");
        }

        // A canceled HTTP exchange alone cannot settle an admitted supplier. If the
        // handler never claimed this request, close admission before returning.
        if (Interlocked.CompareExchange(ref admission, Closed, Open) == Open)
            mark("unclaimed");
        else if (await settled.Task is { } error)
            throw new InvalidDataException(failure == null ? error : $"{failure.Message}; {error}", failure);

        if (failure is OperationCanceledException) throw new OperationCanceledException(stop);
        if (failure != null) throw failure;
        return value!;
    }

    private async Task<string> Fetch(CancellationToken stop)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            MaxResponseHeadersLength = 8, MaxResponseDrainSize = 0
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        mark("client-send");
        // Source is immediately available. Even if demand is withdrawn in the same
        // scheduler turn, allow bounded admission, then interrupt the pending body.
        using var response = await client.GetAsync(server.Urls.Single() + path,
            HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        var type = response.Content.Headers.ContentType;
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(type?.MediaType, "text/plain", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(type?.CharSet?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase) ||
            response.Content.Headers.ContentEncoding.Count != 0)
            throw new InvalidDataException($"Expected HTTP 200 and UTF-8 text, got {(int)response.StatusCode}.");
        using var body = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, stop);
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(body.Token);
            var bytes = new byte[MaxBytes + 1];
            var reading = stream.ReadAtLeastAsync(bytes, bytes.Length, false, body.Token);
            if (!reading.IsCompleted) mark("client-reading");
            int size = await reading;
            if (size is 0 or > MaxBytes) throw new InvalidDataException("Expected 1..11 rate bytes.");
            return Utf8.GetString(bytes, 0, size);
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == body.Token &&
            stop.IsCancellationRequested && !deadline.IsCancellationRequested)
        {
            throw new OperationCanceledException(stop);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await server.StopAsync(); }
        finally { await server.DisposeAsync(); }
    }
}
