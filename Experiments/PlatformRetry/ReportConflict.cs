// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Calls;
using static Operation;

// A report and a correction arrive with the same logical request ID.
// Keep the submitted inputs even if the worker never received an answer.
internal static class ReportConflict
{
    private sealed record Report(string Job, string Id, long Version, int Rows)
    {
        public long Send(Invocation call, CancellationToken token) =>
            call.Run(Submit, [Job, Id, Version, 1L, Rows], token);

        public long Recover(Invocation call, CancellationToken token = default) =>
            call.Run(Resend, [Job, Id, Version, 1L, FormattableString.Invariant($"rows={Rows}")], token);
    }

    private sealed class LostReply : IOException;
    private enum Interrupt { LoseReply, CancelStage, CancelRetry }

    // Independent expected ledger after the two writers finish. Each job
    // starts running at version 1, attempt 1 with just the Start receipt.
    private sealed record Expected(long Receipt, string Output, string? Publication, int State, long Version);

    public static async Task CheckAsync(Calls calls)
    {
        await Race(calls, "correction", 1, Interrupt.LoseReply, new(2, "rows=42", "rows=42", 3, 2));
        await Race(calls, "cancel-stage", 1, Interrupt.CancelStage, new(2, "rows=43", "rows=43", 3, 2));
        await Race(calls, "cancel-retry", 1, Interrupt.CancelRetry, new(2, "rows=42", "rows=42", 3, 2));
        await Race(calls, "stale-report", 0, Interrupt.LoseReply, new(-2, "rows=42", null, 2, 1));
        Limits(calls);
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
    }

