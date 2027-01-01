// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace AsyncChecks;

internal static class JoinChecks
{
    private static readonly IndependentDescriptor Descriptor =
        new("Balance", 2, "Asset", 3, "Offset", IndependentIntOperation.Add);

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException("Independent join: " + reason);
    }

    public static async Task Test()
    {
        foreach (bool leftReady in new[] { true, false })
        {
            var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            int admissions = 0;
            using var trace = CallbackTrace.Begin();
            Task<int> First(int _, CancellationToken __) { admissions++; return leftReady ? Task.FromResult(6) : held.Task; }
            Task<int> Second(int _, CancellationToken __) { admissions++; return leftReady ? held.Task : Task.FromResult(7); }
            var job = AsyncIndependent.RunDescriptor(0, 0, First, Second, Descriptor, default);
            Check(admissions == 2 && !job.IsCompleted, "one-ready route did not admit both reads and wait");
            held.SetResult(leftReady ? 7 : 6);
            Check(await job == 13, "one-ready route changed arithmetic");
            Check(trace.Snapshot().Select(e => (e.Slot, e.Phase)).SequenceEqual(leftReady ?
                [(2, "start"), (2, "ok"), (3, "start"), (3, "ok")] :
                [(2, "start"), (3, "start"), (3, "ok"), (2, "ok")]), "one-ready trace order");
        }

        var both = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var joined = AsyncIndependent.RunDescriptor(0, 0, (_, _) => both.Task, (_, _) => other.Task,
            Descriptor, default);
        both.SetResult(6);
        Check(!joined.IsCompleted, "both-pending route left before drain");
        other.SetResult(7);
        Check(await joined == 13, "both-pending route changed result");

        foreach (bool leftReady in new[] { true, false })
        {
            var error = new IOException("one failure");
            Task<int> Ready(int _, CancellationToken __) => Task.FromResult(6);
            Task<int> Failed(int _, CancellationToken __) => Task.FromException<int>(error);
            var failed = AsyncIndependent.RunDescriptor(0, 0,
                leftReady ? Ready : Failed, leftReady ? Failed : Ready, Descriptor, default);
            try { await failed; throw new Exception("Expected failure."); }
            catch (IOException caught) when (ReferenceEquals(caught, error)) { }
            Check(failed.IsFaulted, "one failed read lost its original exception");
        }

        var shared = new IOException("two occurrences");
        var doubled = AsyncIndependent.RunDescriptor(0, 0,
            (_, _) => Task.FromException<int>(shared), (_, _) => Task.FromException<int>(shared), Descriptor, default);
        try { await doubled; throw new Exception("Expected both failures."); }
        catch (AggregateException error) when (error.InnerExceptions.Count == 2 &&
            error.InnerExceptions.All(e => ReferenceEquals(e, shared))) { }

        using var canceled = new CancellationTokenSource();
        var awaiting = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = AsyncIndependent.RunDescriptor(0, 0, (_, _) => Task.FromResult(6),
            (_, _) => awaiting.Task, Descriptor, canceled.Token);
        canceled.Cancel();
        Check(!stopped.IsCompleted, "cancellation skipped admitted cleanup");
        awaiting.SetCanceled(canceled.Token);
        try { await stopped; throw new Exception("Expected cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == canceled.Token) { }
        Check(stopped.IsCanceled, "matching cancellation changed task status");

        using var lateStop = new CancellationTokenSource();
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new IOException("late cleanup");
        var fault = AsyncIndependent.RunDescriptor(0, 0, (_, _) => Task.FromResult(6),
            (_, _) => pending.Task, Descriptor, lateStop.Token);
        lateStop.Cancel();
        pending.SetException(late);
        try { await fault; throw new Exception("Expected late failure."); }
        catch (IOException error) when (ReferenceEquals(error, late)) { }
        Check(fault.IsFaulted, "late failure was hidden by cancellation");

    }
}
