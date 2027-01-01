// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Runtime;

sealed record Lease(string Owner, long Expires, long Fence);
readonly record struct Outcome(bool Accepted, Lease? Current);

// Every caller of a given store shares the slot and its claim, even across deletion.
sealed class LeaseStore(LeasePolicy policy, Func<string, Task>? beforePublish = null)
{
    private sealed class Slot
    {
        public readonly ResourceScope Scope = new();
        public Lease? Current;
    }

    private readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.Ordinal);

    public Task<Outcome> ApplyAsync(string resource, string owner, Operation operation, long now,
        long duration = 0, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var slot = slots.GetOrAdd(resource, static _ => new Slot());
        return slot.Scope.RunAsync(["row"], async cancellation =>
        {
            var previous = slot.Current;
            var decision = policy.Decide(Input(previous, owner, operation, now, duration));

            // A denied renewal can delete the row. A denied takeover retains its owner.
            Lease? next = !decision.Present ? null : new Lease(
                decision.Accepted ? owner : previous!.Owner, decision.Expires, decision.Fence);
            if (next != previous)
            {
                if (beforePublish != null) await beforePublish(resource);
                cancellation.ThrowIfCancellationRequested();
                slot.Current = next;
            }
            return new Outcome(decision.Accepted, next);
        }, token);
    }

    internal static Request Input(Lease? row, string owner, Operation operation, long now, long duration) =>
        new(operation, row == null ? 0 : 1, row?.Owner == owner ? 1 : 0,
            row?.Expires ?? 0, row?.Fence ?? 0, now, duration);

    internal int Waiting(string resource) => slots[resource].Scope.Waiting;
}
