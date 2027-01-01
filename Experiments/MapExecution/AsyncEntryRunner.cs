// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Runs linked Give entries with task-returning providers. Each request
/// owns its continuations and quota. All links to a receiver share a domain.</summary>
public sealed class AsyncEntryRunner
{
    private readonly EntryRunner engine;
    private readonly Func<HostBinding, object[], CancellationToken, Task<object>> host;
    private readonly int maxPending;

    public AsyncEntryRunner(LinkedEntry entry, Func<HostBinding, object[], CancellationToken, Task<object>> host,
        EffectDomain? effects = null, int specializationSlots = 65536, int? callLimit = null, int maxPending = 32)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (maxPending is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(maxPending));
        engine = new(entry, effects, specializationSlots, callLimit, synchronous: null);
        this.host = host;
        this.maxPending = maxPending;
    }

    /// <summary>Opt in to bounded pure loop scheduling. Existing quotas
    /// and iteration observation take precedence and disable the optimization.</summary>
    public Task<object> RunScheduledAsync(object[] args, ReadyLoops loops, bool reference = false,
        CancellationToken token = default, IterationOptions? iterations = null, AsyncEntryLog? log = null) =>
        engine.ExecuteAsync(args, token, iterations, host, maxPending, log, reference,
            loops ?? throw new ArgumentNullException(nameof(loops)));

    public Task<object> RunAsync(object[] args, CancellationToken token = default, IterationOptions? iterations = null,
        AsyncEntryLog? log = null) =>
        engine.ExecuteAsync(args, token, iterations, host, maxPending, log, reference: false);

    public Task<object> RunCheckedAsync(object[] args, CancellationToken token = default, IterationOptions? iterations = null,
        AsyncEntryLog? log = null) =>
        engine.ExecuteAsync(args, token, iterations, host, maxPending, log, reference: true);
}
