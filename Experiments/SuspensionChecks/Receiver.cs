// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static partial class Program
{
    private enum Outcome { Value, EarlyFault, LateFault, Invalid }
    private enum Stop { Never, Queued, Active, Cleanup }

    // A receiver holds its queue claim through cleanup even if it already
    // knows that the operation failed. Every transition uses a latch.
    private sealed class Receiver(Outcome outcome, Stop stop) : IDisposable
    {
        private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource started = Gate(), answer = Gate(), cleaning = Gate(), release = Gate();
        private readonly CancellationTokenSource cancel = new();
        private readonly AsyncEntryLog log = new();
        private readonly IOException fault = new(outcome.ToString());
        private Task<object> work = null!;
        private int calls;
        internal bool Started => started.Task.IsCompleted;

        internal void Start(LinkedEntry entry, EffectDomain effects, bool reference)
        {
            var runner = new AsyncEntryRunner(entry, Invoke, effects);
            work = reference ? runner.RunCheckedAsync([37], cancel.Token, log: log) :
                runner.RunAsync([37], cancel.Token, log: log);
        }

        private async Task<object> Invoke(HostBinding binding, object[] args, CancellationToken token)
        {
            Check(binding.Contract.Name == "host.Commit" && args is [37] && !token.IsCancellationRequested,
                "incorrect receiver handoff");
            Interlocked.Increment(ref calls);
            started.SetResult();
            try
            {
                await answer.Task;
                if (outcome == Outcome.EarlyFault) throw fault;
            }
            finally
            {
                cleaning.SetResult();
                await release.Task;
                Check(token.IsCancellationRequested == (stop != Stop.Never), "incorrect cancellation signal");
            }
            if (outcome == Outcome.LateFault) throw fault;
            return outcome == Outcome.Invalid ? "invalid" : 74;
        }

        internal async Task Settle(Receiver? next = null)
        {
            if (stop == Stop.Queued)
                cancel.Cancel();
            else
            {
                await started.Task;
                if (stop == Stop.Active) cancel.Cancel();
                answer.SetResult();
                await cleaning.Task;
                if (stop == Stop.Cleanup) cancel.Cancel();
                Check(!work.IsCompleted && !log.Read().Finished && next?.Started != true, "receiver released early");
                release.SetResult();
            }
            Exception? error = null;
            object? result = null;
            try { result = await work; }
            catch (Exception observed) { error = observed; }
            if (stop != Stop.Never)
                Check(error is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token,
                    "incorrect terminal cancellation");
            else if (outcome == Outcome.Value)
                Check(result is 74 && error == null, "missing value");
            else if (outcome == Outcome.Invalid)
                Check(error is InvalidDataException, "invalid receiver output");
            else Check(ReferenceEquals(error, fault), "receiver fault changed");
            var saved = log.Read();
            Check(saved.Finished && !saved.Truncated && calls == (stop == Stop.Queued ? 0 : 1) &&
                saved.Events.Count(e => e.Phase == "started") == calls, "wrong receiver admissions");
        }

        public void Dispose() => cancel.Dispose();
    }

    private static async Task WithdrawBeforeDispatch(LinkedEntry entry, EffectDomain domain, bool reference, int workers)
    {
        context = $"queued cancellation, checked={reference}, workers={workers}";
        using var caller = new CancellationTokenSource();
        var queue = domain.Scope("shop");
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = queue.RunExclusiveAsync(_ => release.Task);
        int writes = 0;
        var log = new AsyncEntryLog();
        var runner = new AsyncEntryRunner(entry, (_, _, _) =>
        {
            Interlocked.Increment(ref writes);
            return Task.FromResult<object>(74);
        }, domain);
        var work = workers != 0 ? runner.RunScheduledAsync([37], new ReadyLoops(workers), reference, caller.Token, log: log)
            : reference ? runner.RunCheckedAsync([37], caller.Token, log: log)
            : runner.RunAsync([37], caller.Token, log: log);
        Check(queue.Waiting == 1, "write did not queue");
        var next = queue.RunExclusiveAsync(_ => Task.FromResult(true));

        // Callbacks run newest first. Hand off the receiver and let the next
        // claim through before the runner's cancellation callback can run.
        using var registration = caller.Token.Register(() =>
        {
            release.SetResult(true);
            Check(next.Wait(TimeSpan.FromSeconds(5)), "receiver handoff stalled");
        });
        caller.Cancel();
        await holder;
        Exception? failure = null;
        try { await work; }
        catch (Exception error) { failure = error; }
        Check(failure is OperationCanceledException canceled && canceled.CancellationToken == caller.Token,
            "lost caller cancellation");
        var done = log.Read();
        Check(writes == 0 && done.Finished && !done.Truncated && done.Events.All(e => e.Phase != "started"),
            "dispatched a withdrawn write");
        Check(done.Events.Count(e => e.Phase == "cancel-requested") == 1 &&
            done.Events.Count(e => e is { Phase: "canceled", Occurrence: > 0 }) == 1 &&
            done.Events[^1] is { Phase: "canceled", Occurrence: 0 }, "missing cancellation evidence");
        Check(queue.Waiting == 0 && await queue.RunExclusiveAsync(_ => Task.FromResult(true)), "claim leaked");
    }

    private static async Task<int> Receivers()
    {
        var plan = Plan.Create([
            new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new Activity(2, Form.Apply, "host.Commit", "int", [1], [], [], Effect.Ordered, Resource: "orders")
        ], 2);
        var entry = new EntryRegistry([new("Probe.Apply", plan)]).Link(["Probe.Apply"],
            [new(new("host.Commit", ["int"], "int", Effect.Ordered, "orders"), "shop")])["Probe.Apply"];
        var domain = new EffectDomain();
        var queue = domain.Scope("shop");
        foreach (bool reference in new[] { false, true })
        foreach (int workers in new[] { 0, 1, 2 })
            await WithdrawBeforeDispatch(entry, domain, reference, workers);

        int count = 0;
        foreach (bool a in new[] { false, true })
        foreach (bool b in new[] { false, true })
        foreach (var stop1 in new[] { Stop.Never, Stop.Active, Stop.Cleanup })
        foreach (var stop2 in Enum.GetValues<Stop>())
        foreach (var x in Enum.GetValues<Outcome>())
        foreach (var y in Enum.GetValues<Outcome>())
        {
            if (stop2 == Stop.Queued && y != Outcome.Value) continue;
            context = $"receiver ({a},{stop1},{x}) then ({b},{stop2},{y})";
            using var first = new Receiver(x, stop1);
            using var second = new Receiver(y, stop2);
            first.Start(entry, domain, a);
            second.Start(entry, domain, b);
            Check(first.Started && !second.Started && queue.Waiting == 1, "missing exclusive claim");
            if (stop2 == Stop.Queued) await second.Settle();
            await first.Settle(second);
            if (stop2 != Stop.Queued) await second.Settle();
            Check(queue.Waiting == 0 && await queue.RunExclusiveAsync(_ => Task.FromResult(true)), "claim leaked");
            count++;
        }
        return count;
    }
}
