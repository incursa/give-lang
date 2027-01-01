// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class Program
{
    private static async Task Stops()
    {
        var sample = Case.All().First(e => e.Name == "field and alias");
        foreach (bool reference in new[] { true, false })
        {
            context = $"stop and provider drain, checked={reference}";
            await External(reference);
            var full = await Quota(sample, reference, 4096);
            for (int capacity = 1; capacity <= full.Count; capacity++)
            {
                var prefix = await Quota(sample, reference, capacity);
                Check(prefix.SequenceEqual(full.Take(capacity)), "recording changed before clipping");
            }
        }
    }

    private static async Task<IReadOnlyList<AsyncEntryLog.Event>> Quota(Case sample, bool reference, int capacity)
    {
        context = $"quota drain, checked={reference}, capacity={capacity}";
        var pending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0, withdrawn = 0;
        var log = new AsyncEntryLog(capacity);
        var runner = new AsyncEntryRunner(sample.Entry, (_, _, token) =>
        {
            starts++;
            token.Register(() =>
            {
                Interlocked.Increment(ref withdrawn);
                throw new IOException("Provider cancellation observer failed.");
            });
            return pending.Task;
        }, callLimit: 1);
        var work = reference ? runner.RunCheckedAsync([1], log: log) : runner.RunAsync([1], log: log);
        var held = log.Read();
        Check(starts == 1 && withdrawn == 1 && !work.IsCompleted && !held.Finished, "missing drain");
        var saved = held.Events.ToArray();
        var changed = log.WaitForChangeAsync(saved.Length);
        Check(changed.IsCompletedSuccessfully == held.Truncated, "unexpected wakeup during drain");
        pending.SetException(new FormatException("Late provider fault."));
        Exception? failure = null;
        try { await work; }
        catch (Exception error) { failure = error; }
        Check(failure is EntryCallLimitException, $"lost primary quota refusal to {failure}");
        await changed;
        var done = log.Read();
        Check(done.Finished && starts == 1 && withdrawn == 1, "incomplete quota drain");
        Check(!held.Finished && held.Events.SequenceEqual(saved) && done.Events.Take(saved.Length).SequenceEqual(saved),
            "published prefix changed during drain");
        // The late provider fault and the request refusal are separate events.
        string[] phases = ["admitted", "started", "pending", "cancel-callback-failed", "failed", "failed"];
        Check(held.Truncated == (capacity < phases.Length - 2) && saved.Length == Math.Min(capacity, phases.Length - 2)
            && done.Truncated == (capacity < phases.Length)
            && done.Events.Select(e => e.Phase).SequenceEqual(phases.Take(capacity)), "incorrect quota recording");
        if (!done.Truncated)
            Check(done.Events[^2].Occurrence > 0 && done.Events[^1] is { Phase: "failed", Occurrence: 0 } &&
                done.Events.Count(e => e.Phase == "cancel-callback-failed") == 1, "missing stop evidence");
        return done.Events;
    }

    private static async Task External(bool reference)
    {
        var selected = Case.All().First(e => e.Name == "ready result 1");
        var domain = new EffectDomain();
        foreach (int capacity in new[] { 1, 20 })
        {
            var log = new AsyncEntryLog(capacity);
            using var external = new CancellationTokenSource();
            var pending = new TaskCompletionSource<object>();
            bool finishedInsideCallback = false;
            var runner = new AsyncEntryRunner(selected.Entry, (_, _, token) =>
            {
                // The last callback runs first and can reenter the runner.
                token.Register(() => throw new IOException("receiver cancellation failed"));
                token.Register(() =>
                {
                    pending.SetCanceled(token);
                    finishedInsideCallback = log.Read().Finished;
                });
                return pending.Task;
            }, domain);
            var work = reference ? runner.RunCheckedAsync([1], external.Token, log: log) :
                runner.RunAsync([1], external.Token, log: log);
            external.Cancel();
            Exception? failure = null;
            try { await work; }
            catch (Exception error) { failure = error; }
            Check(failure is OperationCanceledException stop && stop.CancellationToken == external.Token &&
                !finishedInsideCallback, $"callback escaped onto caller or early completion {failure}");
            var done = log.Read();
            Check(done.Finished && (capacity == 1 ? done.Truncated && done.Events.Count == 1 :
                !done.Truncated && done.Events[^1].Phase == "canceled" &&
                done.Events.Count(e => e.Phase == "cancel-requested") == 1 &&
                done.Events.Count(e => e.Phase == "cancel-callback-failed") == 1), "incomplete cancellation evidence");
            Check(await domain.Scope("receiver").RunExclusiveAsync(_ => Task.FromResult(true)), "receiver leaked");
        }
    }
}
