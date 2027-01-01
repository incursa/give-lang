// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace AsyncChecks;

internal static class SequenceChecks
{
    private static readonly AsyncLocal<int> Context = new();

    private struct TwoReads(Func<int, CancellationToken, Task<int>> first,
        Func<int, CancellationToken, Task<int>> second) : IAsyncSequence
    {
        private int position;

        public bool Advance(AsyncSequence call, ref int value, out ValueTask<int> pending)
        {
            switch (position++)
            {
                case 0:
                    pending = call.ReadOne(first, 5, 1, "first");
                    return true;
                case 1:
                    pending = call.ReadOne(second, value, 2, "second");
                    return true;
                default:
                    pending = default;
                    return false;
            }
        }
    }

    public static async Task Test()
    {
        Context.Value = 7;
        using (var trace = CallbackTrace.Begin())
        {
            Task<int> First(int value, CancellationToken token)
            {
                if (value != 5 || Context.Value != 7 || token.CanBeCanceled)
                    throw new InvalidDataException("Wrong first completed provider context.");
                Context.Value = 99;
                return Task.FromResult(11);
            }
            Task<int> Second(int value, CancellationToken token)
            {
                if (value != 11 || Context.Value != 7 || token.CanBeCanceled)
                    throw new InvalidDataException("The first provider changed the second provider's context.");
                return Task.FromResult(17);
            }
            var completed = AsyncSequence.Run(new TwoReads(First, Second), "sequence", default);
            if (!completed.IsCompletedSuccessfully || await completed != 17 || Context.Value != 7)
                throw new InvalidDataException("Completed sequence changed its result or caller context.");
            var events = trace.Snapshot();
            if (!events.Select(e => e.Phase).SequenceEqual(["start", "ok", "start", "ok"]))
                throw new InvalidDataException("Completed sequence changed trace order.");
        }

        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var waiting = AsyncSequence.Run(new TwoReads((_, _) => { calls++; return held.Task; },
            (value, _) => { calls++; return Task.FromResult(value + 1); }), "sequence", default);
        if (waiting.IsCompleted || calls != 1)
            throw new InvalidDataException("A pending provider failed to suspend its successor.");
        held.SetResult(20);
        if (await waiting != 21 || calls != 2)
            throw new InvalidDataException("Pending sequence did not resume exactly once.");

        var failure = new IOException("provider");
        var faulted = AsyncSequence.Run(new TwoReads((_, _) => Task.FromException<int>(failure),
            (_, _) => throw new InvalidDataException("Started after failure.")), "sequence", default);
        try { await faulted; throw new InvalidDataException("Expected provider failure."); }
        catch (IOException error) when (ReferenceEquals(error, failure)) { }

        using var stop = new CancellationTokenSource();
        var cleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = AsyncSequence.Run(new TwoReads((_, _) => cleanup.Task,
            (_, _) => throw new InvalidDataException("Started after cancellation.")), "sequence", stop.Token);
        stop.Cancel();
        if (canceled.IsCompleted) throw new InvalidDataException("Cancellation skipped provider cleanup.");
        cleanup.SetResult(3);
        try { await canceled; throw new InvalidDataException("Expected cancellation."); }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
    }
}
