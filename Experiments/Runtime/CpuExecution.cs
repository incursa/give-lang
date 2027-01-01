// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace Monad.Runtime;

/// <summary>Execution policy for synchronous pure CIL forks. The caller computes
/// one operand. Related calls share a nonblocking budget for extra pool work.</summary>
public static class CpuExecution
{
    private static readonly AsyncLocal<Budget?> Policy = new();
    private static readonly Budget Default = new(Math.Clamp(Environment.ProcessorCount, 1, 256));
    [ThreadStatic] internal static bool InsidePair;
    internal static Budget Current => Policy.Value ?? Default;

    public static IDisposable Limit(int workers)
    {
        if (workers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workers));
        var previous = Policy.Value;
        var scope = new Budget(workers);
        Policy.Value = scope;
        return new Restore(scope, previous);
    }

    public static CpuTrace Trace() => new();

    private sealed class Restore(Budget scope, Budget? previous) : IDisposable
    {
        public void Dispose()
        {
            // A repeated disposal must not overwrite a newer caller's limit.
            if (Policy.Value == scope) Policy.Value = previous;
        }
    }

    internal sealed class Budget(int workers)
    {
        private int spare = workers - 1;
        internal bool Single => workers == 1;
        internal bool TryClaim()
        {
            int count = Volatile.Read(ref spare);
            while (count > 0)
            {
                int observed = Interlocked.CompareExchange(ref spare, count - 1, count);
                if (observed == count) return true;
                count = observed;
            }
            return false;
        }

        internal void Return() => Interlocked.Increment(ref spare);
    }
}

public sealed record CpuEvent(int Sequence, string Export, int Slot, string Phase, string Reason,
    int Thread, long Nanoseconds);

/// <summary>Use one scope per measured invocation. Recording does not include operand values.</summary>
public sealed class CpuTrace : IDisposable
{
    private static readonly AsyncLocal<CpuTrace?> Active = new();
    private readonly CpuTrace? previous = Active.Value;
    private readonly List<CpuEvent> events = [];
    private readonly long origin = Stopwatch.GetTimestamp();

    internal CpuTrace() => Active.Value = this;
    internal static CpuTrace? Current => Active.Value;

    internal void Record(string export, int slot, string phase, string reason)
    {
        lock (events) events.Add(new(events.Count + 1, export, slot, phase, reason,
            Environment.CurrentManagedThreadId, (long)Stopwatch.GetElapsedTime(origin).TotalNanoseconds));
    }

    public CpuEvent[] Snapshot()
    {
        lock (events) return [.. events];
    }

    public void Dispose()
    {
        if (Active.Value == this) Active.Value = previous;
    }
}

/// <summary>Implemented by generated typed value frames. Only immutable
/// parameters are shared between disjoint subgraphs.</summary>
public interface ICpuPair<L, R>
{
    L Left();
    R Right();
}

/// <summary>One scheduling site per compiled export. Only duration estimates
/// cross invocations. The compiler has proven operand independence.</summary>
public sealed class CpuSite(string export, int leftId, int rightId)
{
    public const int GrainNanoseconds = 75_000;
    private long shorter = -1;

    public void Evaluate<F, L, R>(ref F frame, out L a, out R b) where F : struct, ICpuPair<L, R>
    {
        var budget = CpuExecution.Current;
        long cost = Volatile.Read(ref shorter);
        var trace = CpuTrace.Current;
        bool nested = CpuExecution.InsidePair;
        string reason = nested ? "nested" : budget.Single ? "one-worker" : cost < 0 ? "sample"
            : cost < GrainNanoseconds ? "below-grain" : !budget.TryClaim() ? "busy" : "parallel";
        long leftCost, rightCost;
        if (reason == "parallel")
        {
            try { Fork(ref frame, trace, out a, out b, out leftCost, out rightCost); }
            finally { budget.Return(); }
        }
        else
        {
            a = Left<F, L, R>(ref frame, reason, trace, out leftCost);
            b = Right<F, L, R>(ref frame, reason, trace, out rightCost);
        }
        // A fork can save at most the duration of the shorter branch.
        // A racing profile update only affects this heuristic.
        long sample = Math.Min(leftCost, rightCost);
        Volatile.Write(ref shorter, cost < 0 ? sample : cost + (sample - cost) / 2);
    }

    // Keep all closure allocation off the sequential path. The extra worker
    // gets its own copy of the frame, never a reference into the caller stack.
    private void Fork<F, L, R>(ref F frame, CpuTrace? trace, out L a, out R b,
        out long leftCost, out long rightCost) where F : struct, ICpuPair<L, R>
    {
        F copy = frame;
        long elapsed = 0;
        var pending = Task.Run(() => Right<F, L, R>(ref copy, "parallel", trace, out elapsed));
        try { a = Left<F, L, R>(ref frame, "parallel", trace, out leftCost); }
        catch
        {
            // Preserve the sequential ABI's left fault and drain the sibling.
            try { pending.GetAwaiter().GetResult(); } catch (Exception) { }
            throw;
        }
        b = pending.GetAwaiter().GetResult();
        rightCost = elapsed;
    }

    private readonly struct Measurement : IDisposable
    {
        private readonly bool nested;
        private readonly CpuTrace? trace;
        private readonly string export, reason;
        private readonly int slot;
        private readonly long start;

        internal Measurement(CpuTrace? trace, string export, int slot, string reason)
        {
            this.trace = trace;
            this.export = export;
            this.slot = slot;
            this.reason = reason;
            nested = CpuExecution.InsidePair;
            trace?.Record(export, slot, "start", reason);
            CpuExecution.InsidePair = true;
            start = Stopwatch.GetTimestamp();
        }

        internal long Elapsed => (long)Stopwatch.GetElapsedTime(start).TotalNanoseconds;

        public void Dispose()
        {
            CpuExecution.InsidePair = nested;
            trace?.Record(export, slot, "end", reason);
        }
    }

    private L Left<F, L, R>(ref F frame, string reason, CpuTrace? trace, out long cost)
        where F : struct, ICpuPair<L, R>
    {
        using var measurement = new Measurement(trace, export, leftId, reason);
        var value = frame.Left();
        cost = measurement.Elapsed;
        return value;
    }

    private R Right<F, L, R>(ref F frame, string reason, CpuTrace? trace, out long cost)
        where F : struct, ICpuPair<L, R>
    {
        using var measurement = new Measurement(trace, export, rightId, reason);
        var value = frame.Right();
        cost = measurement.Elapsed;
        return value;
    }
}
