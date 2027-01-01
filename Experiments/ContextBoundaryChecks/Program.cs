// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;
using Read = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace ContextBoundaryChecks;

static class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    // Mirror generated Advance, including its inline success path. Static
    // dispatch to either public entry tests both contracts without IL emission.
    private struct Chain(bool binary, Read first, Read? next, Action<ValueTask<int>>? inspect) : IAsyncSequence
    {
        private int index;
        public bool Advance(AsyncSequence call, ref int value, out ValueTask<int> pending)
        {
            while (index == 0 || (index == 1 && next != null))
            {
                var provider = index == 0 ? first : next!;
                int x = index++ == 0 ? 5 : value;
                pending = binary
                    ? call.ReadTwo((a, b, token) => provider(a + b, token), x - 2, 2, index, "Binary")
                    : call.ReadOne(provider, x, index, "Unary");
                inspect?.Invoke(pending);
                if (!pending.IsCompletedSuccessfully) return true;
                value = pending.Result;
            }
            pending = default;
            return false;
        }
    }

    private static Task<int> Run(bool binary, Read first, Read? next = null,
        CancellationToken token = default, Action<ValueTask<int>>? inspect = null) =>
        AsyncSequence.Run(new Chain(binary, first, next, inspect), "Probe", token);

    private static async Task<Exception> Failure(Task<int> work)
    {
        try { await work.ConfigureAwait(false); }
        catch (Exception e) { return e; }
        throw new InvalidDataException("Expected a failed or canceled invocation.");
    }

    private static void CheckTrace(CallbackTrace? trace, params string[] expected)
    {
        if (trace == null) return;
        var events = trace.Snapshot();
        Check(events.Select(e => $"{e.Slot}:{e.Phase}").SequenceEqual(expected) &&
              events.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, events.Length)),
            "Wrong callback trace: " + string.Join(",", events.Select(e => $"{e.Slot}:{e.Phase}")));
    }

    // No await while a suppression token or synchronization context is installed.
    private static void Reentrant(bool binary, bool suppress)
    {
        var local = new AsyncLocal<int> { Value = 1 };
        var original = SynchronizationContext.Current;
        var outer = new SynchronizationContext();
        var inner = new SynchronizationContext();
        void Verify(int n, SynchronizationContext expected, bool flowSuppressed)
        {
            Check(local.Value == n && SynchronizationContext.Current == expected &&
                  ExecutionContext.IsFlowSuppressed() == flowSuppressed, "Ambient state leaked");
        }
        Task<int> First(int x, CancellationToken token)
        {
            Verify(1, outer, suppress);
            if (suppress) ExecutionContext.RestoreFlow();
            else ExecutionContext.SuppressFlow();
            SynchronizationContext.SetSynchronizationContext(inner);
            local.Value = 2;
            var nested = Run(!binary, (y, _) =>
            {
                Verify(2, inner, !suppress);
                local.Value = 3;
                SynchronizationContext.SetSynchronizationContext(null);
                return Task.FromResult(y + x);
            });
            Check(nested.IsCompletedSuccessfully && nested.Result == 10, "Reentrant read failed");
            Verify(2, inner, !suppress);
            return nested;
        }
        Task<int> Next(int x, CancellationToken token)
        {
            Verify(1, outer, suppress);
            return Task.FromResult(x + 1);
        }
        var control = suppress ? ExecutionContext.SuppressFlow() : default;
        SynchronizationContext.SetSynchronizationContext(outer);
        try
        {
            if (suppress) Check(ExecutionContext.Capture() == null, "Expected null capture");
            var task = Run(binary, First, Next);
            Verify(1, outer, suppress);
            Check(task.IsCompletedSuccessfully && task.Result == 11, "Reentrant chain failed");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
            if (suppress) control.Undo();
        }
    }

    // The final provider can cancel the invocation from an AsyncLocal restore.
    // A matching but as-yet uncanceled OCE must already be classified as failed.
    private static async Task Restore(bool binary, bool tracing, bool throws)
    {
        using var stop = new CancellationTokenSource();
        var original = new OperationCanceledException(stop.Token);
        using var trace = tracing ? CallbackTrace.Begin() : null;
        string? phase = null;
        int once = 1;
        var local = new AsyncLocal<int>(change =>
        {
            if (change is { ThreadContextChanged: true, PreviousValue: 2, CurrentValue: 1 } &&
                Interlocked.Exchange(ref once, 0) == 1)
            {
                phase = trace?.Snapshot().LastOrDefault()?.Phase;
                stop.Cancel();
            }
        });
        local.Value = 1;
        var work = Run(binary, (x, _) =>
        {
            local.Value = 2;
            return throws ? throw original : Task.FromResult(x);
        }, token: stop.Token);
        var error = await Failure(work);
        Check(local.Value == 1 && stop.IsCancellationRequested, "Missing restoration");
        Check(throws ? work.IsFaulted && error is InvalidDataException && error.InnerException == original
            : work.IsCanceled && error is OperationCanceledException oce && oce.CancellationToken == stop.Token,
            "Restoration changed the outcome");
        string expected = throws ? "failed" : "ok";
        Check(!tracing || phase == expected, "Settlement delayed until after restoration");
        CheckTrace(trace, "1:start", "1:" + expected);
    }

    // Even an unchanged provider and ConfigureAwait(false) need a separate
    // settlement continuation. A notification on entry can mutate another
    // local. The next provider must enter the original caller context.
    private static async Task ForeignCompletion(bool binary, bool tracing, bool omitSettlement = false)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        var changed = new AsyncLocal<int>();
        int armed = 0, observed = -1;
        var marker = new AsyncLocal<int>(change =>
        {
            if (change.ThreadContextChanged && change.CurrentValue == 1 &&
                Interlocked.Exchange(ref armed, 0) == 1)
                changed.Value = 93;
        });
        marker.Value = 1;
        var held = new TaskCompletionSource<int>();
        Task<int> Next(int x, CancellationToken _)
        {
            observed = changed.Value;
            return Task.FromResult(x + 1);
        }
        // Negative control removes only the intermediate settlement for
        // a provider that did not change any local before returning its task.
        var work = omitSettlement ? Bare((_, _) => held.Task, Next, default) :
            Run(binary, (_, _) => held.Task, Next);
        Check(!work.IsCompleted && observed == -1, "Ran past a held read");
        CheckTrace(trace, "1:start");
        var thread = new Thread(() =>
        {
            marker.Value = 2;
            Volatile.Write(ref armed, 1);
            held.SetResult(15);
        });
        thread.UnsafeStart();
        thread.Join();
        Check(await work == 16 && armed == 0 && observed == (omitSettlement ? 93 : 0) && changed.Value == 0,
            "Notification escaped from foreign settlement");
        CheckTrace(trace, "1:start", "1:ok", "2:start", "2:ok");
    }

    private static async Task Held(bool binary, bool tracing, bool cancelOnResume)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var stop = new CancellationTokenSource();
        int entered = 0;
        var local = new AsyncLocal<int>(change =>
        {
            if (change.ThreadContextChanged && change.CurrentValue == 2 &&
                Interlocked.Exchange(ref entered, 1) == 0 && cancelOnResume) stop.Cancel();
        });
        local.Value = 1;
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Run(binary, (_, _) =>
        {
            local.Value = 2;
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            return held.Task;
        }, (_, _) => throw new InvalidDataException("Unexpected successor"), stop.Token);
        Check(!work.IsCompleted && local.Value == 1 && entered == 0, "Failed to restore at suspension");
        CheckTrace(trace, "1:start");
        if (!cancelOnResume) stop.Cancel();
        Check(!work.IsCompleted, "Returned without draining an admitted read");
        held.SetResult(9);
        var error = await Failure(work);
        Check(entered == 1 && work.IsCanceled && error is OperationCanceledException canceled &&
            canceled.CancellationToken == stop.Token, "Lost provider context or caller cancellation");
        CheckTrace(trace, "1:start", "1:ok");
    }

    private readonly struct CancelBeforeRead(bool binary, CancellationTokenSource source, Action delivered)
        : IAsyncSequence
    {
        public bool Advance(AsyncSequence call, ref int value, out ValueTask<int> pending)
        {
            source.Cancel();
            pending = binary
                ? call.ReadTwo((_, _, _) => throw new Exception("Admitted canceled read"), 1, 2, 1, "Two")
                : call.ReadOne((_, _) => throw new Exception("Admitted canceled read"), 1, 1, "One");
            if (pending.IsCanceled) delivered();
            return true;
        }
    }

    private static async Task Invalid(bool binary, bool tracing)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var source = new CancellationTokenSource();
        bool delivered = false;
        var canceled = AsyncSequence.Run(new CancelBeforeRead(binary, source, () => delivered = true),
            "Canceled", source.Token);
        Check(await Failure(canceled) is OperationCanceledException oce && oce.CancellationToken == source.Token &&
            delivered && canceled.IsCanceled, "Read did not return a canceled ValueTask");
        CheckTrace(trace);
        var missing = Run(binary, (_, _) => null!);
        Check(await Failure(missing) is InvalidDataException { Message: "A CLR read returned a null task." },
            "Wrong null task error");
        CheckTrace(trace, "1:start", "1:failed");
    }

    private enum Reply { Throw, Fault, Held, Canceled }
    private enum Kind { Io, Same, Foreign, Unrequested }

    private static async Task Failures(bool binary, bool tracing, Reply reply, Kind kind)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var stop = new CancellationTokenSource();
        var token = kind == Kind.Foreign ? new CancellationToken(true) : stop.Token;
        Exception original = kind == Kind.Io ? new IOException("probe") :
            new OperationCanceledException("probe", new IOException("inner"), token);
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var local = new AsyncLocal<int> { Value = 1 };
        bool delivered = false;
        var work = Run(binary, (_, _) =>
        {
            local.Value = 2;
            if (kind != Kind.Unrequested) stop.Cancel();
            return reply switch
            {
                Reply.Throw => throw original,
                Reply.Fault => Task.FromException<int>(original),
                Reply.Canceled => Task.FromCanceled<int>(token),
                _ => held.Task
            };
        }, (_, _) => throw new InvalidDataException("Unexpected successor"), stop.Token,
        pending => delivered = local.Value == 1 && (reply == Reply.Held ? !pending.IsCompleted :
            kind == Kind.Same ? pending.IsCanceled : pending.IsFaulted));
        if (reply == Reply.Held)
        {
            Check(!work.IsCompleted, "Lost late failure");
            held.SetException(original);
        }
        var error = await Failure(work);
        bool matching = kind == Kind.Same;
        Check(delivered && work.IsCanceled == matching && work.IsFaulted != matching,
            "Wrong per-read or export task status");
        Exception cause = kind is Kind.Foreign or Kind.Unrequested
            ? (error as InvalidDataException)?.InnerException ?? throw new Exception("Unwrapped cancellation")
            : error;
        Check(reply == Reply.Canceled ? cause is TaskCanceledException t && t.CancellationToken == token :
            cause == original, "Failure identity lost");
        CheckTrace(trace, "1:start", matching ? "1:canceled" : "1:failed");
    }

    // Deliberately wrong lowering. A single async export isolates the caller
    // but cannot isolate siblings or run cancellation checks after restoration.
    private static async Task<int> Bare(Read read, Read next, CancellationToken token)
    {
        int x = await read(0, token).ConfigureAwait(false);
        int y = await next(x, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return y;
    }

    private static void Counterexamples()
    {
        using var stop = new CancellationTokenSource();
        var local = new AsyncLocal<int>(change =>
        {
            if (change is { ThreadContextChanged: true, PreviousValue: 2, CurrentValue: 1 }) stop.Cancel();
        });
        local.Value = 1;
        using (ExecutionContext.SuppressFlow())
        {
            var changed = new SynchronizationContext();
            var work = Bare((_, _) =>
            {
                local.Value = 2;
                SynchronizationContext.SetSynchronizationContext(changed);
                return Task.FromResult(0);
            }, (_, _) => Task.FromResult(SynchronizationContext.Current == changed ? local.Value : -1), stop.Token);
            Check(work.IsCompletedSuccessfully && work.Result == 2 && stop.IsCancellationRequested &&
                local.Value == 1, "Expected leaks and premature publication when isolation is omitted");
        }
    }

    public static async Task Main()
    {
        Counterexamples();
        await ForeignCompletion(false, false, omitSettlement: true);
        foreach (bool binary in new[] { false, true })
        {
            Reentrant(binary, false);
            Reentrant(binary, true);
            foreach (bool tracing in new[] { false, true })
            {
                await Invalid(binary, tracing);
                await Restore(binary, tracing, false);
                await Restore(binary, tracing, true);
                await ForeignCompletion(binary, tracing);
                await Held(binary, tracing, true);
                await Held(binary, tracing, false);
                foreach (Reply reply in Enum.GetValues<Reply>())
                foreach (Kind kind in Enum.GetValues<Kind>())
                    if (reply != Reply.Canceled || kind is Kind.Same or Kind.Foreign)
                        await Failures(binary, tracing, reply, kind);
            }
        }
        Console.WriteLine("PASS provider isolation, reentry, restoration, suspension, error identity and controls");
    }
}
