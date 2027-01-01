// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;
using Quoting;

namespace ServiceParity;

internal static class BoundaryChecks
{
    // Cancellation requested between Run's entry check and a read must be
    // delivered through the returned ValueTask, even to a custom sequence.
    private readonly struct Probe(bool binary, CancellationTokenSource caller, Action delivered) : IAsyncSequence
    {
        public bool Advance(AsyncSequence call, ref int value, out ValueTask<int> pending)
        {
            caller.Cancel();
            pending = binary
                ? call.ReadTwo((_, _, _) => throw new Exception("entered ReadTwo"), 1, 2, 1, "Two")
                : call.ReadOne((_, _) => throw new Exception("entered ReadOne"), 1, 1, "One");
            if (pending.IsCanceled) delivered();
            return true;
        }
    }

    private static async Task<bool> PreCanceled(bool binary)
    {
        using var caller = new CancellationTokenSource();
        bool delivered = false;
        var probe = new Probe(binary, caller, () => delivered = true);
        using var trace = CallbackTrace.Begin();
        var task = AsyncSequence.Run(probe, "Probe", caller.Token);
        try { await task; }
        catch (OperationCanceledException e) when (e.CancellationToken == caller.Token)
        {
            return task.IsCanceled && delivered && trace.Snapshot().Length == 0;
        }
        return false;
    }

    private enum Reply { Throw, FaultedTask, Pending, Foreign, Null }

    private static async Task<(bool Outcome, bool Trace)> Failure(Reply mode)
    {
        using var caller = new CancellationTokenSource();
        using var trace = CallbackTrace.Begin();
        string? phaseOnExit = null;
        var local = new AsyncLocal<int>(change =>
        {
            if (change is { ThreadContextChanged: true, PreviousValue: 67, CurrentValue: 1 })
                phaseOnExit ??= trace.Snapshot().LastOrDefault()?.Phase;
        });
        local.Value = 1;
        var token = mode == Reply.Foreign ? new CancellationToken(true) : caller.Token;
        var original = new OperationCanceledException("gate", new IOException("reason"), token);
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> Gate(int _, CancellationToken unused)
        {
            local.Value = 67;
            if (mode == Reply.Null) return null!;
            if (mode == Reply.Pending) return pending.Task;
            caller.Cancel();
            if (mode == Reply.FaultedTask) return Task.FromException<int>(original);
            throw original;
        }

        var work = Service.Quote(37, Gate, Unexpected, Unexpected, caller.Token);
        if (mode == Reply.Pending)
        {
            if (work.IsCompleted) return (false, false);
            caller.Cancel();
            pending.SetException(original);
        }
        Exception? error = null;
        try { await work; }
        catch (Exception e) { error = e; }
        bool outcome = mode switch
        {
            Reply.Null => error is InvalidDataException && error.Message.Contains("null task", StringComparison.Ordinal),
            Reply.Foreign => error is InvalidDataException && ReferenceEquals(error.InnerException, original),
            _ => work.IsCanceled && ReferenceEquals(error, original)
        };
        string end = mode is Reply.Foreign or Reply.Null ? "failed" : "canceled";
        bool observed = local.Value == 1 && phaseOnExit == (mode == Reply.Pending ? "start" : end) &&
                        trace.Snapshot() is [{ Slot: 2, Phase: "start" }, { Slot: 2 } last] && last.Phase == end;
        return (outcome, observed);
    }

    private static Task<int> Unexpected(int value, CancellationToken token) =>
        throw new InvalidDataException("unexpected downstream callback");

