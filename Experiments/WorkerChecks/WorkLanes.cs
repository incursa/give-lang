// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace WorkerChecks;

internal enum Admission { Assigned, Queued, Full, Closed, Canceled, Nested }

// Keep the reentrancy guard common to all closed generic types.
internal static class LaneContext
{
    internal static readonly AsyncLocal<bool> Inside = new();
}

// Host-only scheduling. Producers submit bounded value snapshots, never
// delegates. Each adapter owns validation and synchronous execution.
internal abstract class WorkLanes<TItem, TOptions, TResult> : IAsyncDisposable where TItem : unmanaged
{
    private sealed class Job(TItem[] items, TOptions options, CancellationToken token)
    {
        internal readonly TItem[] Items = items;
        internal readonly TOptions Options = options;
        internal readonly CancellationToken Token = token;
        internal readonly TaskCompletionSource<TResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Withdrawal;
    }

    private readonly Lock gate = new();
    private readonly Stack<TaskCompletionSource<Job?>> idle = [];
    private readonly LinkedList<Job> queue = [];
    private readonly CancellationTokenSource stop = new();
    private readonly Task[] lanes;
    private readonly int capacity;
    private int assigned;
    private Task? shutdown;

    protected WorkLanes(int workers, int capacity)
    {
        if (workers is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(workers));
        if (capacity is < 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        lanes = new Task[workers];
        for (int i = 0; i < workers; i++) lanes[i] = Drive(i);
    }

    protected abstract TResult Execute(int lane, TItem[] items, TOptions options, CancellationToken token);

    internal (int Assigned, int Waiting) Counts
    {
        get { lock (gate) return (assigned, queue.Count); }
    }

    protected Admission Submit(ReadOnlySpan<TItem> items, TOptions options,
        out Task<TResult>? result, CancellationToken token)
    {
        result = null;
        if (LaneContext.Inside.Value) return Admission.Nested;
        lock (gate)
        {
            if (shutdown != null) return Admission.Closed;
            if (token.IsCancellationRequested) return Admission.Canceled;
            if (idle.Count == 0 && queue.Count == capacity)
            {
                // A later cancellation callback can submit before Withdraw runs.
                // Reclaim just one canceled slot without disturbing live FIFO order.
                var canceled = queue.First;
                while (canceled != null && !canceled.Value.Token.IsCancellationRequested)
                    canceled = canceled.Next;
                if (canceled == null) return Admission.Full;
                canceled.Value.Withdrawal.Unregister();
                CancelWaiting(canceled);
            }

            var job = new Job(items.ToArray(), options, token);
            result = job.Result.Task;
            if (idle.TryPop(out var lane))
            {
                assigned++;
                lane.SetResult(job);
                return Admission.Assigned;
            }

            var node = queue.AddLast(job);
            // UnsafeRegister may call back immediately if cancellation raced admission.
            if (token.CanBeCanceled)
                job.Withdrawal = token.UnsafeRegister(_ => Withdraw(node), null);
            return Admission.Queued;
        }
    }

    private void Withdraw(LinkedListNode<Job> node)
    {
        lock (gate)
        {
            if (node.List != null) CancelWaiting(node);
        }
    }

    private void CancelWaiting(LinkedListNode<Job> node)
    {
        queue.Remove(node);
        node.Value.Result.SetCanceled(node.Value.Token);
    }

    // Called under gate. Never wait for a cancellation callback holding this lock.
    private Job Dequeue()
    {
        var job = queue.First!.Value;
        queue.RemoveFirst();
        job.Withdrawal.Unregister();
        return job;
    }

    private ValueTask<Job?> Next()
    {
        if (queue.Count != 0) return new(Dequeue());
        var ready = new TaskCompletionSource<Job?>(TaskCreationOptions.RunContinuationsAsynchronously);
        idle.Push(ready);
        return new(ready.Task);
    }

    private async Task Drive(int lane)
    {
        ValueTask<Job?> next;
        lock (gate) next = Next();
        while (await next.ConfigureAwait(false) is { } job)
        {
            TResult value = default!;
            Exception? error = null;
            try
            {
                LaneContext.Inside.Value = true;
                using var budget = CpuExecution.Limit(1);
                using var active = CancellationTokenSource.CreateLinkedTokenSource(job.Token, stop.Token);
                active.Token.ThrowIfCancellationRequested();
                value = Execute(lane, job.Items, job.Options, active.Token);
            }
            catch (Exception e) { error = e; }
            finally { LaneContext.Inside.Value = false; }

            lock (gate)
            {
                // Publish after evaluation and cleanup. Capacity changes in the
                // same critical section, before a recipient can submit again.
                if (job.Token.IsCancellationRequested) job.Result.SetCanceled(job.Token);
                else if (stop.IsCancellationRequested) job.Result.SetCanceled(stop.Token);
                else if (error != null) job.Result.SetException(error);
                else job.Result.SetResult(value);
                if (queue.Count == 0) assigned--;
                if (shutdown != null) return;
                next = Next();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (LaneContext.Inside.Value) throw new InvalidOperationException("A lane cannot join its own scope.");
        lock (gate)
        {
            if (shutdown == null)
            {
                Task stopping = stop.CancelAsync();
                while (queue.Count != 0)
                {
                    var job = Dequeue();
                    job.Result.SetCanceled(job.Token.IsCancellationRequested ? job.Token : stop.Token);
                }
                foreach (var lane in idle) lane.SetResult(null);
                shutdown = Drain(stopping);
            }
            return new(shutdown);
        }
    }

    private async Task Drain(Task stopping)
    {
        try { await Task.WhenAll(lanes.Append(stopping)).ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }
}
