// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

public delegate void StreamReceipt(int inputLength, int tag, ReadOnlySpan<byte> projection);

/// <summary>Window limits apply to one execution. The byte limit covers input
/// arrays plus reserved pool capacities, excluding provider-private state.</summary>
public sealed record StreamOptions(int Workers, int Window, int RawLimit, int MaxItemBytes,
    long ByteLimit, int GrainBytes = 16384)
{
    /// <summary>Refill on each commit instead of imposing whole-window barriers.</summary>
    public bool Rolling { get; init; }
    /// <summary>In rolling mode, use measured stage costs for small kernels.</summary>
    public bool Adaptive { get; init; }
    /// <summary>Allow the rolling coordinator to help with queued pure work.</summary>
    public bool Cooperative { get; init; }
    /// <summary>Part of a successful commit, even if it requests cancellation.
    /// In decision-only mode this is the sink. The projection is borrowed until return.</summary>
    public StreamReceipt? Observe { get; init; }
}

public sealed record StreamReport(long Count, long Transformed, int PeakItems, int PeakRawBytes,
    long PeakReservedBytes, long Windows, long ProjectTicks, long DecideTicks, long TransformTicks,
    long CommitTicks, long Queued, int PeakWorkers)
{
    /// <summary>Result of the last committed item, null for an empty or decision-only run.</summary>
    public int? LastReceipt { get; init; }
    public long InlineKernels { get; init; }
    public long DispatchedKernels { get; init; }
    public long WaitTicks { get; init; }
}

/// <summary>Execute a bounded sequence of independent projections, an ordinal
/// decision, a demanded transform and an ordinal sink. One owner per ordered
/// resource per invocation. No callback may retain a span beyond the call.</summary>
public static class OrderedStream
{
    public static StreamReport Run(IEnumerable<byte[]> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform,
        BufferCommit commit, bool invert, CancellationToken token = default) =>
        Execute(input, options, project, decide, transform, commit,
            invert ? static value => value == 0 ? 1 : 0 : static value => value != 0 ? 1 : 0, token);

