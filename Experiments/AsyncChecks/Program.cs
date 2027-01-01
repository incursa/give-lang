// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Channels;
using Generated;

namespace AsyncChecks;

internal static class Program
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    // The test owns each reply, including the point where cleanup has finished.
    private sealed record Call(int Key, CancellationToken Token)
    {
        public TaskCompletionSource<int> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Probe
    {
        private readonly Channel<Call> calls = Channel.CreateUnbounded<Call>();
        private int count;
        public int Count => Volatile.Read(ref count);

        public Task<int> Supply(int key, CancellationToken token)
        {
            var call = new Call(key, token);
            Interlocked.Increment(ref count);
            calls.Writer.TryWrite(call);
            return call.Reply.Task;
        }

        public async Task<Call> Take(int key)
        {
            var call = await calls.Reader.ReadAsync();
            Check(call.Key == key, $"Expected key {key}, received {call.Key}");
            return call;
        }

        // Wait for all independent reads before releasing even one of them.
        public async Task<Call[]> All(params int[] keys)
        {
            var ready = new List<Call>();
            foreach (var _ in keys) ready.Add(await calls.Reader.ReadAsync());
            var ordered = ready.OrderBy(c => c.Key).ToArray();
            Check(ordered.Select(c => c.Key).SequenceEqual(keys), "Wrong concurrent keys");
            return ordered;
        }
    }

    private static async Task<Exception> Error(Task<int> operation)
    {
        try { await operation; }
        catch (Exception e) { return e; }
        throw new InvalidDataException("Expected the export to fail");
    }

    private static async Task Canceled(Task<int> operation, CancellationToken token)
    {
        var error = await Error(operation);
        Check(operation.IsCanceled && error is OperationCanceledException stop && stop.CancellationToken == token,
            "Missing cancellation or incorrect token");
    }

    private static async Task Faults(Task<int> operation, params Exception[] expected)
    {
        var error = await Error(operation);
        Check(operation.IsFaulted, "Expected a faulted task");
        if (expected.Length == 1)
            Check(ReferenceEquals(error, expected[0]), $"Lost original failure: {error.Message}");
        else
            Check(error is AggregateException group && group.InnerExceptions.SequenceEqual(expected, ReferenceEqualityComparer.Instance),
                $"Expected {expected.Length} failures in operand order, received {error.GetType().Name}: {error.Message}");
    }

    private static async Task Sharing()
    {
        var p = new Probe();
        var first = Cases.Shared(7, p.Supply, default);
        var pending = await p.Take(7);
        var second = Cases.Shared(7, p.Supply, default);
        (await p.Take(7)).Reply.SetResult(13);
        Check(await second == 26 && !first.IsCompleted, "Leaked a result between invocations");
        var fault = new IOException("shared");
        pending.Reply.SetException(fault);
        await Faults(first, fault);
        Check(p.Count == 2, "Repeated a shared read");

        var pair = Cases.Pair(7, 7, p.Supply, default);
        var separate = await p.All(7, 7);
        separate[0].Reply.SetResult(4);
        separate[1].Reply.SetResult(6);
        Check(await pair == 10 && p.Count == 4, "Coalesced two independent reads with equal arguments");
    }

    private static async Task PairFailure(bool rightFirst, bool sameError)
    {
        var p = new Probe();
        // Slot and key order both oppose operand order. Either reply can finish first.
        var op = Cases.Pair(20, 10, p.Supply, default);
        var pair = await p.All(10, 20);
        var left = new IOException("left");
        var right = sameError ? left : new IOException("right");
        void FailLeft() => pair[1].Reply.SetException(left);
        void FailRight() => pair[0].Reply.SetException(right);
        if (rightFirst) FailRight(); else FailLeft();
        Check(!op.IsCompleted, "Escaped a failed operand before its sibling drained");
        if (rightFirst) FailLeft(); else FailRight();
        await Faults(op, left, right);
        Check(p.Count == 2, "Wrong independent provider count");
    }

    private static async Task ImmediateFailure()
    {
        var error = new IOException("synchronous");
        var p = new Probe();
        var op = Cases.Pair(1, 2, (key, token) => key == 1 ? throw error : p.Supply(key, token), default);
        var right = await p.Take(2);
        Check(!op.IsCompleted, "Synchronous failure escaped without joining the other read");
        right.Reply.SetResult(3);
        await Faults(op, error);
    }

    private static async Task Diamond(bool allFail)
    {
        var p = new Probe();
        var op = Cases.Diamond(1, 2, 3, p.Supply, default);
        var calls = await p.All(1, 2, 3);
        var a = new IOException("a");
        var b = new IOException("shared b");
        var c = new IOException("c");
        if (allFail) calls[2].Reply.SetException(c); else calls[2].Reply.SetResult(3);
        calls[1].Reply.SetException(b);
        Check(!op.IsCompleted, "Did not drain the first operand");
        if (allFail) calls[0].Reply.SetException(a); else calls[0].Reply.SetResult(1);
        if (allFail) await Faults(op, a, b, c); else await Faults(op, b);
        Check(p.Count == 3, "Shared dependency ran more than once");
    }

    private static async Task Foreign(bool throwing, bool requestCaller)
    {
        using var caller = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        other.Cancel();
        var origin = new OperationCanceledException(other.Token);
        var p = new Probe();
        Task<int> Supply(int key, CancellationToken token)
        {
            if (!throwing) return p.Supply(key, token);
            if (requestCaller) caller.Cancel();
            throw origin;
        }

        var op = Cases.Once(8, Supply, caller.Token);
        if (!throwing)
        {
            var call = await p.Take(8);
            if (requestCaller) caller.Cancel();
            call.Reply.SetCanceled(other.Token);
        }
        var error = await Error(op);
        Check(op.IsFaulted && error is InvalidDataException { InnerException: OperationCanceledException cause } &&
            cause.CancellationToken == other.Token && (!throwing || ReferenceEquals(origin, cause)),
            "Foreign cancellation escaped as caller cancellation or lost its cause");
    }

    private static async Task Unrequested()
    {
        using var caller = new CancellationTokenSource();
        var early = new OperationCanceledException(caller.Token);
        var op = Cases.Once(5, (_, _) => Task.FromException<int>(early), caller.Token);
        var error = await Error(op);
        Check(op.IsFaulted && error is InvalidDataException && ReferenceEquals(error.InnerException, early),
            "Token identity alone was accepted as cancellation");
    }

    private static async Task CancelAndDrain(bool lateFault)
    {
        using var caller = new CancellationTokenSource();
        var p = new Probe();
        var op = Cases.Join(10, 20, p.Supply, caller.Token);
        var calls = await p.All(10, 20);
        Check(calls.All(c => c.Token == caller.Token), "Token was substituted");
        caller.Cancel();
        calls[0].Reply.SetCanceled(caller.Token);
        Check(!op.IsCompleted, "Export exited during provider cleanup");
        if (lateFault)
        {
            var error = new IOException("cleanup");
            calls[1].Reply.SetException(error);
            await Faults(op, error);
        }
        else
        {
            calls[1].Reply.SetResult(3);
            await Canceled(op, caller.Token);
        }
        Check(p.Count == 2, "Admitted a callback after cancellation");
    }

    private static async Task Guard(int flag)
    {
        var p = new Probe();
        var op = Cases.Guarded(9, p.Supply, default);
        var condition = await p.Take(9);
        Check(p.Count == 1, "Speculated through a guard");
        condition.Reply.SetResult(flag);
        var selected = await p.Take(flag == 0 ? 2 : 1);
        var failure = new IOException("selected arm");
        selected.Reply.SetException(failure);
        await Faults(op, failure);
        Check(p.Count == 2, "Admitted an unselected arm");
    }

    private static async Task Deferred(bool select)
    {
        var p = new Probe();
        var op = Cases.Deferred(17, p.Supply, default);
        var flag = await p.Take(0);
        Check(p.Count == 1, "Started a hoisted read before selection");
        flag.Reply.SetResult(select ? 1 : 0);
        if (select) (await p.Take(17)).Reply.SetResult(42);
        Check(await op == (select ? 42 : 17) && p.Count == (select ? 2 : 1), "Wrong demand for hoisted read");
    }

    private static async Task GuardStopped(bool fail)
    {
        using var caller = new CancellationTokenSource();
        var p = new Probe();
        var op = Cases.Guarded(9, p.Supply, caller.Token);
        var condition = await p.Take(9);
        if (fail)
        {
            var error = new IOException("predicate");
            condition.Reply.SetException(error);
            await Faults(op, error);
        }
        else
        {
            caller.Cancel();
            condition.Reply.SetResult(1);
            await Canceled(op, caller.Token);
        }
        Check(p.Count == 1, "A failed or canceled predicate admitted a branch");
    }

    private static async Task Arguments(bool fail)
    {
        var p = new Probe();
        var op = Cases.Join(1, 2, p.Supply, default);
        var calls = await p.All(1, 2);
        calls[1].Reply.SetResult(4);
        Check(p.Count == 2, "Invoked a provider with a partial argument");
        if (fail)
        {
            var error = new IOException("argument");
            calls[0].Reply.SetException(error);
            await Faults(op, error);
            Check(p.Count == 2, "Invoked a provider with a failed argument");
        }
        else
        {
            calls[0].Reply.SetResult(5);
            var last = await p.Take(9);
            last.Reply.SetResult(37);
            Check(await op == 37 && p.Count == 3, "Wrong dependent callback result");
        }
    }

    private static async Task Serial(bool fail)
    {
        var p = new Probe();
        var op = Cases.Ordered(11, 12, p.Supply, default);
        var first = await p.Take(11);
        Check(p.Count == 1, "Serial successor started before predecessor settled");
        if (fail)
        {
            var error = new IOException("serial");
            first.Reply.SetException(error);
            await Faults(op, error);
            Check(p.Count == 1, "Serial successor survived predecessor failure");
        }
        else
        {
            first.Reply.SetResult(1);
            (await p.Take(12)).Reply.SetResult(2);
            Check(await op == 2 && p.Count == 2, "Serial completion lost the second result");
        }
    }

    private static async Task Deep(bool cancel)
    {
        using var caller = new CancellationTokenSource();
        var p = new Probe();
        int count = 0;
        Task<int> Read(int key, CancellationToken token)
        {
            Check(key == count++ && token == caller.Token, "Wrong deep argument or token");
            return key == 127 ? p.Supply(key, token) : Task.FromResult(key + 1);
        }

        var op = Cases.Deep(0, Read, caller.Token);
        var middle = await p.Take(127);
        Check(count == 128 && !op.IsCompleted, "Bypassed the suspended dependency");
        if (cancel) caller.Cancel();
        middle.Reply.SetResult(128);
        if (cancel)
        {
            await Canceled(op, caller.Token);
            Check(count == 128, "Deep chain continued after cancellation");
        }
        else Check(await op == 255 && count == 255, "Deep chain did not finish");
    }

    private static async Task PreCanceled()
    {
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        var p = new Probe();
        await Canceled(Cases.Pair(1, 2, p.Supply, caller.Token), caller.Token);
        Check(p.Count == 0, "Pre-canceled export started a provider");
    }

    // The first call initializes the compiled topology. Its trace, arguments
    // and callbacks must never become part of that shared plan.
    private static async Task IsolatedCalls()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int admitted = 0;
        async Task Invoke(int index)
        {
            using var caller = new CancellationTokenSource();
            using var trace = Monad.Runtime.CallbackTrace.Begin();
            async Task<int> Read(int key, CancellationToken token)
            {
                Check(key == index && token == caller.Token, "Captured another invocation's arguments");
                Interlocked.Increment(ref admitted);
                await release.Task;
                token.ThrowIfCancellationRequested();
                return index + 1;
            }

            var task = Cases.Shared(index, Read, caller.Token);
            bool cancel = index % 3 == 0;
            if (cancel) caller.Cancel();
            if (cancel) await Canceled(task, caller.Token);
            else Check(await task == 2 * (index + 1), "Shared another invocation's value");
            var events = trace.Snapshot();
            Check(events.Length == 2 && events[0].Phase == "start" &&
                events[1].Phase == (cancel ? "canceled" : "ok"), "Callback trace crossed invocations");
        }

        var calls = Enumerable.Range(1, 64).Select(Invoke).ToArray();
        release.SetResult();
        await Task.WhenAll(calls);
        Check(admitted == calls.Length, "Expected one provider admission per call");
    }

    private static async Task Main()
    {
        int count = 0;
        var failed = new List<string>();
        async Task Run(string name, Func<Task> test)
        {
            count++;
            try { await Task.Run(test).WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (Exception e)
            {
                Console.Error.WriteLine($"{name}: {e}");
                failed.Add(name);
            }
        }

        await Run("isolated plans", IsolatedCalls);
        await Run("sequential completed and pending", SequenceChecks.Test);
        await Run("real quote sequence", QuoteChecks.Test);
        await Run("independent Balance", BalanceChecks.Test);
        await Run("independent join", JoinChecks.Test);
        await Run("suspended reads", SuspendedIndependentChecks.Test);
        await Run("caller restoration order", BoundaryOrderChecks.Test);
        await Run("shared Balance task", SharedProviderChecks.Test);
        await Run("sharing", Sharing);
        await Run("synchronous failure", ImmediateFailure);
        await Run("pre-canceled", PreCanceled);
        await Run("unrequested cancellation", Unrequested);
        foreach (bool flag in new[] { false, true })
        {
            await Run($"diamond allFail={flag}", () => Diamond(flag));
            await Run($"cleanup fault={flag}", () => CancelAndDrain(flag));
            await Run($"guard selected={flag}", () => Guard(flag ? -1 : 0));
            await Run($"predicate fault={flag}", () => GuardStopped(flag));
            await Run($"deferred selected={flag}", () => Deferred(flag));
            await Run($"argument fault={flag}", () => Arguments(flag));
            await Run($"serial fault={flag}", () => Serial(flag));
            await Run($"deep cancel={flag}", () => Deep(flag));
            foreach (bool second in new[] { false, true })
            {
                await Run($"pair rightFirst={flag} sameError={second}", () => PairFailure(flag, second));
                await Run($"foreign synchronous={flag} callerCanceled={second}", () => Foreign(flag, second));
            }
        }
        if (failed.Count != 0)
            throw new InvalidDataException($"{failed.Count}/{count} failed: {string.Join(", ", failed)}");
        Console.WriteLine($"PASS {count} compiled async export checks");
    }
}
