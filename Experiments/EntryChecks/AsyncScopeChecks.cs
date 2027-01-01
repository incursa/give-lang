// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Bind grouped, exclusive and read-only contracts on separate application
// links that cooperate on a single physical receiver.
internal static class AsyncScopeChecks
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<object> Reply() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException("Async scope: " + message);
    }

    private static Task<object> Invoke(EffectDomain domain, HostBinding binding, CancellationToken token,
        Func<CancellationToken, Task<object>> body)
    {
        var host = binding.Contract;
        var plan = Plan.Create([new Activity(1, Form.Apply, host.Name, host.Output, [], [], [], host.Effect,
            host.Resource) { Groups = host.Groups }], 1);
        var entry = new EntryRegistry([new("Book.Probe", plan)]).Link(["Book.Probe"], [binding])["Book.Probe"];
        return new AsyncEntryRunner(entry, (_, _, active) => body(active), domain).RunAsync([], token);
    }

    private static async Task<T> Fault<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    public static async Task Run()
    {
        var domain = new EffectDomain();
        var whole = new HostBinding(new("host.Book.Whole", [], "int", Effect.Ordered, "book"), "book");
        var left = new HostBinding(new("host.Book.Left", [], "int", Effect.Ordered, "book", ["left"]), "book");
        var right = new HostBinding(new("host.Book.Right", [], "int", Effect.Ordered, "book", ["right"]), "book");
        var read = new HostBinding(new("host.Book.Read", [], "int", Effect.Read));
        var wholeEntered = Signal();
        var wholeReply = Reply();
        var locked = Invoke(domain, whole, default, _ => { wholeEntered.SetResult(); return wholeReply.Task; });
        await wholeEntered.Task;
        var leftEntered = Signal();
        var rightEntered = Signal();
        var leftReply = Reply();
        var rightReply = Reply();
        var waitingLeft = Invoke(domain, left, default, _ => { leftEntered.SetResult(); return leftReply.Task; });
        var waitingRight = Invoke(domain, right, default, _ => { rightEntered.SetResult(); return rightReply.Task; });
        Check(!leftEntered.Task.IsCompleted && !rightEntered.Task.IsCompleted,
            "grouped operations passed a whole-receiver claim");
        // An ordinary read has no receiver claim and can proceed while it is held.
        bool readEntered = false;
        Check((int)await Invoke(domain, read, default, _ => {
            readEntered = true; return Task.FromResult((object)7);
        }) == 7 && readEntered, "unclaimed read was serialized");
        wholeReply.SetResult(1);
        Check((int)await locked == 1, "whole-receiver result");
        await Task.WhenAll(leftEntered.Task, rightEntered.Task);
        Check(!waitingLeft.IsCompleted && !waitingRight.IsCompleted,
            "grouped claim ended before provider settlement");
        var anotherLeftEntered = Signal();
        var nextLeft = Invoke(domain, left, default, _ => {
            anotherLeftEntered.SetResult(); return Task.FromResult((object)9);
        });
        Check(!anotherLeftEntered.Task.IsCompleted, "same group overtook an admitted claim");
        rightReply.SetResult(3);
        Check((int)await waitingRight == 3 && !anotherLeftEntered.Task.IsCompleted,
            "unrelated group released the left claim");
        leftReply.SetResult(2);
        Check((int)await waitingLeft == 2 && (int)await nextLeft == 9,
            "queued left claim did not enter after release");

        // A synchronous callback and an asynchronous callback use the same
        // receiver queue. The test worker is only the synchronous contender.
        var syncEntered = Signal();
        var syncRelease = Signal();
        var synchronous = Task.Run(() => domain.Scope("book").RunExclusive(() => {
            syncEntered.SetResult();
            syncRelease.Task.GetAwaiter().GetResult();
            return (object)10;
        }));
        await syncEntered.Task;
        var asyncEntered = Signal();
        var afterSync = Invoke(domain, right, default, _ => {
            asyncEntered.SetResult(); return Task.FromResult((object)11);
        });
        Check(!asyncEntered.Task.IsCompleted, "async callback passed a synchronous claim");
        syncRelease.SetResult();
        Check((int)await synchronous == 10 && (int)await afterSync == 11,
            "synchronous and asynchronous claims failed to share the queue");

        // Cancellation of a queued whole-receiver request withdraws it without
        // invoking its body, even when a grant races the cancellation.
        var blockerEntered = Signal();
        var blockerReply = Reply();
        var blocker = domain.Scope("book").RunAsync(["left"], _ => {
            blockerEntered.SetResult(); return blockerReply.Task;
        });
        await blockerEntered.Task;
        using var waitingStop = new CancellationTokenSource();
        int canceledBodies = 0;
        var queued = domain.Scope("book").RunExclusiveAsync(_ => {
            canceledBodies++; return Task.FromResult((object)0);
        }, waitingStop.Token);
        Check(!queued.IsCompleted, "whole-receiver waiter entered early");
        waitingStop.Cancel();
        await Fault<OperationCanceledException>(queued);
        blockerReply.SetResult(4);
        Check((int)await blocker == 4 && canceledBodies == 0,
            "canceled waiter ran or blocked release");

        // A cancellation request after admission never frees a claim until
        // the provider task has finished its own cleanup.
        using var activeStop = new CancellationTokenSource();
        var activeEntered = Signal();
        var activeReply = Reply();
        var active = domain.Scope("book").RunExclusiveAsync(token => {
            Check(token == activeStop.Token, "provider received another token");
            activeEntered.SetResult(); return activeReply.Task;
        }, activeStop.Token);
        await activeEntered.Task;
        var followerEntered = Signal();
        var follower = domain.Scope("book").RunAsync(["right"], _ => {
            followerEntered.SetResult(); return Task.FromResult((object)5);
        });
        activeStop.Cancel();
        Check(!active.IsCompleted && !followerEntered.Task.IsCompleted,
            "cancellation released an admitted claim before cleanup");
        activeReply.SetCanceled(activeStop.Token);
        var stopped = await Fault<OperationCanceledException>(active);
        Check(stopped.CancellationToken == activeStop.Token && (int)await follower == 5,
            "canceled provider did not drain and release its claim");

        var failure = new IOException("provider");
        var failed = domain.Scope("book").RunExclusiveAsync<object>(_ => throw failure);
        Check(ReferenceEquals(await Fault<IOException>(failed), failure), "synchronous fault identity changed");
        var deferred = Reply();
        var later = domain.Scope("book").RunExclusiveAsync(_ => deferred.Task);
        deferred.SetException(failure);
        Check(ReferenceEquals(await Fault<IOException>(later), failure), "asynchronous fault identity changed");
        Check((int)await domain.Scope("book").RunExclusiveAsync(_ => Task.FromResult((object)8)) == 8,
            "faulted claim was not released");
        var nested = domain.Scope("book").RunExclusiveAsync(async _ => {
            await Fault<InvalidOperationException>(domain.Scope("book").RunExclusiveAsync(
                _ => Task.FromResult((object)0)));
            return (object)6;
        });
        Check((int)await nested == 6, "same-scope reentry changed outer result");
    }
}
