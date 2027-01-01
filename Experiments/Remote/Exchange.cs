// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Monad.Remote;

/// <summary>One read, with separate evidence of HTTP delivery and supplier settlement.</summary>
internal sealed class Exchange(int delayMs, Probe? probe, Action<string> mark)
{
    private readonly TaskCompletionSource<string?> drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly JsonSerializerOptions Strict = new() { MaxDepth = 1, AllowDuplicateProperties = false };

    internal async Task Serve(HttpContext context)
    {
        var aborted = context.RequestAborted;
        string? error = null;
        mark("server-start");
        try
        {
            await (probe?.SupplierReady?.Invoke(aborted) ?? Task.Delay(delayMs, aborted));
            var reply = probe?.Response ?? new Reply();
            context.Response.StatusCode = reply.Status;
            context.Response.ContentType = reply.ContentType;
            await context.Response.WriteAsync(reply.Body, aborted);
            await context.Response.CompleteAsync();
        }
        catch (OperationCanceledException ex) when (aborted.IsCancellationRequested && ex.CancellationToken == aborted)
        {
            mark("server-canceled");
        }
        catch (Exception ex)
        {
            error = $"supplier: {ex.Message}";
            mark("server-failed");
            if (!context.Response.HasStarted) context.Response.StatusCode = 500;
        }
        finally
        {
            try
            {
                if (probe?.Cleanup != null) await probe.Cleanup();
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + $"cleanup: {ex.Message}";
                mark("cleanup-failed");
            }
            mark("server-drain");
            drained.SetResult(error);
        }
    }

    internal async Task<int> Fetch(HttpClient client, ConcurrentDictionary<Guid, Exchange> reservations,
        CancellationToken stop)
    {
        var id = Guid.NewGuid();
        if (!reservations.TryAdd(id, this)) throw new InvalidOperationException("Duplicate supplier reservation.");
        int rate = 0;
        Exception? failure = null;
        mark("client-send");
        try
        {
            // ResponseContentRead enforces the client's byte cap even without a Content-Length.
            using var response = await client.GetAsync($"rate/{id}", HttpCompletionOption.ResponseContentRead, stop);
            rate = await Decode(response);
            mark("client-response");
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested && ex.CancellationToken == stop)
        {
            failure = ex;
            mark("client-canceled");
        }
        catch (Exception ex)
        {
            failure = new InvalidDataException($"supplier HTTP: {ex.Message}", ex);
            mark("client-failed");
        }

        // If the server claimed this call, even a canceled HTTP task must join it.
        // A response already accepted is unaffected by a stop during cleanup.
        if (reservations.TryRemove(id, out _)) mark("unclaimed");
        else if (await drained.Task is { } error)
            throw new InvalidDataException(failure == null ? error : $"{failure.Message}; {error}", failure);

        if (failure is OperationCanceledException) throw new OperationCanceledException(stop);
        if (failure != null) throw failure;
        return rate;
    }

    private static async Task<int> Decode(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException($"Unexpected status {(int)response.StatusCode}.");
        var type = response.Content.Headers.ContentType;
        if (!string.Equals(type?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            type?.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
            response.Content.Headers.ContentEncoding.Count != 0)
            throw new InvalidDataException("Expected UTF-8 application/json.");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var fields = JsonSerializer.Deserialize<Dictionary<string, int>>(bytes, Strict);
        if (fields is not { Count: 1 } || !fields.TryGetValue("rate", out int rate) || rate < 0)
            throw new InvalidDataException("Expected a nonnegative integer rate.");
        return rate;
    }
}
