// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace Monad.Runtime;

/// <summary>One observed transition. Ordinals start at zero, sequences and plan slots at one.</summary>
public sealed record StreamTraceEvent(int Sequence, long Ordinal, int Slot, string Stage, string Phase,
    long Nanoseconds, int Thread, int Bytes, long ReservedBytes);

public sealed record StreamTraceSnapshot(string Schema, string PlanSha256, string Export,
    int Limit, bool Truncated, StreamTraceEvent[] Events);

/// <summary>Opt-in, bounded recording for one rolling invocation. Supply the plan digest
/// and role slots from the same build. No input, provider result or exception is retained.</summary>
public sealed class StreamTrace : IDisposable
{
    private static readonly AsyncLocal<StreamTrace?> Ambient = new();
    private readonly StreamTrace? previous = Ambient.Value;
    private readonly int project, decide, transform, commit, limit;
    private readonly string planSha256, export;
    private readonly List<StreamTraceEvent> events = [];
    private readonly long origin = Stopwatch.GetTimestamp();
    private volatile bool truncated;
    private bool disposed;

    private StreamTrace(string planSha256, string export, int project, int decide, int transform, int commit, int limit)
    {
        this.planSha256 = planSha256;
        this.export = export;
        this.project = project;
        this.decide = decide;
        this.transform = transform;
        this.commit = commit;
        this.limit = limit;
    }

    /// <summary>Install a capture in the current execution context. Dispose in nesting order
    /// after all work has drained. The digest is SHA-256 of the UTF-8 plan document with LF.</summary>
    public static StreamTrace Begin(string planSha256, string export, int project, int decide, int transform,
        int commit, int limit = 4096)
    {
        if (planSha256 is not { Length: 64 } || !planSha256.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a SHA-256 hex digest.", nameof(planSha256));
        if (export is not { Length: > 0 and <= 200 } || char.IsAsciiDigit(export[0]) ||
            !export.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("Expected an export identifier.", nameof(export));
        if (!(1 < project && project < decide && decide < transform && transform < commit && commit <= 256))
            throw new ArgumentException("Expected topological stream role slots.");
        if (limit is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(limit));
        var trace = new StreamTrace(planSha256.ToLowerInvariant(), export, project, decide, transform, commit, limit);
        Ambient.Value = trace;
        return trace;
    }

    internal static StreamTrace? Current => Ambient.Value;

    internal void Record(long ordinal, string stage, string phase, int bytes = 0, long reservedBytes = 0)
    {
        // Once the prefix is full, avoid serializing the rest of a long stream.
        if (truncated) return;
        int slot = stage switch
        {
            "input" => 1,
            "project" => project,
            "decide" => decide,
            "transform" => transform,
            "commit" => commit,
            _ => throw new ArgumentException("Unknown stream stage.", nameof(stage))
        };
        lock (events)
        {
            if (disposed || truncated) return;
            if (events.Count == limit)
            {
                truncated = true;
                return;
            }
            // Timestamp inside the lock so thread preemption cannot reverse recorded time.
            long ns = Stopwatch.GetElapsedTime(origin).Ticks * 100;
            events.Add(new(events.Count + 1, ordinal, slot, stage, phase, ns,
                Environment.CurrentManagedThreadId, bytes, reservedBytes));
        }
    }

    public StreamTraceSnapshot Snapshot()
    {
        lock (events)
            return new("monad.stream.trace.v1", planSha256, export, limit, truncated, [.. events]);
    }

    public void Dispose()
    {
        lock (events) disposed = true;
        if (Ambient.Value == this) Ambient.Value = previous;
    }
}
