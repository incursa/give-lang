using Matched;
using Monad.Runtime;

namespace AsyncChecks;

internal static class BoundaryOrderChecks
{
    private sealed class Foreign : SynchronizationContext { }

    private static void Require(bool ok, string what)
    {
        if (!ok) throw new InvalidDataException("Balance restoration order, " + what);
    }

    public static async Task Test()
    {
        foreach (bool trace in new[] { false, true })
        foreach (bool install in new[] { false, true })
        foreach (bool suppress in new[] { false, true })
        foreach (bool both in new[] { false, true })
        foreach (bool reverse in both ? new[] { false, true } : new[] { false })
        foreach (int side in new[] { 1, 2 })
        foreach (bool restoreFirst in new[] { false, true })
            await One(trace, install, suppress, both, reverse, side, restoreFirst).ConfigureAwait(false);
    }

    // There are five observable method restorations. The sixth belongs to
    // the caller. An asynchronous release followed immediately by an await
    // would race that last restoration against the final token check. Force
    // both orders separately without using a delay to choose the winner.
    private static async Task One(bool trace, bool install, bool suppress,
        bool both, bool reverse, int side, bool restoreFirst)
    {
        var prior = SynchronizationContext.Current;
        using var recording = trace ? CallbackTrace.Begin() : null;
        using var caller = new CancellationTokenSource();
        var left = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var right = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var locals = new AsyncLocal<int>[6];
        int restored = 0, calls = 0;
        AsyncLocal<int> Make(int n) => new(change =>
        {
            if (!change.ThreadContextChanged || change.PreviousValue != 1 || change.CurrentValue != 0 ||
                Interlocked.CompareExchange(ref restored, n + 1, n) != n) return;
            if (install) SynchronizationContext.SetSynchronizationContext(new Foreign());
            if (n + 1 == locals.Length) caller.Cancel();
            else locals[n + 1].Value = 1;
        });
        for (int i = 0; i < locals.Length; i++) locals[i] = Make(i);

        Task<int> Provider(int input, CancellationToken token)
        {
            int n = ++calls;
            Require(n <= 2 && token == caller.Token && !token.IsCancellationRequested, "admission");
            if (n == side) locals[0].Value = 1;
            if (both || n == side) return n == 1 ? left.Task : right.Task;
            return Task.FromResult(n == 1 ? 6 : 4);
        }

        Task<int>? pending = null;
        void Release()
        {
            void Finish(bool second)
            {
                if (second) right.SetResult(4);
                else left.SetResult(6);
            }
            if (both)
            {
                Finish(reverse);
                Require(!pending!.IsCompleted, "did not drain the other provider");
                Finish(!reverse);
            }
            else Finish(side == 2);
        }

        async Task<int> Invoke()
        {
            Task<int> Start() => Flows.Balance(17, Provider, Provider, caller.Token);
            if (suppress) { using (ExecutionContext.SuppressFlow()) pending = Start(); }
            else pending = Start();
            Require(calls == 2 && !pending.IsCompleted && !caller.IsCancellationRequested, "unexpected settlement");
            Require(Volatile.Read(ref restored) == 5 && locals[5].Value == 1, "method boundaries");
            if (restoreFirst) return await pending.ConfigureAwait(false);

            // Finish before leaving this caller's context. No provider
            // depends on the blocked caller or its synchronization context.
            Release();
            return pending.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        }

        // The callback installs a context on the thread that entered Invoke.
        // Restore it here, before a continuation can resume on another thread.
        Task<int> task;
        try { task = Invoke(); }
        finally { SynchronizationContext.SetSynchronizationContext(prior); }
        if (task.IsFaulted) await task.ConfigureAwait(false);
        Require(caller.IsCancellationRequested && Volatile.Read(ref restored) == 6, "outer restoration");
        if (restoreFirst)
        {
            Require(!task.IsCompleted, "canceled before drain");
            Release();
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                throw new InvalidDataException("Balance published a value after cancellation.");
            }
            catch (OperationCanceledException error)
            {
                Require(error.CancellationToken == caller.Token && task.IsCanceled, "cancellation identity");
            }
        }
        else Require(task.IsCompletedSuccessfully && task.Result == 10, "retroactive cancellation");
        Require(calls == 2 && locals.All(x => x.Value == 0), "ambient value escaped");
    }
}
