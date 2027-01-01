// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;
using System.Reflection;

namespace AsyncChecks;

internal static class BalanceChecks
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    public static async Task Test()
    {
        // A provider's AsyncLocal restoration callback can mutate a different
        // AsyncLocal. Both isolation boundaries of the general frame must be
        // preserved before admitting the next independent provider.
        foreach (bool tracing in new[] { false, true })
        foreach (bool suspend in new[] { false, true })
        {
            using var contextTrace = tracing ? CallbackTrace.Begin() : null;
            int armed = 1, seen = -1;
            var offset = new AsyncLocal<int> { Value = 4 };
            var local = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 67 &&
                    change.CurrentValue == 1 && Interlocked.Exchange(ref armed, 0) == 1)
                    offset.Value = 99;
            });
            local.Value = 1;
            var pending = new TaskCompletionSource<int>();
            Task<int> First(int _, CancellationToken __)
            {
                local.Value = 67;
                return suspend ? pending.Task : Task.FromResult(6);
            }
            Task<int> Next(int _, CancellationToken __) => Task.FromResult(seen = offset.Value);
            var job = Matched.Flows.Balance(5, First, Next, default);
            if (suspend) pending.SetResult(6);
            Check(seen == 4 && await job == 10 && offset.Value == 4 && armed == 0,
                $"AsyncLocal restoration leaked into sibling admission (trace={tracing}, pending={suspend}).");
        }

        foreach (bool tracing in new[] { false, true })
        foreach (bool suspend in new[] { false, true })
        {
            using var contextTrace = tracing ? CallbackTrace.Begin() : null;
            using var stopOnRestore = new CancellationTokenSource();
            int armed = 1, seen = -1;
            var offset = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 99 && change.CurrentValue == 4)
                    stopOnRestore.Cancel();
            }) { Value = 4 };
            var local = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 67 &&
                    change.CurrentValue == 1 && Interlocked.Exchange(ref armed, 0) == 1)
                    offset.Value = 99;
            });
            local.Value = 1;
            var pending = new TaskCompletionSource<int>();
            Task<int> First(int _, CancellationToken __)
            {
                local.Value = 67;
                return suspend ? pending.Task : Task.FromResult(6);
            }
            Task<int> Next(int _, CancellationToken __) => Task.FromResult(seen = offset.Value);
            var job = Matched.Flows.Balance(5, First, Next, stopOnRestore.Token);
            if (suspend) pending.SetResult(6);
            try { await job; throw new InvalidDataException("Expected restoration-triggered cancellation."); }
            catch (OperationCanceledException error) when (error.CancellationToken == stopOnRestore.Token) { }
            Check(seen == -1 && offset.Value == 4 && armed == 0,
                $"Restoration cancellation admitted sibling (trace={tracing}, pending={suspend}).");
        }

        foreach (bool tracing in new[] { false, true })
        foreach (bool installContext in new[] { false, true })
        {
            using var contextTrace = tracing ? CallbackTrace.Begin() : null;
            using var stopOnThirdRestore = new CancellationTokenSource();
            var priorContext = SynchronizationContext.Current;
            var replacementContext = new SynchronizationContext();
            var notifications = new List<string>();
            var third = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 3 && change.CurrentValue == 0)
                {
                    notifications.Add("cancel");
                    stopOnThirdRestore.Cancel();
                }
            });
            var secondLocal = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 2 && change.CurrentValue == 0)
                {
                    notifications.Add("second");
                    third.Value = 3;
                    if (installContext) SynchronizationContext.SetSynchronizationContext(replacementContext);
                }
            });
            var firstLocal = new AsyncLocal<int>(change =>
            {
                if (change.ThreadContextChanged && change.PreviousValue == 1 && change.CurrentValue == 0)
                {
                    notifications.Add("first");
                    secondLocal.Value = 2;
                }
            });
            Task<int> First(int _, CancellationToken __) => Task.FromResult(6);
            Task<int> Next(int _, CancellationToken __)
            {
                firstLocal.Value = 1;
                return Task.FromResult(4);
            }
            var job = Matched.Flows.Balance(5, First, Next, stopOnThirdRestore.Token);
            bool leakedContext = !ReferenceEquals(SynchronizationContext.Current, priorContext);
            SynchronizationContext.SetSynchronizationContext(priorContext);
            try { await job; throw new InvalidDataException("Expected chained restoration cancellation."); }
            catch (OperationCanceledException error) when (error.CancellationToken == stopOnThirdRestore.Token) { }
            Check(job.IsCanceled && stopOnThirdRestore.IsCancellationRequested && !leakedContext &&
                notifications.SequenceEqual(["first", "second", "cancel"]),
                $"Chained restoration crossed a frame boundary (trace={tracing}, context={installContext}).");
        }

        var ambient = new AsyncLocal<int>();
        ambient.Value = 7;
        var calls = new List<string>();
        Task<int> Asset(int input, CancellationToken token)
        {
            calls.Add("asset");
            ambient.Value = 99;
            return Task.FromResult(input + 1);
        }
        Task<int> Offset(int input, CancellationToken token)
        {
            calls.Add("offset");
            Check(ambient.Value == 7, "First provider leaked its ambient context.");
            return Task.FromResult(input + 2);
        }
        using (var trace = CallbackTrace.Begin())
        {
            var ready = Matched.Flows.Balance(5, Asset, Offset, default);
            Check(ready.IsCompletedSuccessfully && await ready == 13 && ambient.Value == 7,
                "Completed Balance changed its result or caller context.");
            Check(calls.SequenceEqual(["asset", "offset"]), "Changed provider admission order.");
            Check(trace.Snapshot().Select(e => (e.Slot, e.Phase)).SequenceEqual(
                [(2, "start"), (2, "ok"), (3, "start"), (3, "ok")]), "Changed completed trace.");
        }

        var holder = typeof(Matched.Flows).GetNestedType("<Balance>Independent", BindingFlags.NonPublic);
        var metadata = holder?.GetField("Descriptor", BindingFlags.NonPublic | BindingFlags.Static);
        Check(metadata is { IsInitOnly: true } && metadata.GetValue(null) is IndependentDescriptor
            { Export: "Balance", LeftSlot: 2, LeftName: "Asset", RightSlot: 3,
                RightName: "Offset", Operation: IndependentIntOperation.Add },
            "The compiled export did not retain one immutable descriptor.");
        var sharedMetadata = metadata!.GetValue(null);
        var large = Matched.Flows.Balance(5, (_, _) => Task.FromResult(int.MaxValue),
            (_, _) => Task.FromResult(42), default);
        Check(large.IsCompletedSuccessfully && await large == unchecked(int.MaxValue + 42) &&
            ReferenceEquals(sharedMetadata, metadata.GetValue(null)),
            "Completed noncached integers changed the descriptor or result.");

        var largePending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldLarge = Matched.Flows.Balance(5, (_, _) => largePending.Task,
            (_, _) => Task.FromResult(42), default);
        Check(!heldLarge.IsCompleted, "Large held provider did not suspend.");
        largePending.SetResult(int.MaxValue);
        Check(await heldLarge == unchecked(int.MaxValue + 42) &&
            ReferenceEquals(sharedMetadata, metadata.GetValue(null)),
            "Large held provider changed the descriptor or result.");

        // Existing emitted assemblies still call the old Runtime helper ABI.
        var legacyEntry = AsyncIndependent.Run(5, 5, (_, _) => Task.FromResult(6),
            (_, _) => Task.FromResult(4), "Balance", 2, "Asset", 3, "Offset",
            IndependentIntOperation.Add, default);
        Check(legacyEntry.IsCompletedSuccessfully && await legacyEntry == 10,
            "The prior independent runner ABI changed.");

        var callerContext = SynchronizationContext.Current;
        var expectedContext = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(expectedContext);
        try
        {
            var isolated = Matched.Flows.Balance(5, (value, _) =>
                {
                    SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
                    return Task.FromResult(value + 1);
                }, (value, _) =>
                {
                    Check(ReferenceEquals(SynchronizationContext.Current, expectedContext),
                        "First provider leaked its synchronization context.");
                    return Task.FromResult(value + 2);
                }, default);
            Check(isolated.IsCompletedSuccessfully && isolated.Result == 13 &&
                ReferenceEquals(SynchronizationContext.Current, expectedContext),
                "Independent read leaked context to its caller.");
        }
        finally { SynchronizationContext.SetSynchronizationContext(callerContext); }

        var a = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new TaskCompletionSource<int>();
        int admitted = 0;
        using (var trace = CallbackTrace.Begin())
        {
            var held = Matched.Flows.Balance(5, (_, _) => { admitted++; return a.Task; },
                (_, _) => { admitted++; return b.Task; }, default);
            Check(admitted == 2 && !held.IsCompleted, "Both independent reads were not admitted.");
            b.SetResult(7);
            Check(!held.IsCompleted, "Balance escaped before the first read settled.");
            a.SetResult(6);
            Check(await held == 13 && admitted == 2, "Balance did not join exactly two reads.");
            Check(trace.Snapshot().Select(e => (e.Slot, e.Phase)).SequenceEqual(
                [(2, "start"), (3, "start"), (3, "ok"), (2, "ok")]), "Changed pending trace order.");
        }

        var first = new IOException("asset");
        var second = new IOException("offset");
        var late = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = Matched.Flows.Balance(5, (_, _) => throw first, (_, _) => late.Task, default);
        Check(!failed.IsCompleted, "Synchronous failure escaped before its sibling settled.");
        late.SetException(second);
        try { await failed; throw new InvalidDataException("Expected both failures."); }
        catch (AggregateException error) when (error.InnerExceptions.SequenceEqual(
            [first, second], ReferenceEqualityComparer.Instance)) { }

        var foreignToken = new CancellationTokenSource();
        foreignToken.Cancel();
        var foreignCause = new OperationCanceledException(foreignToken.Token);
        var foreign = Matched.Flows.Balance(5, (_, _) => Task.FromException<int>(foreignCause),
            (_, _) => Task.FromResult(7), default);
        try { await foreign; throw new InvalidDataException("Expected foreign cancellation failure."); }
        catch (InvalidDataException error) when (ReferenceEquals(error.InnerException, foreignCause)) { }
        Check(foreign.IsFaulted, "Foreign cancellation became caller cancellation.");

        var nullTask = Matched.Flows.Balance(5, (_, _) => null!, (_, _) => Task.FromResult(7), default);
        try { await nullTask; throw new InvalidDataException("Expected null task failure."); }
        catch (InvalidDataException error) when (error.Message == "A CLR read returned a null task.") { }

        using var stop = new CancellationTokenSource();
        var cleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int rightCalls = 0;
        var cancel = Matched.Flows.Balance(5, (_, _) => cleanup.Task,
            (_, _) => { rightCalls++; return Task.FromResult(7); }, stop.Token);
        Check(rightCalls == 1 && !cancel.IsCompleted, "Cancellation probe did not admit both reads.");
        stop.Cancel();
        Check(!cancel.IsCompleted, "Canceled Balance skipped admitted provider cleanup.");
        cleanup.SetResult(6);
        try { await cancel; throw new InvalidDataException("Expected cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        Check(cancel.IsCanceled && rightCalls == 1, "Cancellation changed provider admission.");

        using var stopWithFault = new CancellationTokenSource();
        var firstCleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateError = new IOException("late cleanup");
        var lateFailure = Matched.Flows.Balance(5, (_, _) => firstCleanup.Task,
            (_, _) => secondCleanup.Task, stopWithFault.Token);
        stopWithFault.Cancel();
        firstCleanup.SetResult(6);
        Check(!lateFailure.IsCompleted, "Cancellation escaped before the second provider settled.");
        secondCleanup.SetException(lateError);
        try { await lateFailure; throw new InvalidDataException("Expected late cleanup failure."); }
        catch (IOException error) when (ReferenceEquals(error, lateError)) { }
        Check(lateFailure.IsFaulted, "Late provider fault was hidden by cancellation.");

        using var stopDuringAdmission = new CancellationTokenSource();
        int suppressed = 0;
        var blocked = Matched.Flows.Balance(5, (_, _) =>
            { stopDuringAdmission.Cancel(); return Task.FromResult(6); },
            (_, _) => { suppressed++; return Task.FromResult(7); }, stopDuringAdmission.Token);
        try { await blocked; throw new InvalidDataException("Expected admission cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == stopDuringAdmission.Token) { }
        Check(suppressed == 0, "Admitted the second provider after cancellation.");

        int invoked = 0;
        try
        {
            _ = Matched.Flows.Balance(5, (_, _) => { invoked++; return Task.FromResult(6); }, null!, default);
            throw new InvalidDataException("Expected null binding rejection.");
        }
        catch (ArgumentNullException error) when (error.ParamName == "Offset") { }
        Check(invoked == 0, "Null callback was rejected after an effect.");
    }
}
