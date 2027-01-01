// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;

namespace Monad.Runtime;

/// <summary>Bounded synchronous operations on stable, concurrently readable collections.</summary>
public static class CollectionExecution
{
    /// <summary>Map independent elements to their corresponding output indices.
    /// The worker limit includes the caller. Nested calls and busy budgets run inline.</summary>
    /// <remarks>Callbacks must finish their work before returning. On failure or cancellation,
    /// stop taking work and join admitted callbacks. The lowest-index observed fault wins
    /// over cancellation. No partial array is returned.</remarks>
    public static TResult[] Map<T, TResult>(IReadOnlyList<T> items, Func<T, TResult> apply,
        int workers, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(apply);
        if (workers is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workers));
        token.ThrowIfCancellationRequested();
        int count = items.Count;
        // Count can run host code. Observe a stop before returning an empty
        // result or allocating storage for a nonempty one.
        token.ThrowIfCancellationRequested();
        if (count == 0) return [];
        var result = new TResult[count];
        bool nested = CpuExecution.InsidePair;
        var budget = CpuExecution.Current;
        int helpers = 0;
        try
        {
            int limit = Math.Min(count, workers) - 1;
            if (!nested)
                while (helpers < limit && budget.TryClaim()) helpers++;

            if (helpers == 0)
            {
                CpuExecution.InsidePair = true;
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var item = items[i];
                    token.ThrowIfCancellationRequested();
                    result[i] = apply(item);
                }
            }
            else
                RunParallel(items, apply, result, helpers, token);
        }
        finally
        {
            CpuExecution.InsidePair = nested;
            for (int i = 0; i < helpers; i++) budget.Return();
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Reserve index zero for the caller. All remaining indices are claimed on demand.
    private static void RunParallel<T, TResult>(IReadOnlyList<T> items, Func<T, TResult> apply,
        TResult[] result, int helpers, CancellationToken token)
    {
        int cursor = 0, failedAt = int.MaxValue;
        ExceptionDispatchInfo? failure = null;
        var pending = new Task[helpers];
        int launched = 0;
        bool Stopped() => token.IsCancellationRequested || Volatile.Read(ref failure) != null;

        void Work(int index)
        {
            bool nested = CpuExecution.InsidePair;
            CpuExecution.InsidePair = true;
            try
            {
                for (; index < result.Length && !Stopped(); index = Interlocked.Increment(ref cursor))
                {
                    var item = items[index];
                    if (Stopped()) break;
                    result[index] = apply(item);
                }
            }
            catch (OperationCanceledException e) when (token.IsCancellationRequested && e.CancellationToken == token)
            {
                // The caller checks the invocation token after every lane has drained.
            }
            catch (Exception error)
            {
                lock (pending)
                {
                    if (index < failedAt)
                    {
                        failedAt = index;
                        Volatile.Write(ref failure, ExceptionDispatchInfo.Capture(error));
                    }
                }
            }
            finally { CpuExecution.InsidePair = nested; }
        }

        try
        {
            while (launched < helpers && !Stopped() && Volatile.Read(ref cursor) < result.Length - 1)
            {
                pending[launched] = Task.Run(() => Work(Interlocked.Increment(ref cursor)));
                launched++;
            }
            Work(0);
        }
        finally
        {
            // Cancellation stops admission inside Work. Never cancel a queued helper's join.
            Task.WaitAll(pending.AsSpan(0, launched));
        }
        failure?.Throw();
    }
}
