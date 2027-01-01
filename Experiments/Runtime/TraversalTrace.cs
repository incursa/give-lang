// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace Monad.Runtime;

public sealed record TraversalEvent(string Kind, int Ordinal, int Offset, int Length, long Count,
    int Bytes, long StartNs, long EndNs, int Thread);

/// <summary>Opt-in intervals for one synchronous invocation. Capture the scope
/// before forking. Never infer CPU residency from overlapping intervals.</summary>
public sealed class TraversalTrace : IDisposable
{
    private static readonly AsyncLocal<TraversalTrace?> Active = new();
    private readonly TraversalTrace? previous = Active.Value;
    private readonly long origin = Stopwatch.GetTimestamp();
    private readonly List<TraversalEvent> events = [];
    private readonly int limit;
    private bool truncated;
    private TraversalTrace(int limit)
    {
        if (limit is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(limit));
        this.limit = limit;
        Active.Value = this;
    }
    public static TraversalTrace Begin(int limit = 4096) => new(limit);
    internal static TraversalTrace? Current => Active.Value;
    internal long Now => (long)Stopwatch.GetElapsedTime(origin).TotalNanoseconds;
    internal void Record(string kind, int ordinal, int offset, int length, long count, int bytes, long start)
    {
        long end = Now;
        lock (events)
        {
            if (events.Count == limit) { truncated = true; return; }
            events.Add(new(kind, ordinal, offset, length, count, bytes, start, end, Environment.CurrentManagedThreadId));
        }
    }
    public TraversalCapture Snapshot()
    {
        lock (events) return new("monad.traversal.v1", truncated, [.. events]);
    }
    public void Dispose()
    {
        if (Active.Value == this) Active.Value = previous;
    }
}
public sealed record TraversalCapture(string Schema, bool Truncated, TraversalEvent[] Events);