    // Called by generated CIL. The classifying function is compiled from the item's Select.
    public static StreamReport Execute(IEnumerable<byte[]> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform,
        BufferCommit commit, Func<int, int> classify, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Rolling)
            return new RollingStream(options, project, decide, transform, commit, classify, token)
                .Run(Borrow(input), false);
        return new Execution(options, project, decide, transform, commit, classify, token).Run(input);
    }

    private static IEnumerable<StreamInput> Borrow(IEnumerable<byte[]> input)
    {
        foreach (var bytes in input)
            yield return StreamInput.Borrow(bytes ?? throw new InvalidDataException("Null stream item."));
    }

    /// <summary>Rolling execution with ownership transfer at each successful MoveNext.
    /// The source must hand off a distinct live wrapper on every pull.</summary>
    public static StreamReport ExecuteOwned(IEnumerable<StreamInput> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, BufferOperation transform,
        BufferCommit commit, Func<int, int> classify, CancellationToken token) =>
        new RollingStream(options, project, decide, transform, commit, classify, token).Run(input, true);

    /// <summary>Stop after the ordered decisions. This separate demand root
    /// never invokes a transform or sink. Observe receives the selected tags.</summary>
    public static StreamReport Decisions(IEnumerable<byte[]> input, StreamOptions options,
        BufferOperation project, BufferDecision decide, Func<int, int> classify, CancellationToken token) =>
        new Execution(options, project, decide, null, null, classify, token).Run(input);

    internal static void Validate(StreamOptions options, BufferOperation project, BufferDecision decide,
        Func<int, int> classify)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(decide);
        ArgumentNullException.ThrowIfNull(classify);
        if (options.Workers is < 1 or > 256 || options.Window is < 1 or > 4096 ||
            options.MaxItemBytes is < 1 or > (64 << 20) || options.RawLimit < 1 ||
            options.RawLimit > int.MaxValue - options.MaxItemBytes + 1 ||
            options.ByteLimit < 1 || options.GrainBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(options));
    }

    private struct Row
    {
        internal byte[] Input;
        internal BufferLease Projection;
        internal BufferLease? Output;
        internal int Projected, Written, Tag;

        internal void Release()
        {
            Output?.Dispose();
            Projection?.Dispose();
            this = default;
        }
    }

    private sealed class Execution(StreamOptions options, BufferOperation project,
        BufferDecision decide, BufferOperation? transform, BufferCommit? commit,
        Func<int, int> classify, CancellationToken token)
    {
        private Row[] rows = [];
        private int count, active, peak;
        private long queued, transformed;

        private long Reserve(int n) => (long)n + BufferLease.Charge(project.Bound(n)) +
            (transform == null ? 0 : BufferLease.Charge(transform.Bound(n)));

        internal StreamReport Run(IEnumerable<byte[]> input)
        {
            ArgumentNullException.ThrowIfNull(input);
            Validate(options, project, decide, classify);
            long worst = Reserve(options.MaxItemBytes);
            if (worst > options.ByteLimit)
                throw new InvalidDataException("Byte limit cannot hold one maximum item.");
            token.ThrowIfCancellationRequested();
            rows = new Row[options.Window];
            long total = 0, windows = 0, peakBytes = 0, first = 0, second = 0, third = 0, fourth = 0;
            int peakItems = 0, peakRaw = 0;
            using var source = input.GetEnumerator();
            int? lastReceipt = null;
            bool ended = false;
            while (!ended)
            {
                long reserved = 0;
                int raw = 0, released = 0;
                try
                {
                    // Reserve enough space for an unknown next item BEFORE advancing.
                    while (count < options.Window && raw < options.RawLimit && reserved <= options.ByteLimit - worst)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!source.MoveNext()) { ended = true; break; }
                        token.ThrowIfCancellationRequested();
                        var item = source.Current;
                        if (item == null || item.Length > options.MaxItemBytes)
                            throw new InvalidDataException("Null or oversized stream item.");
                        raw += item.Length;
                        reserved += Reserve(item.Length);
                        rows[count++].Input = item;
                    }
                    token.ThrowIfCancellationRequested();
                    if (count == 0) break;
                    peakItems = Math.Max(peakItems, count);
                    peakRaw = Math.Max(peakRaw, raw);
                    peakBytes = Math.Max(peakBytes, reserved);
                    windows++;
                    total = checked(total + count);

                    long start = Stopwatch.GetTimestamp();
                    Map(project, false, count, raw);
                    long projected = Stopwatch.GetTimestamp();
                    int selected = 0, selectedBytes = 0;
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        ref var row = ref rows[i];
                        int decision = decide(row.Projection.Span[..row.Projected]);
                        token.ThrowIfCancellationRequested();
                        row.Tag = classify(decision);
                        if ((uint)row.Tag > 1) throw new InvalidDataException("Invalid selection tag.");
                        if (row.Tag == 1) { selected++; selectedBytes += row.Input.Length; }
                    }
                    long decided = Stopwatch.GetTimestamp();
                    if (transform != null && selected > 0)
                    {
                        Map(transform, true, selected, selectedBytes);
                        transformed += selected;
                    }
                    long prepared = Stopwatch.GetTimestamp();
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        ref var row = ref rows[i];
                        var projection = row.Projection.Span[..row.Projected];
                        if (commit != null)
                            lastReceipt = commit(row.Tag, row.Tag == 1 ? row.Output!.Span[..row.Written] : projection);
                        options.Observe?.Invoke(row.Input.Length, row.Tag, projection);
                        row.Release();
                        released++;
                    }
                    first += projected - start;
                    second += decided - projected;
                    third += prepared - decided;
                    fourth += Stopwatch.GetTimestamp() - prepared;
                }
                finally
                {
                    // Every Map has joined its helpers even on an exceptional exit.
                    for (int i = released; i < count; i++) rows[i].Release();
                    count = 0;
                }
            }
            token.ThrowIfCancellationRequested();
            return new(total, transformed, peakItems, peakRaw, peakBytes, windows,
                first, second, third, fourth, queued, peak) { LastReceipt = lastReceipt };
        }

        private void Apply(BufferOperation operation, bool conditional, int i)
        {
            ref var row = ref rows[i];
            if (conditional && row.Tag == 0) return;
            var buffer = BufferLease.Rent(operation.Bound(row.Input.Length));
            if (conditional) row.Output = buffer;
            else row.Projection = buffer;
            int length = operation.Invoke(row.Input, buffer.Span);
            if ((uint)length > (uint)buffer.Span.Length)
                throw new InvalidDataException("Kernel returned an invalid output length.");
            if (conditional) row.Written = length;
            else row.Projected = length;
        }

        private void Map(BufferOperation operation, bool conditional, int items, int bytes)
        {
            int lanes = Math.Min(items, options.Workers);
            if (options.GrainBytes > 0) lanes = Math.Min(lanes, bytes / options.GrainBytes);
            var budget = CpuExecution.Current;
            if (lanes <= 1 || CpuExecution.InsidePair || !budget.TryClaim())
            {
                peak = Math.Max(1, peak);
                bool nested = CpuExecution.InsidePair;
                CpuExecution.InsidePair = true;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        Apply(operation, conditional, i);
                    }
                }
                finally { CpuExecution.InsidePair = nested; }
                return;
            }

            // One claim is already held. The caller works too. Never block to
            // acquire more workers and never pass the token to Task.Run itself.
            int permits = 1;
            try
            {
                while (permits < lanes - 1 && budget.TryClaim()) permits++;
                ParallelMap(operation, conditional, permits);
            }
            finally { for (int i = 0; i < permits; i++) budget.Return(); }
        }

        private void ParallelMap(BufferOperation operation, bool conditional, int helpers)
        {
            int cursor = -1;
            ExceptionDispatchInfo? failure = null;
            void Work()
            {
                bool nested = CpuExecution.InsidePair;
                CpuExecution.InsidePair = true;
                try
                {
                    while (!token.IsCancellationRequested && Volatile.Read(ref failure) == null)
                    {
                        int i = Interlocked.Increment(ref cursor);
                        if (i >= count) break;
                        if (conditional && rows[i].Tag == 0) continue;
                        if (token.IsCancellationRequested || Volatile.Read(ref failure) != null) break;
                        int now = Interlocked.Increment(ref active);
                        try
                        {
                            int prior;
                            while ((prior = Volatile.Read(ref peak)) < now &&
                                Interlocked.CompareExchange(ref peak, now, prior) != prior) { }
                            Apply(operation, conditional, i);
                        }
                        finally { Interlocked.Decrement(ref active); }
                    }
                }
                catch (Exception error)
                {
                    Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(error), null);
                }
                finally { CpuExecution.InsidePair = nested; }
            }

            var tasks = new Task[helpers];
            int launched = 0;
            try
            {
                for (; launched < helpers; launched++)
                {
                    if (token.IsCancellationRequested || Volatile.Read(ref failure) != null) break;
                    tasks[launched] = Task.Run(Work);
                    queued++;
                }
                Work();
            }
            finally
            {
                for (int i = 0; i < launched; i++) tasks[i].GetAwaiter().GetResult();
            }
            failure?.Throw();
            token.ThrowIfCancellationRequested();
        }
    }
}