    private static void Expect<T>(Func<long> action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static async Task Race(Calls calls, string job, long version, Interrupt fault, Expected expected)
    {
        var original = new Report(job, "send", version, 42);
        var edited = new Report(job, "send", 1, 43);
        Check(calls.Store.Commit(new(job, "start", Start, 0, 0)) == 1, job);
        var first = calls.New();
        var second = calls.New();
        var queue = calls.Domain.Scope("reports");
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(watchdog.Token);
        bool cancelStage = fault == Interrupt.CancelStage;
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // While each read owns the receiver, wait for exactly one queued
        // callback. First the correction's read, then the original's write.
        // FIFO admission forces both to see cursor 1 and the original to
        // write first. The watchdog is only a deadlock guard.
        void WaitForPeer()
        {
            var spin = new SpinWait();
            while (queue.Waiting == 0)
            {
                watchdog.Token.ThrowIfCancellationRequested();
                spin.SpinOnce();
            }
            Check(queue.Waiting == 1, job + " unexpected waiter");
        }
        first.AfterRead = () => { first.AfterRead = null; reading.SetResult(); WaitForPeer(); };
        second.AfterRead = () => { second.AfterRead = null; WaitForPeer(); };
        int stages = 0;
        first.BeforeCommit = () => { stages++; if (cancelStage) stop.Cancel(); };
        second.BeforeCommit = () => stages++;
        if (!cancelStage) first.BeforeReply = () => throw new LostReply();
        if (fault == Interrupt.CancelRetry) second.BeforeReply = stop.Cancel;

        var submit = Task.Run(() =>
        {
            if (cancelStage) Expect<OperationCanceledException>(() => original.Send(first, stop.Token));
            else Expect<LostReply>(() => original.Send(first, watchdog.Token));
        });
        // Surface any pre-read failure instead of waiting for the watchdog.
        await Task.WhenAny(reading.Task, submit).WaitAsync(watchdog.Token);
        try
        {
            Check(reading.Task.IsCompleted, job + " no initial read");
            if (cancelStage) Check(edited.Recover(second, watchdog.Token) == 2, job);
            else if (fault == Interrupt.CancelRetry)
                Expect<OperationCanceledException>(() => edited.Recover(second, stop.Token));
            else Expect<ChangedRequest>(() => edited.Recover(second, watchdog.Token));
        }
        finally { await submit; }
        watchdog.Token.ThrowIfCancellationRequested();
        Check(stages == (cancelStage ? 2 : 1), job + " unexpected staged writes");
        Check(queue.Waiting == 0 && stop.IsCancellationRequested == (fault != Interrupt.LoseReply), job);
        Check(cancelStage ? first.Trace is ["read 1", "write 1"] :
            first.Trace.SequenceEqual(["read 1", "write 1", $"reply {expected.Receipt}"]), job + " first");
        Check(fault switch
        {
            Interrupt.CancelStage => second.Trace is ["read 1", "write 1", "reply 2"],
            Interrupt.CancelRetry => second.Trace is ["read 1", "write 1", "reply 0"],
            _ => second.Trace is ["read 1", "write 1", "reply 0", "read 2", "write 2"]
        }, job + " correction " + string.Join(", ", second.Trace));

        var saved = calls.Store.Read(job);
        var answer = saved.Receipts["send"];
        Check(saved.Receipts.Count == 2 && saved.State == expected.State && saved.Version == expected.Version &&
            saved.Attempt == 1 && answer.Number == expected.Receipt && answer.Publication == expected.Publication &&
            answer.Input == new Command(job, "send", Finish, version, 1, expected.Output) &&
            saved.Receipts["start"].Publication == null, job + " unexpected ledger");

        // Redeliver both inputs through fresh invocations after the interruption.
        var winner = cancelStage ? edited : original;
        var loser = cancelStage ? original : edited;
        var retry = calls.New();
        retry.BeforeCommit = () => throw new Exception(job + " replay staged a write");
        Expect<ChangedRequest>(() => loser.Recover(calls.New()));
        Check(winner.Recover(retry) == expected.Receipt &&
            retry.Trace.SequenceEqual(["read 2", "write 2", $"reply {expected.Receipt}"]) &&
            ReferenceEquals(saved, calls.Store.Read(job)),
            job + " replay changed the ledger");

        // A lost rejection also binds the ID. A current worker can settle
        // the job only with a new request, without rewriting that rejection.
        if (expected.Receipt < 0)
        {
            Check((edited with { Id = "new" }).Recover(calls.New()) == 3, job);
            var final = calls.Store.Read(job);
            Check(original.Recover(calls.New()) == -2 && final.Receipts.Count == 3 &&
                final.State == 3 && final.Version == 2 && final.Attempt == 1 &&
                final.Receipts["send"] == answer && final.Receipts["new"].Publication == "rows=43" &&
                final.Receipts.Values.Count(r => r.Publication != null) == 1 &&
                ReferenceEquals(final, calls.Store.Read(job)), job + " rejection lost");
        }
    }

    private static void Limits(Calls calls)
    {
        // The key limits count UTF-16 code units. The payload limit counts UTF-8 bytes.
        string job = string.Concat(Enumerable.Repeat("🎬", 64));
        string id = new('r', 128), output = new('é', 2048);
        Check(calls.Store.Commit(new(job, "start", Start, 0, 0)) == 1, "limit start");
        long Send(string key, string request, string text) =>
            calls.New().Run(Resend, [key, request, 1L, 1L, text]);
        var initial = calls.Store.Read(job);
        Expect<InvalidDataException>(() => Send(job + "x", id, output));
        Expect<InvalidDataException>(() => Send(job, id + "x", output));
        Expect<InvalidDataException>(() => Send(job, id, output + "x"));
        Check(ReferenceEquals(initial, calls.Store.Read(job)) && calls.Store.Read(job + "x") == Job.Empty,
            "invalid input consumed a request");
        Check(Send(job, id, output) == 2, "boundary publication");
        var saved = calls.Store.Read(job);
        Check(Send(job, id, output) == 2 && ReferenceEquals(saved, calls.Store.Read(job)) &&
            saved.Receipts.Count == 2 && saved.Receipts[id].Publication == output, "boundary replay");
    }
}
