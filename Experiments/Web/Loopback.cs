// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Monad.Web;

internal static class Loopback
{
    private const int BodyLimit = 64 * 1024;
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 1
    };

    internal static WebApplication Create(int port, int inputCount,
        Func<Dictionary<string, int>, CancellationToken, Task<IResult>> run)
    {
        // No command line, launch profile or appsettings endpoints supplement this listener.
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.Host.UseConsoleLifetime();
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.Limits.MaxRequestBodySize = BodyLimit;
        });
        var server = builder.Build();
        server.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        server.MapPost("/run", async (HttpRequest request, CancellationToken aborted) =>
        {
            if (request.ContentLength > BodyLimit)
            {
                // Kestrel cannot drain a body above its limit. Do not advertise reuse.
                request.HttpContext.Response.Headers.Connection = "close";
                return Results.Problem("Maximum body size is 64 KiB.", statusCode: 413);
            }
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
                !string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
                type.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
                request.Headers.ContainsKey("Content-Encoding"))
                return Results.Problem("Expected uncompressed UTF-8 application/json.", statusCode: 415);

            Dictionary<string, int>? values;
            try
            {
                values = await JsonSerializer.DeserializeAsync<Dictionary<string, int>>(request.Body, Strict, aborted);
            }
            catch (BadHttpRequestException error)
            {
                return Results.Problem("Could not read request body.", statusCode: error.StatusCode);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                return Results.Problem("Expected a flat JSON object with unique signed integer inputs.", statusCode: 400);
            }
            if (values == null || values.Count != inputCount || request.QueryString.HasValue)
                return Results.Problem("Supply exactly the declared inputs in the request body.", statusCode: 400);
            aborted.ThrowIfCancellationRequested();
            return await run(values, aborted);
        });
        return server;
    }

    internal static async Task Listen(WebApplication server, Stream? owner = null)
    {
        await server.StartAsync();
        Console.WriteLine($"Listening on {server.Urls.Single()}");
        var stopped = server.WaitForShutdownAsync();
        if (owner != null)
        {
            // Losing the task, even without a signal, closes its private
            // pipe. Any further byte also requests the ordinary graceful stop.
            var closed = Task.Run(() =>
            {
                try { owner.ReadByte(); }
                catch (IOException) { }
            });
            if (await Task.WhenAny(stopped, closed) == closed)
                server.Lifetime.StopApplication();
        }
        await stopped;
    }
}
