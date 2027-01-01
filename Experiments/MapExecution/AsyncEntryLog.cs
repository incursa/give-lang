// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.MapExecution;

/// <summary>Optional bounded observation of one asynchronous request. Read a
/// snapshot while providers are outstanding. Never stores input or output values.</summary>
public sealed class AsyncEntryLog
{
    public sealed record Event(int Occurrence, string? Provider, int? Slot, string Phase);
    public sealed record Snapshot(IReadOnlyList<Event> Events, bool Truncated, bool Finished);

    private readonly Lock gate = new();
    private readonly int capacity;
    private readonly List<Event> events = [];
    private bool started, truncated, finished;
    private TaskCompletionSource? changed;

    public AsyncEntryLog(int capacity = 4096)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public Snapshot Read()
    {
        lock (gate) return new(events.ToArray(), truncated, finished);
    }

    /// <summary>Wait until Read can return a longer prefix, a truncation
    /// or a terminal status. Canceling this wait does not affect execution.</summary>
    public Task WaitForChangeAsync(int count, CancellationToken token = default)
    {
        lock (gate)
        {
            if (count < 0 || count > events.Count) throw new ArgumentOutOfRangeException(nameof(count));
            if (count < events.Count || truncated || finished) return Task.CompletedTask;
            changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return changed.Task.WaitAsync(token);
        }
    }

    internal void Start()
    {
        lock (gate)
        {
            if (started) throw new InvalidOperationException("Expected a fresh asynchronous recording.");
            started = true;
        }
    }

    internal void Record(string phase, int occurrence = 0, string? provider = null, int? slot = null)
    {
        lock (gate) Append(occurrence, provider, slot, phase);
    }

    private void Append(int occurrence, string? provider, int? slot, string phase)
    {
        if (events.Count == capacity) truncated = true;
        else events.Add(new(occurrence, provider, slot, phase));
        changed?.TrySetResult();
        changed = null;
    }

    internal void Finish(string phase)
    {
        lock (gate)
        {
            Append(0, null, null, phase);
            finished = true;
        }
    }
}
