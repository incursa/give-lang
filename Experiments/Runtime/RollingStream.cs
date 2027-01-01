// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

/// <summary>The invoking thread owns the source, both ordered resources and
/// the ring. Helpers may publish only the result of one pure stage at a time.
/// A completed slot still consumes every credit until its ordinal commit.</summary>
internal sealed class RollingStream(StreamOptions options, BufferOperation project,
    BufferDecision decide, BufferOperation transform, BufferCommit commit,
    Func<int, int> classify, CancellationToken token)
{
    private readonly StreamTrace? trace = StreamTrace.Current;

    private enum Stage { Running, Projected, Ready }

    private sealed class Slot
    {
        public StreamInput Input = null!;
        public BufferLease Projection = null!;
        public BufferLease? Output;
        public int Projected, Written, Tag;
        public long Charge, Ordinal;
        public bool Admitted;
        public volatile Stage State;

        public void Release(StreamTrace? trace)
        {
            Output?.Dispose();
            Projection?.Dispose();
            Input?.Dispose();
            if (Admitted)
                trace?.Record(Ordinal, "input", "release", Input!.Length, Charge);
            Admitted = false;
            Output = null;
            Projection = null!;
            Input = null!;
            State = Stage.Running;
        }
    }

    // A call-local estimate, distinct for each kernel. Large inputs always
    // qualify. Cold small inputs train on the caller before any dispatch.
    private sealed class Cost
    {
        private long ticks, bytes, calls;
        public long Ticks => Volatile.Read(ref ticks);

        public void Record(int length, long elapsed)
        {
            Interlocked.Add(ref ticks, elapsed);
            Interlocked.Add(ref bytes, Math.Max(1, length));
            Interlocked.Increment(ref calls);
        }

        public bool Expensive(int length, int lanes)
        {
            // Damp cold-start costs. With more spare lanes less work is
            // needed to justify freeing the coordinator for the next pull.
            if (Volatile.Read(ref calls) < 8) return false;
            double threshold = Stopwatch.Frequency / (40000.0 * Math.Sqrt(Math.Clamp(lanes, 1, 8)));
            long observed = Volatile.Read(ref bytes);
            return observed > 0 && (double)Ticks * Math.Max(1, length) / observed >= threshold;
        }
    }

    private readonly Cost projections = new(), transforms = new();
    private readonly Queue<(Slot Slot, bool Transform)> work = new();
    private AutoResetEvent changed = null!;
    private ExceptionDispatchInfo? failure;
    private readonly CpuExecution.Budget budget = CpuExecution.Current;
    private Task[] tasks = [];
    private bool stopping, requested;
    private int helpers, active, peak, notification;
    private long inline, dispatched;

    private long Reserve(int capacity, int length) => (long)capacity +
        BufferLease.Charge(project.Bound(length)) + BufferLease.Charge(transform.Bound(length));

    internal StreamReport Run(IEnumerable<StreamInput> input, bool pooled)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(commit);
        OrderedStream.Validate(options, project, decide, classify);
        int max = options.MaxItemBytes;
        long worst = Reserve(pooled ? BufferLease.Charge(max) : max, max);
        if (worst > options.ByteLimit)
            throw new InvalidDataException("Byte limit cannot hold one maximum item.");
        token.ThrowIfCancellationRequested();

        var ring = new Slot[options.Window];
        for (int i = 0; i < ring.Length; i++) ring[i] = new();
        bool nested = CpuExecution.InsidePair;
        tasks = new Task[nested ? 0 : Math.Min(options.Workers - 1, ring.Length)];
        using var signal = changed = new AutoResetEvent(false);
        using var registration = token.Register(() => changed.Set());
        using var source = input.GetEnumerator();
        StreamReport? report = null;
        CpuExecution.InsidePair = true;
        try
        {
            report = Pump(source, ring, worst);
        }
        catch (Exception error) { Fail(error); }
        finally
        {
            lock (work)
            {
                stopping = true;
                Monitor.PulseAll(work);
            }
            for (int i = 0; i < helpers; i++) tasks[i].GetAwaiter().GetResult();
            for (int i = 0; i < helpers; i++) budget.Return();
            foreach (var slot in ring) slot.Release(trace);
            CpuExecution.InsidePair = nested;
        }
        failure?.Throw();
        token.ThrowIfCancellationRequested();
        return report!;
    }

    private void Check()
    {
        Volatile.Read(ref failure)?.Throw();
        token.ThrowIfCancellationRequested();
    }

    private StreamReport Pump(IEnumerator<StreamInput> source, Slot[] ring, long worst)
    {
        long pulled = 0, decisions = 0, committed = 0, selected = 0;
        long reserved = 0, peakBytes = 0, decideTicks = 0, commitTicks = 0, waitTicks = 0;
        int raw = 0, peakRaw = 0, peakItems = 0;
        int? receipt = null;
        bool eof = false;
        while (!eof || committed < pulled)
        {
            Check();
            var head = ring[committed % ring.Length];
            if (committed < decisions && head.State == Stage.Ready)
            {
                long start = Stopwatch.GetTimestamp();
                var digest = head.Projection.Span[..head.Projected];
                var payload = head.Tag == 1 ? head.Output!.Span[..head.Written] : digest;
                trace?.Record(head.Ordinal, "commit", "start", payload.Length);
                try { receipt = commit(head.Tag, payload); }
                catch (Exception e) { RecordStop(head, "commit", e); throw; }
                trace?.Record(head.Ordinal, "commit", "ok");
                options.Observe?.Invoke(head.Input.Length, head.Tag, digest);
                raw -= head.Input.Length;
                reserved -= head.Charge;
                head.Release(trace);
                committed++;
                commitTicks += Stopwatch.GetTimestamp() - start;
                continue;
            }

            var next = ring[decisions % ring.Length];
            if (decisions < pulled && next.State == Stage.Projected)
            {
                long start = Stopwatch.GetTimestamp();
                int value;
                trace?.Record(next.Ordinal, "decide", "start", next.Projected);
                try { value = decide(next.Projection.Span[..next.Projected]); }
                catch (Exception e) { RecordStop(next, "decide", e); throw; }
                trace?.Record(next.Ordinal, "decide", "ok");
                Check();
                next.Tag = classify(value);
                if ((uint)next.Tag > 1) throw new InvalidDataException("Invalid selection tag.");
                decideTicks += Stopwatch.GetTimestamp() - start;
                decisions++;
                if (next.Tag == 0)
                {
                    trace?.Record(next.Ordinal, "transform", "skip");
                    next.State = Stage.Ready;
                }
                else { selected++; Dispatch(next, true); }
                continue;
            }

            if (!eof && pulled - committed < ring.Length && raw < options.RawLimit &&
                reserved <= options.ByteLimit - worst)
            {
                if (!source.MoveNext()) { eof = true; continue; }
                var slot = ring[pulled % ring.Length];
                // Capture ownership even if MoveNext requested cancellation.
                slot.Input = source.Current?.Take() ?? throw new InvalidDataException("Null stream item.");
                Check();
                int length = slot.Input.Length;
                if (length > options.MaxItemBytes) throw new InvalidDataException("Oversized stream item.");
                slot.Charge = Reserve(slot.Input.Capacity, length);
                reserved += slot.Charge;
                raw += length;
                slot.Ordinal = pulled;
                slot.Admitted = true;
                trace?.Record(pulled, "input", "admit", length, slot.Charge);
                pulled = checked(pulled + 1);
                peakItems = Math.Max(peakItems, (int)(pulled - committed));
                peakRaw = Math.Max(peakRaw, raw);
                peakBytes = Math.Max(peakBytes, reserved);
                Dispatch(slot, false);
                continue;
            }

            // Only borrow the caller when no ordered action or pull is ready.
            // Revisit the head after each kernel so a long backlog cannot
            // monopolize the source or delay a whole window of commits.
            if (options.Cooperative && HelpOnce()) continue;

            // Signals can coalesce. State is authoritative and always checked
            // again before sleeping, including after a cancellation or fault.
            long before = Stopwatch.GetTimestamp();
            changed.WaitOne();
            if (options.Cooperative) Interlocked.Exchange(ref notification, 0);
            waitTicks += Stopwatch.GetTimestamp() - before;
        }

        return new(committed, selected, peakItems, peakRaw, peakBytes,
            committed == 0 ? 0 : (committed - 1) / ring.Length + 1,
            projections.Ticks, decideTicks, transforms.Ticks, commitTicks, helpers, peak)
        {
            LastReceipt = receipt, InlineKernels = inline,
            DispatchedKernels = dispatched, WaitTicks = waitTicks
        };
    }

    private void Dispatch(Slot slot, bool conditional)
    {
        Check();
        slot.State = Stage.Running;
        bool eligible = tasks.Length > 0 && (!options.Adaptive || slot.Input.Length >= options.GrainBytes ||
            (conditional ? transforms : projections).Expensive(slot.Input.Length, requested ? helpers : tasks.Length));
        if (eligible && !requested)
        {
            requested = true;
            while (helpers < tasks.Length && budget.TryClaim())
            {
                try { tasks[helpers] = Task.Run(Work); }
                catch { budget.Return(); throw; }
                helpers++;
            }
        }
        // A coordinator with a full queue can make progress locally.
        // Keep forced-dispatch mode independent of this heuristic.
        if (eligible && options.Adaptive && options.GrainBytes > 0 && helpers > 0)
        {
            lock (work) eligible = work.Count < helpers;
        }
        if (!eligible || helpers == 0)
        {
            inline++;
            Apply(slot, conditional);
            return;
        }
        lock (work)
        {
            dispatched++;
            work.Enqueue((slot, conditional));
            Monitor.Pulse(work);
        }
    }

    private bool HelpOnce()
    {
        (Slot Slot, bool Transform) item;
        lock (work)
        {
            if (!work.TryDequeue(out item)) return false;
        }

        // Dispatch counts the enqueue. Reclassify this operation before
        // executing it on the caller, without claiming another helper.
        dispatched--;
        inline++;
        Apply(item.Slot, item.Transform);
        return true;
    }

    private void Fail(Exception error)
    {
        Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(error), null);
        changed.Set();
    }

    private void Work()
    {
        bool nested = CpuExecution.InsidePair;
        CpuExecution.InsidePair = true;
        try
        {
            while (true)
            {
                (Slot Slot, bool Transform) item;
                lock (work)
                {
                    while (!stopping && work.Count == 0) Monitor.Wait(work);
                    if (stopping || token.IsCancellationRequested || Volatile.Read(ref failure) != null) return;
                    item = work.Dequeue();
                }
                Apply(item.Slot, item.Transform);
                // One pending notification covers all preceding publications.
                // The caller clears it before rescanning slot states. Faults
                // and cancellation always signal independently.
                if (!options.Cooperative || Interlocked.Exchange(ref notification, 1) == 0)
                    changed.Set();
            }
        }
        catch (Exception error) { Fail(error); }
        finally { CpuExecution.InsidePair = nested; }
    }

    private void RecordStop(Slot slot, string stage, Exception e) =>
        trace?.Record(slot.Ordinal, stage, e is OperationCanceledException cancel &&
            cancel.CancellationToken == token && token.IsCancellationRequested ? "canceled" : "failed");

    private void Apply(Slot slot, bool conditional)
    {
        int now = Interlocked.Increment(ref active);
        int prior;
        while ((prior = Volatile.Read(ref peak)) < now &&
            Interlocked.CompareExchange(ref peak, now, prior) != prior) { }
        try
        {
            var operation = conditional ? transform : project;
            long start = Stopwatch.GetTimestamp();
            var buffer = BufferLease.Rent(operation.Bound(slot.Input.Length));
            if (conditional) slot.Output = buffer;
            else slot.Projection = buffer;
            Check();
            string stage = conditional ? "transform" : "project";
            trace?.Record(slot.Ordinal, stage, "start", slot.Input.Length);
            int n;
            try
            {
                n = operation.Invoke(slot.Input.Span, buffer.Span);
                if ((uint)n > (uint)buffer.Span.Length)
                    throw new InvalidDataException("Kernel returned an invalid output length.");
            }
            catch (Exception e) { RecordStop(slot, stage, e); throw; }
            trace?.Record(slot.Ordinal, stage, "ok", n);
            if (conditional) slot.Written = n;
            else slot.Projected = n;
            (conditional ? transforms : projections).Record(slot.Input.Length, Stopwatch.GetTimestamp() - start);
        }
        finally { Interlocked.Decrement(ref active); }
        // Release-publish last. The caller can immediately recycle this slot.
        slot.State = conditional ? Stage.Ready : Stage.Projected;
    }
}
