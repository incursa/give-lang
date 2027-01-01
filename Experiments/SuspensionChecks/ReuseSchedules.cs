// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Threading.Channels;
using Monad.Computation;
using Monad.MapExecution;

// A bounded, source-free oracle for overlapping calls on one AsyncEntryRunner.
// Request IDs and expected receipts are fixed here, independently of Plan.
// Channels and provider latches establish every asserted order; the timeout
// is only a hang guard, never a scheduling criterion.
internal static class ReuseSchedules
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource<object> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool yes, string detail)
    {
        if (!yes) throw new InvalidDataException("Reuse schedules: " + detail);
    }
    private static int Price(int request) => checked(request * 10);
    private static int Receipt(int request) => checked(100 + Price(request));
    private static async Task<T> Failure<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
    private static LinkedEntry Model()
    {
        var plan = Plan.Create([
            new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new Activity(2, Form.Apply, "host.Price", "int", [1], [], [], Effect.Read),
            new Activity(3, Form.Apply, "host.Save", "int", [2], [], [], Effect.Ordered, "ledger")
        ], 3);
        return new EntryRegistry([new("App.Run", plan)]).Link(["App.Run"], [
            new HostBinding(new("host.Price", ["int"], "int", Effect.Read)),
            new HostBinding(new("host.Save", ["int"], "int", Effect.Ordered, "ledger"), "ledger")
        ])["App.Run"];
    }
    private static Task<object> Run(AsyncEntryRunner runner, bool checkedMode, int request,
        CancellationToken token = default, AsyncEntryLog? log = null) => checkedMode
            ? runner.RunCheckedAsync([request], token, log: log)
            : runner.RunAsync([request], token, log: log);
    private static async Task WaitEvent(AsyncEntryLog log, string provider, string phase)
    {
        var snapshot = log.Read();
        while (!snapshot.Events.Any(e => e.Provider == provider && e.Phase == phase))
        {
            Check(!snapshot.Finished, "request finished before " + provider + "/" + phase);
            await log.WaitForChangeAsync(snapshot.Events.Count).WaitAsync(Limit);
            snapshot = log.Read();
        }
    }
    private static async Task<int> Next(ChannelReader<int> reader) =>
        await reader.ReadAsync().AsTask().WaitAsync(Limit);

    // Admission is logged immediately before the receiver queue registers
    // its waiter. Synchronize on the queue state itself before the cut.
    private static async Task WaitQueued(EffectDomain domain)
    {
        using var timeout = new CancellationTokenSource(Limit);
        var resource = domain.Scope("ledger");
        while (resource.Waiting != 1)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    internal static async Task Run()
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (int winner in new[] { 1, 2 })
        {
            await QueuedWithdrawal(checkedMode, winner).WaitAsync(Limit);
            await ActiveCleanup(checkedMode, winner, cancel: true, lateFault: false).WaitAsync(Limit);
            await ActiveCleanup(checkedMode, winner, cancel: true, lateFault: true).WaitAsync(Limit);
            await ActiveCleanup(checkedMode, winner, cancel: false, lateFault: true).WaitAsync(Limit);
        }
    }

    private static async Task QueuedWithdrawal(bool checkedMode, int winner)
    {
        int loser = 3 - winner;
        var domain = new EffectDomain();
        var reads = Channel.CreateUnbounded<int>();
        var saves = Channel.CreateUnbounded<int>();
        var readGates = new ConcurrentDictionary<int, TaskCompletionSource<object>>();
        var saveGates = new ConcurrentDictionary<int, TaskCompletionSource<object>>();
        var starts = new ConcurrentDictionary<(string, int), int>();
        var runner = new AsyncEntryRunner(Model(), (binding, args, token) =>
        {
            int value = (int)args.Single();
            Check(token.CanBeCanceled && !token.IsCancellationRequested, "late callback");
            if (binding.Contract.Name == "host.Price")
            {
                starts.AddOrUpdate(("Price", value), 1, (_, n) => n + 1);
                var reply = readGates.GetOrAdd(value, _ => Gate());
                reads.Writer.TryWrite(value);
                return reply.Task;
            }
            starts.AddOrUpdate(("Save", value), 1, (_, n) => n + 1);
            var receipt = saveGates.GetOrAdd(value, _ => Gate());
            saves.Writer.TryWrite(value);
            return receipt.Task;
        }, domain);
        using var stop = new CancellationTokenSource();
        var loserLog = new AsyncEntryLog();
        var first = Run(runner, checkedMode, 1, loser == 1 ? stop.Token : default,
            loser == 1 ? loserLog : null);
        var second = Run(runner, checkedMode, 2, loser == 2 ? stop.Token : default,
            loser == 2 ? loserLog : null);
        var initial = new[] { await Next(reads.Reader), await Next(reads.Reader) };
        Check(initial.Order().SequenceEqual([1, 2]), "two requests did not independently admit Price");

        readGates[winner].SetResult(Price(winner));
        Check(await Next(saves.Reader) == Price(winner), "winner Save did not start");
        readGates[loser].SetResult(Price(loser));
        await WaitEvent(loserLog, "host.Save", "admitted");
        await WaitQueued(domain);
        Check(!saves.Reader.TryRead(out _),
            "loser Save started while receiver was held");
        stop.Cancel();
        var canceled = loser == 1 ? first : second;
        var surviving = loser == 1 ? second : first;
        var error = await Failure<OperationCanceledException>(canceled.WaitAsync(Limit));
        Check(canceled.IsCanceled && error.CancellationToken == stop.Token &&
            starts.GetValueOrDefault(("Save", Price(loser))) == 0,
            "queued cancellation entered Save or lost external token");
        saveGates[Price(winner)].SetResult(Receipt(winner));
        Check((int)await surviving.WaitAsync(Limit) == Receipt(winner) &&
            domain.Scope("ledger").Waiting == 0, "surviving receipt or receiver release");

        // Reuse this exact runner after one canceled request. Nothing from
        // the prior stop may cancel or memoize a third independent call.
        var third = Run(runner, checkedMode, 3);
        Check(await Next(reads.Reader) == 3, "third Price did not start");
        readGates[3].SetResult(Price(3));
        Check(await Next(saves.Reader) == Price(3), "third Save did not start");
        saveGates[Price(3)].SetResult(Receipt(3));
        Check((int)await third.WaitAsync(Limit) == Receipt(3) &&
            domain.Scope("ledger").Waiting == 0, "third call inherited stopped or memoized state");
        Check(starts.Count == 5 && starts.Values.All(count => count == 1) &&
            !reads.Reader.TryRead(out _) && !saves.Reader.TryRead(out _), "duplicate provider admission");
    }

    private static async Task ActiveCleanup(bool checkedMode, int winner, bool cancel, bool lateFault)
    {
        int queued = 3 - winner;
        var domain = new EffectDomain();
        var saves = Channel.CreateUnbounded<int>();
        var response = Gate();
        var cleanup = Gate();
        var enteredCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new IOException("late Save fault");
        CancellationToken activeToken = default;
        int saveStarts = 0;
        async Task<object> FirstSave()
        {
            try { await response.Task; }
            finally { enteredCleanup.TrySetResult(); await cleanup.Task; }
            if (lateFault) throw fault;
            return Receipt(winner);
        }
        var runner = new AsyncEntryRunner(Model(), (binding, args, token) =>
        {
            int value = (int)args.Single();
            if (binding.Contract.Name == "host.Price") return Task.FromResult<object>(Price(value));
            Check(value is 10 or 20, "wrong Save payload");
            Interlocked.Increment(ref saveStarts);
            if (value == Price(winner)) activeToken = token;
            saves.Writer.TryWrite(value);
            return value == Price(winner) ? FirstSave() : Task.FromResult<object>(Receipt(queued));
        }, domain);
        using var stop = new CancellationTokenSource();
        var first = Run(runner, checkedMode, winner, stop.Token);
        Check(await Next(saves.Reader) == Price(winner), "active Save not started");
        var second = Run(runner, checkedMode, queued);
        await WaitQueued(domain);
        Check(saveStarts == 1 && !second.IsCompleted,
            "queued request overtook active Save");
        if (cancel)
        {
            stop.Cancel();
            Check(activeToken.IsCancellationRequested && !first.IsCompleted,
                "active provider did not observe cooperative stop");
        }
        response.SetResult(0);
        await enteredCleanup.Task.WaitAsync(Limit);
        Check(!first.IsCompleted && domain.Scope("ledger").Waiting == 1 &&
            !saves.Reader.TryRead(out _), "receiver released before provider finally settled");
        cleanup.SetResult(0);
        if (cancel)
        {
            var error = await Failure<OperationCanceledException>(first.WaitAsync(Limit));
            Check(first.IsCanceled && error.CancellationToken == stop.Token,
                "late result/fault replaced external cancellation");
        }
        else Check(ReferenceEquals(await Failure<IOException>(first.WaitAsync(Limit)), fault),
            "late uncanceled fault lost identity");
        Check(await Next(saves.Reader) == Price(queued) &&
            (int)await second.WaitAsync(Limit) == Receipt(queued) &&
            saveStarts == 2 && domain.Scope("ledger").Waiting == 0,
            "receiver not handed to queued request after cleanup");
    }
}
