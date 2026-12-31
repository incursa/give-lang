using Monad.Runtime;

namespace AsyncChecks;

internal static class SuspendedIndependentChecks
{
    private static readonly IndependentDescriptor Descriptor =
        new("Balance", 2, "Asset", 3, "Offset", IndependentIntOperation.Add);

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException("Suspended independent reads: " + reason);
    }

    public static async Task Test()
    {
        foreach (bool reverse in new[] { false, true })
        foreach (bool tracing in new[] { false, true })
        {
            using var trace = tracing ? CallbackTrace.Begin() : null;
            var left = new TaskCompletionSource<int>();
            var right = new TaskCompletionSource<int>();
            var admitted = new List<int>();
            var run = AsyncIndependent.RunDescriptor(0, 0,
                (_, _) => { admitted.Add(2); return left.Task; },
                (_, _) => { admitted.Add(3); return right.Task; }, Descriptor, default);
            Check(admitted.SequenceEqual([2, 3]) && !run.IsCompleted,
                "both pending did not admit in operand order");
            if (reverse) right.SetResult(7);
            else left.SetResult(6);
            Check(!run.IsCompleted, "result published before both reads settled");
            if (reverse) left.SetResult(6);
            else right.SetResult(7);
            Check(await run == 13, "both-pending result");
            if (tracing)
                Check(trace!.Snapshot().Count(e => e.Phase == "start") == 2 &&
                    trace.Snapshot().Count(e => e.Phase == "ok") == 2,
                    "both-pending trace lost a read");
        }

        foreach (bool leftPending in new[] { false, true })
        {
            var held = new TaskCompletionSource<int>();
            var run = AsyncIndependent.RunDescriptor(0, 0,
                (_, _) => leftPending ? held.Task : Task.FromResult(6),
                (_, _) => leftPending ? Task.FromResult(7) : held.Task,
                Descriptor, default);
            Check(!run.IsCompleted, "mixed result published before held read");
            held.SetResult(leftPending ? 6 : 7);
            Check(await run == 13, "mixed-side result");
        }

        foreach (bool reverse in new[] { false, true })
        {
            var left = new TaskCompletionSource<int>();
            var right = new TaskCompletionSource<int>();
            var first = new IOException("left");
            var second = new IOException("right");
            var run = AsyncIndependent.RunDescriptor(0, 0,
                (_, _) => left.Task, (_, _) => right.Task, Descriptor, default);
            if (reverse) right.SetException(second);
            else left.SetException(first);
            Check(!run.IsCompleted, "first fault skipped other admitted read");
            if (reverse) left.SetException(first);
            else right.SetException(second);
            try { await run; throw new InvalidDataException("Expected both faults."); }
            catch (AggregateException errors) when (errors.InnerExceptions.Count == 2 &&
                ReferenceEquals(errors.InnerExceptions[0], first) &&
                ReferenceEquals(errors.InnerExceptions[1], second)) { }
        }

        foreach (bool tracing in new[] { false, true })
        foreach (bool held in new[] { false, true })
        {
            using var trace = tracing ? CallbackTrace.Begin() : null;
            int armed = 1, seen = -1;
            var sibling = new AsyncLocal<int> { Value = 4 };
            var local = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 67 &&
                    change.CurrentValue == 1 && Interlocked.Exchange(ref armed, 0) == 1)
                    sibling.Value = 99;
            }) { Value = 1 };
            var gate = new TaskCompletionSource<int>();
            Task<int> First(int _, CancellationToken __)
            {
                local.Value = 67;
                return held ? gate.Task : Task.FromResult(6);
            }
            Task<int> Second(int _, CancellationToken __) => Task.FromResult(seen = sibling.Value);
            var run = AsyncIndependent.RunDescriptor(0, 0, First, Second, Descriptor, default);
            if (held) gate.SetResult(6);
            Check(seen == 4 && await run == 10 && sibling.Value == 4 && armed == 0,
                "provider restoration leaked to sibling");
        }

        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        var cause = new OperationCanceledException("foreign", foreign.Token);
        var foreignRun = AsyncIndependent.RunDescriptor(0, 0,
            (_, _) => Task.FromException<int>(cause), (_, _) => Task.FromResult(7), Descriptor, default);
        try { await foreignRun; throw new InvalidDataException("Expected foreign cancellation failure."); }
        catch (InvalidDataException error) when (ReferenceEquals(error.InnerException, cause)) { }
        Check(foreignRun.IsFaulted, "foreign cancellation changed task status");

        using var stop = new CancellationTokenSource();
        var pending = new TaskCompletionSource<int>();
        var canceled = AsyncIndependent.RunDescriptor(0, 0,
            (_, _) => pending.Task, (_, _) => Task.FromResult(7), Descriptor, stop.Token);
        stop.Cancel();
        Check(!canceled.IsCompleted, "cancellation skipped pending cleanup");
        pending.SetCanceled(stop.Token);
        try { await canceled; throw new InvalidDataException("Expected cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        Check(canceled.IsCanceled, "matching cancellation task status");
    }
}