    // The provider's execution context stays with its await. Restoring the
    // caller after settlement can run user code before the next admission.
    private static async Task<bool> OnRestore(bool tracing, bool suspend)
    {
        using var caller = new CancellationTokenSource();
        using var trace = tracing ? CallbackTrace.Begin() : null;
        int downstream = 0, armed = 1;
        var local = new AsyncLocal<int>(change =>
        {
            if (!change.ThreadContextChanged) return;
            // On suspension, observe re-entry into the provider context.
            // Its previous value depends on which thread runs the continuation.
            bool cancel = suspend ? change.CurrentValue == 67 :
                change.PreviousValue == 67 && trace?.Snapshot().LastOrDefault()?.Phase == "ok";
            // Unwinding an inline continuation may re-enter this context
            // even after the caller has finished. Trigger at most once.
            if (cancel && Interlocked.Exchange(ref armed, 0) == 1) caller.Cancel();
        });
        local.Value = 1;
        var outer = new SynchronizationContext();
        var changed = new SynchronizationContext();
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> Gate(int _, CancellationToken token)
        {
            local.Value = 67;
            SynchronizationContext.SetSynchronizationContext(changed);
            return suspend ? held.Task : Task.FromResult(1);
        }
        Task<int> Next(int n, CancellationToken token)
        {
            downstream++;
            return Task.FromResult(downstream == 1 ? 4 : n);
        }

        var prior = SynchronizationContext.Current;
        Task<int> work;
        bool restored;
        SynchronizationContext.SetSynchronizationContext(outer);
        try
        {
            work = Service.Quote(37, Gate, Next, Next, caller.Token);
            restored = ReferenceEquals(SynchronizationContext.Current, outer) && local.Value == 1 &&
                       (!suspend || (!work.IsCompleted && !caller.IsCancellationRequested));
        }
        finally { SynchronizationContext.SetSynchronizationContext(prior); }
        if (suspend) held.SetResult(1);
        try { await work; }
        catch (OperationCanceledException e) when (e.CancellationToken == caller.Token)
        {
            return work.IsCanceled && restored && local.Value == 1 && downstream == 0 &&
                   (trace == null || trace.Snapshot() is [{ Slot: 2, Phase: "start" }, { Slot: 2, Phase: "ok" }]);
        }
        finally { Interlocked.Exchange(ref armed, 0); }
        return false;
    }

    private enum Settlement { Success, CancelOnReturn, ThrowCancellation }

    // The gate leaves both ambient contexts untouched when it returns.
    // Restoring its continuation from another context can still run user
    // code before the driver's own saved context is restored.
    private static async Task<bool> Foreign(bool tracing, bool posted, Settlement mode)
    {
        using var caller = new CancellationTokenSource();
        using var trace = tracing ? CallbackTrace.Begin() : null;
        var stopped = new OperationCanceledException("gate", caller.Token);
        var held = new TaskCompletionSource<int>(posted
            ? TaskCreationOptions.RunContinuationsAsynchronously : TaskCreationOptions.None);
        int armed = 0, read = 0, published = 0;
        var factor = new AsyncLocal<int> { Value = 4 };
        var owner = new AsyncLocal<int>(change =>
        {
            if (!change.ThreadContextChanged || change.CurrentValue != 1 ||
                Interlocked.Exchange(ref armed, 0) != 1) return;
            factor.Value = 67;
            if (mode != Settlement.Success) caller.Cancel();
        });
        owner.Value = 1;
        var work = Service.Quote(37, (_, _) => held.Task,
            (_, _) => Task.FromResult(read = factor.Value),
            (n, _) => { published = factor.Value; return Task.FromResult(n); }, caller.Token);
        if (work.IsCompleted) return false;

        owner.Value = 2;
        factor.Value = 8;
        await Task.Yield();
        Volatile.Write(ref armed, 1);
        if (mode == Settlement.ThrowCancellation) held.SetException(stopped);
        else held.SetResult(1);
        bool ok, notified;
        try
        {
            int result = await work;
            ok = mode == Settlement.Success && result == 3037 && read == 4 && published == 4;
        }
        catch (OperationCanceledException e) when (e.CancellationToken == caller.Token)
        {
            ok = work.IsCanceled && read == 0 && published == 0 &&
                (mode == Settlement.CancelOnReturn || mode == Settlement.ThrowCancellation && ReferenceEquals(e, stopped));
        }
        finally { notified = Interlocked.Exchange(ref armed, 0) == 0; }
        return ok && notified && owner.Value == 2 && factor.Value == 8;
    }

    internal static async Task Run()
    {
        List<string> failures = [];
        if (!await PreCanceled(false)) failures.Add("ReadOne cancellation delivery");
        if (!await PreCanceled(true)) failures.Add("ReadTwo cancellation delivery");
        foreach (var mode in Enum.GetValues<Reply>())
        {
            var failure = await Failure(mode);
            if (!failure.Outcome) failures.Add($"{mode} failure identity");
            if (!failure.Trace) failures.Add($"{mode} notification phase");
        }
        if (!await OnRestore(true, false)) failures.Add("completed gate restoration");
        if (!await OnRestore(true, true)) failures.Add("suspended gate restoration");
        if (!await OnRestore(false, true)) failures.Add("untraced gate restoration");
        foreach (bool tracing in new[] { false, true })
        foreach (bool posted in new[] { false, true })
        foreach (var mode in Enum.GetValues<Settlement>())
            if (!await Foreign(tracing, posted, mode))
                failures.Add($"foreign settlement {mode} tracing={tracing} posted={posted}");
        if (failures.Count > 0) throw new InvalidDataException(string.Join(", ", failures));
    }
}
