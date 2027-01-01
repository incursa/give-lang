// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Incursa.Platform.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Preview;

// Compare the installed component and the preview against the same clock and
// sequence of probe replies. Neither check contacts an application endpoint.
var options = new CachedHealthCheckOptions();
var clock = new Clock();
var left = new Probe();
var right = new Probe();
using var original = new CachedHealthCheck(left, options, clock);
using var candidate = new RuleCache(right, options, clock);
var context = new HealthCheckContext();
int comparisons = 0;
async Task Compare(HealthStatus status, long advance, bool? hit = null)
{
    clock.Advance(advance);
    left.Next = right.Next = status;
    int before = left.Count;
    var a = await original.CheckHealthAsync(context);
    var b = await candidate.CheckHealthAsync(context);
    if (a.Status != b.Status || a.Description != b.Description || left.Count != right.Count ||
        (hit.HasValue && hit.Value != (before == left.Count)))
        throw new Exception($"Mismatch at call {comparisons}, advance {advance}, {a.Status}/{b.Status}, probes {left.Count}/{right.Count}");
    comparisons++;
}

var healthy = HealthStatus.Healthy;
var degraded = HealthStatus.Degraded;
var unhealthy = HealthStatus.Unhealthy;
await Compare(healthy, 0, false);
foreach (var (status, next) in new[] { (healthy, degraded), (degraded, unhealthy), (unhealthy, healthy) })
{
    var duration = options.GetCacheDuration(status);
    await Compare(next, duration.Ticks - 1, true);
    await Compare(next, 1, false);
    Console.WriteLine($"{status}: hit one tick before {duration.TotalSeconds}s, refreshed at expiry to {next}");
}
await Compare(unhealthy, -1, true);
await Compare(healthy, TimeSpan.TicksPerDay, false);
var rng = new Random(20261212);
for (int i = 0; i < 10000; ++i)
{
    if (i % 101 == 0)
    {
        options.HealthyCacheDuration = TimeSpan.FromTicks(rng.Next(0, int.MaxValue));
        options.DegradedCacheDuration = TimeSpan.FromTicks(rng.Next(0, int.MaxValue));
        options.UnhealthyCacheDuration = TimeSpan.FromTicks(i % 202 == 0 ? 0 : rng.Next(0, int.MaxValue));
    }
    await Compare((HealthStatus)rng.Next(3), rng.NextInt64(-100, 1200000000));
}
foreach (int key in new[] { int.MinValue, -1, 0, 1, 2, 3, int.MaxValue })
{
    if (Availability.Duration(key, (int)options.HealthyCacheDuration.Ticks, (int)options.DegradedCacheDuration.Ticks,
            (int)options.UnhealthyCacheDuration.Ticks) != options.GetCacheDuration((HealthStatus)key).Ticks)
        throw new Exception("Duration fallback mismatch");
}

// Hold the single probe while every competing call enters its cache.
foreach (bool preview in new[] { false, true })
{
    var probe = new Probe { Next = healthy, Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    IHealthCheck cache = preview ? new RuleCache(probe, new(), clock) : new CachedHealthCheck(probe, new(), clock);
    using var owner = (IDisposable)cache;
    var calls = Enumerable.Range(0, 32).Select(_ => cache.CheckHealthAsync(context)).ToArray();
    using var stop = new CancellationTokenSource();
    var waiter = cache.CheckHealthAsync(context, stop.Token);
    stop.Cancel();
    try { await waiter.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Waiter did not cancel"); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    if (probe.Count != 1 || calls.Any(c => c.IsCompleted)) throw new Exception("Duplicate probe or early reply");
    probe.Hold.SetResult();
    var replies = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(5));
    if (probe.Count != 1 || replies.Any(r => r.Description != "1")) throw new Exception("Unexpected burst result");
}
Console.WriteLine($"PASS {comparisons} paired decisions, {left.Count} probes per host, 7 status mappings, 32-client bursts and canceled waiters");

sealed class Clock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(long ticks) => now = now.AddTicks(ticks);
}

sealed class Probe : IHealthCheck
{
    private int count;
    public int Count => Volatile.Read(ref count);
    public HealthStatus Next { get; set; }
    public TaskCompletionSource? Hold { get; init; }
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        int sequence = Interlocked.Increment(ref count);
        if (Hold != null) await Hold.Task.WaitAsync(cancellationToken);
        return new(Next, sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

sealed class RuleCache(IHealthCheck inner, CachedHealthCheckOptions options, TimeProvider clock) : IHealthCheck, IDisposable
{
    private sealed record Entry(HealthCheckResult Value, DateTimeOffset Stored);
    private readonly SemaphoreSlim gate = new(1);
    private volatile Entry? cached;

    private bool Current(Entry? entry)
    {
        long ticks = entry == null ? 0 : (clock.GetUtcNow() - entry.Stored).Ticks;
        // For limits inside Int32, saturation preserves every strict comparison.
        int elapsed = (int)Math.Clamp(ticks, int.MinValue, int.MaxValue);
        return Availability.Current(entry == null ? 0 : 1, (int)(entry?.Value.Status ?? default), elapsed,
            checked((int)options.HealthyCacheDuration.Ticks), checked((int)options.DegradedCacheDuration.Ticks),
            checked((int)options.UnhealthyCacheDuration.Ticks)) != 0;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var entry = cached;
        if (Current(entry)) return entry!.Value;
        await gate.WaitAsync(cancellationToken);
        try
        {
            entry = cached;
            if (Current(entry)) return entry!.Value;
            var value = await inner.CheckHealthAsync(context, cancellationToken);
            cached = new(value, clock.GetUtcNow());
            return value;
        }
        finally { gate.Release(); }
    }
    public void Dispose() => gate.Dispose();
}
