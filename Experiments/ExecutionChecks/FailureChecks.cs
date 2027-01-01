// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Verify;

internal static class FailureChecks
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(20);

    private static LinkedEntry Link(Plan main, params NamedPlan[] helpers)
    {
        var model = new EntryPackage([new("Trial.main", main), .. helpers], ["Trial.main"]);
        var package = EntryPackage.Read(model.Write());
        var hosts = package.Analyze("Trial.main").Requirements.Select(c => new HostBinding(c, c.Resource));
        return package.Link(["Trial.main"], [.. hosts])["Trial.main"];
    }

    public static void Permission()
    {
        // X07. The second use of slot 4 preserves the same terminal fault
        // even after deleting the success edge. Only the ledger distinguishes it.
        var forward = new NamedPlan("Trial.Forward", Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)
        ], 1));
        foreach (bool mutant in new[] { false, true })
        {
            var entry = Link(Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
                new(3, Form.Apply, "Less", "int", [2, 1], [], []),
                new(4, Form.Apply, "Require", "int", [3, 1], [], []),
                new(5, Form.Apply, "call.Trial.Forward", "int", [1], [], mutant ? [] : [4]),
                new(6, Form.Apply, "host.Post", "int", [5], [], [], Effect.Ordered, "ledger"),
                new(7, Form.Apply, "Add", "int", [6, 4], [], [])
            ], 7), forward);
            var writes = new List<int>();
            var runner = new EntryRunner(entry, (host, args) =>
            {
                That(host.Contract.Name == "host.Post", "Unexpected provider");
                writes.Add((int)args.Single());
                return 0;
            });
            foreach (bool prepared in new[] { false, true })
            foreach (int n in new[] { 0, 7, -1, 7 })
            {
                writes.Clear();
                var row = new Example([n], n > 0 ? Outcome.Int(n) : Outcome.Contract);
                row.Check("serial permission", Outcome.Observe(() => prepared ? runner.Run([n]) : runner.RunChecked([n])));
                void ValidateWrites() => That(writes.SequenceEqual(n > 0 ? [n] : Array.Empty<int>()),
                    $"Publication at {n}: [{string.Join(",", writes)}]");
                if (mutant && n <= 0)
                {
                    Throws<InvalidOperationException>(ValidateWrites, "missing success edge");
                    That(writes.SequenceEqual([n]), "Expected one unauthorized post from the mutant");
                }
                else ValidateWrites();
            }
        }
    }

    private static LinkedEntry Pair() => Link(Plan.Create([
        new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
        new(2, Form.Apply, "host.Right", "int", [1], [], [], Effect.Read),
        new(3, Form.Apply, "host.Left", "int", [1], [], [], Effect.Read),
        new(4, Form.Apply, "Sub", "int", [3, 2], [], []),
        new(5, Form.Apply, "host.Post", "int", [4], [], [], Effect.Ordered, "ledger")
    ], 5));

    public static void Schedules()
    {
        var pair = Pair();
        foreach (bool prepared in new[] { false, true })
        {
            foreach (bool reverse in new[] { false, true })
            foreach (bool fault in new[] { false, true })
                CompletePair(pair, prepared, reverse, fault).GetAwaiter().GetResult();
            Deadline(pair, prepared).GetAwaiter().GetResult();
        }
    }

    private static TaskCompletionSource<object> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task CompletePair(LinkedEntry pair, bool prepared, bool reverse, bool fault)
    {
        var left = Gate();
        var right = Gate();
        int reads = 0;
        var ledger = new List<int>();
        var runner = new AsyncEntryRunner(pair, (host, args, _) =>
        {
            if (host.Contract.Name == "host.Post")
            {
                ledger.Add((int)args.Single());
                return Task.FromResult(args[0]);
            }
            Interlocked.Increment(ref reads);
            return host.Contract.Name == "host.Left" ? left.Task : right.Task;
        }, maxPending: 2);
        var log = new AsyncEntryLog();
        var work = prepared ? runner.RunAsync([2], log: log) : runner.RunCheckedAsync([2], log: log);
        var first = new IOException("left");
        var second = new IOException("right");
        void Reply(bool isRight)
        {
            var gate = isRight ? right : left;
            if (fault) gate.SetException(isRight ? second : first);
            else gate.SetResult(isRight ? 3 : 5);
        }
        var pending = log.Read();
        That(reads == 2 && pending.Events.Count(e => e.Phase == "pending") == 2 &&
            !work.IsCompleted && ledger.Count == 0, "Expected two held reads before publication");
        Reply(reverse);
        // Observe the actual provider settlement before replying to its sibling.
        // Releasing two continuations in sequence alone would still race.
        await log.WaitForChangeAsync(pending.Events.Count).WaitAsync(Watchdog);
        var settled = log.Read().Events[pending.Events.Count];
        That(settled.Provider == (reverse ? "host.Right" : "host.Left") &&
            settled.Phase == (fault ? "failed" : "settled") && !work.IsCompleted && ledger.Count == 0,
            "Wrong reply order or publication before the second read settled");
        Reply(!reverse);
        if (fault)
        {
            try { await work.WaitAsync(Watchdog); throw new Exception("Missing provider failure"); }
            catch (IOException error)
            {
                That(ReferenceEquals(error, first) && ledger.Count == 0, "Wrong fault priority or partial write");
            }
        }
        else That(await work.WaitAsync(Watchdog) is 2 && ledger.SequenceEqual([2]), "Wrong posted balance");
        That(log.Read() is { Finished: true, Truncated: false } && reads == 2,
            "Incomplete provider history or reissued read");
    }

    private static async Task Deadline(LinkedEntry pair, bool prepared)
    {
        // Hold the only credit. Arm a zero deadline only after dispatch,
        // then hold cleanup until cancellation has reached the provider.
        using var deadline = new CancellationTokenSource();
        var held = Gate();
        var canceled = Gate();
        int attempts = 0;
        var runner = new AsyncEntryRunner(pair, async (_, _, token) =>
        {
            Interlocked.Increment(ref attempts);
            using var registration = token.Register(() => canceled.TrySetResult(0));
            return await held.Task;
        }, maxPending: 1);
        Task<object> Invoke(CancellationToken token) =>
            prepared ? runner.RunAsync([1], token) : runner.RunCheckedAsync([1], token);
        var withdrawn = new CancellationToken(canceled: true);
        try { await Invoke(withdrawn).WaitAsync(Watchdog); throw new Exception("Ignored pre-cancellation"); }
        catch (OperationCanceledException e)
        {
            That(e.CancellationToken == withdrawn && attempts == 0, "Dispatched a withdrawn request");
        }

        var work = Invoke(deadline.Token);
        That(attempts == 1, "Expected one pending provider at timeout");
        deadline.CancelAfter(TimeSpan.Zero);
        await canceled.Task.WaitAsync(Watchdog);
        That(!work.IsCompleted, "Returned before the admitted read drained");
        held.SetException(new IOException("late cleanup"));
        try { await work.WaitAsync(Watchdog); throw new Exception("Lost deadline"); }
        catch (OperationCanceledException e)
        {
            That(e.CancellationToken == deadline.Token && work.IsCanceled && attempts == 1,
                "Lost caller cancellation or dispatched queued work after timeout");
        }
    }
}
