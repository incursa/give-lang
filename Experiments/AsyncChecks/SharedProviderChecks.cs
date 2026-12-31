using Matched;
using Monad.Runtime;

namespace AsyncChecks;

internal static class SharedProviderChecks
{
    // One operation can satisfy two different imports. Each still owns a
    // settlement and its own place in an aggregate, even on a late cancel.
    internal static async Task Test()
    {
        foreach (bool tracing in new[] { false, true })
        foreach (bool queued in new[] { false, true })
        foreach (bool cancel in new[] { false, true })
        foreach (bool fault in new[] { false, true })
        {
            using var caller = new CancellationTokenSource();
            using var trace = tracing ? CallbackTrace.Begin() : null;
            var shared = new TaskCompletionSource<int>(queued
                ? TaskCreationOptions.RunContinuationsAsynchronously : TaskCreationOptions.None);
            var scope = new AsyncLocal<int> { Value = 5 };
            int requests = 0;
            Task<int> Read(int id, CancellationToken token)
            {
                Check(id == 5 && scope.Value == 5 && token == caller.Token);
                scope.Value = 60 + ++requests;
                if (requests == 1)
                {
                    using var innerTrace = CallbackTrace.Begin();
                    var nested = Flows.Balance(3,
                        (x, _) => Task.FromResult(x + 1),
                        (x, _) => Task.FromResult(x + 2), default);
                    Check(nested.IsCompletedSuccessfully && nested.Result == 9);
                    Check(innerTrace.Snapshot().Length == 4);
                }
                return shared.Task;
            }

            var result = Flows.Balance(5, Read, Read, caller.Token);
            Check(requests == 2 && scope.Value == 5 && !result.IsCompleted);
            if (cancel) caller.Cancel();
            Check(!result.IsCompleted);
            var cause = new IOException("shared provider");
            using (var release = CallbackTrace.Begin())
            {
                scope.Value = 8;
                if (fault) shared.SetException(cause);
                else shared.SetResult(7);
                try
                {
                    int sum = await result;
                    Check(!cancel && !fault && sum == 14);
                }
                catch (AggregateException error) when (fault)
                {
                    Check(result.IsFaulted && error.InnerExceptions is [var left, var right] &&
                        ReferenceEquals(left, cause) && ReferenceEquals(right, cause));
                }
                catch (OperationCanceledException error) when (!fault && cancel)
                {
                    Check(result.IsCanceled && error.CancellationToken == caller.Token);
                }
                Check(scope.Value == 8 && release.Snapshot().Length == 0);
            }

            if (trace != null)
            {
                var events = trace.Snapshot();
                Check(events.Length == 4);
                foreach (int slot in new[] { 2, 3 })
                    Check(events.Where(e => e.Slot == slot).Select(e => e.Phase)
                        .SequenceEqual(["start", fault ? "failed" : "ok"]));
            }
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException("Shared provider settlement or context changed.");
    }
}
