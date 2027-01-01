// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics.Tracing;

namespace Monad.RemoteChecks;

// Independent of the adapter's own trace. This executable makes no other HTTP calls.
internal sealed class HttpEvidence : EventListener
{
    private readonly ConcurrentQueue<(int Port, string Path)> requests = new();
    private int starts, stops;

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName == "RequestStop") Interlocked.Increment(ref stops);
        if (e.EventName != "RequestStart") return;
        Interlocked.Increment(ref starts);
        if (e.Payload is ["http", "127.0.0.1", int port, string path, ..])
            requests.Enqueue((port, path));
    }

    public void Check(int admitted, int active = 0)
    {
        if (starts != admitted || starts - stops != active || requests.Count != admitted)
            throw new InvalidDataException($"Expected {admitted} loopback requests with {active} active. " +
                $"Observed {starts} starts, {stops} stops and {requests.Count} loopback URLs.");
        if (requests.Select(r => r.Port).Distinct().Count() > 1 ||
            requests.Any(r => r.Port <= 0 || !r.Path.StartsWith("/rate/", StringComparison.Ordinal) ||
                !Guid.TryParseExact(r.Path[6..], "D", out _)) ||
            requests.Select(r => r.Path).Distinct().Count() != admitted)
            throw new InvalidDataException("Expected one loopback listener and a distinct rate URL per read.");
    }
}
