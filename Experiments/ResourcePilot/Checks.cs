// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Channels;
using Preview;

namespace ResourcePilot;

internal static class Checks
{
    private const string Left = nameof(CursorPair.AdvanceLeft);
    private const string Right = nameof(CursorPair.AdvanceRight);
    private const string Both = nameof(CursorPair.Snapshot);

    private sealed record Call(string Name)
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // Gate the provider body, after admission. The host supplies no locks.
    private sealed class Probe
    {
        private readonly Channel<Call> calls = Channel.CreateUnbounded<Call>();

        public Task Enter(string name, CancellationToken token)
        {
            var call = new Call(name);
            calls.Writer.TryWrite(call);
            return call.Release.Task.WaitAsync(token);
        }

        public async Task<Call> Take(string expected)
        {
            var call = await calls.Reader.ReadAsync();
            Require(call.Name == expected, $"Expected {expected}, got {call.Name}");
            return call;
        }

        public async Task<(Call Left, Call Right)> TakePair()
        {
            var a = await calls.Reader.ReadAsync();
            var b = await calls.Reader.ReadAsync();
            if (a.Name == Right) (a, b) = (b, a);
            Require(a.Name == Left && b.Name == Right, "Expected two independent advances before the snapshot");
            return (a, b);
        }

        public void NoMore()
        {
            if (calls.Reader.TryRead(out var call)) throw new InvalidOperationException($"Unexpected {call.Name} admission");
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static async Task Run()
    {
        await JointObservation(false);
        await JointObservation(true);
        Console.WriteLine("PASS both advances entered together, snapshot waited for both in either completion order");
        await SharedAndDistinct();
        await JointExclusion();
        Console.WriteLine("PASS shared group waits, disjoint groups and distinct instances overlap");
        await FailedMove();
        await CanceledWaiter();
        Console.WriteLine("PASS failed move suppressed the snapshot, successful sibling persisted, queued cancellation isolated");
        await BindingValidation();
        Console.WriteLine("PASS mixed scopes and mismatched groups rejected before any callback, including a dormant call");
    }

    private static async Task JointObservation(bool rightFirst)
    {
        var p = new Probe();
        var pair = new CursorPair(p.Enter);
        var run = Cursors.AdvanceBoth(4, 8, "x", "y", pair.AdvanceLeft, pair.AdvanceRight, pair.Snapshot, default);
        var (a, b) = await p.TakePair();
        if (rightFirst) (a, b) = (b, a);
        a.Release.SetResult();
        // Observe the first move through a second export before releasing its
        // sibling. This proves actual completion order without a timer.
        var witness = rightFirst ? Cursors.MoveRight(0, pair.AdvanceRight, default)
            : Cursors.MoveLeft(0, pair.AdvanceLeft, default);
        (await p.Take(a.Name)).Release.SetResult();
        Require(await witness == (rightFirst ? 8 : 4), "First advance is missing");
        p.NoMore();
        b.Release.SetResult();
        var snapshot = await p.Take(Both);
        Require(!run.IsCompleted, "Returned before snapshot finished");
        snapshot.Release.SetResult();
        Require(await run == "x=4 y=8", "Snapshot missed an earlier advance");
        p.NoMore();
    }

    private static async Task SharedAndDistinct()
    {
        var p = new Probe();
        var q = new Probe();
        var pair = new CursorPair(p.Enter);
        var other = new CursorPair(q.Enter);
        var first = Cursors.MoveLeft(4, pair.AdvanceLeft, default);
        var held = await p.Take(Left);
        // Fresh bindings for the same instance must still agree on scope.
        var again = Cursors.MoveLeft(3, pair.AdvanceLeft, default);
        var separate = Cursors.MoveLeft(6, other.AdvanceLeft, default);
        var disjoint = Cursors.MoveRight(8, pair.AdvanceRight, default);
        (await q.Take(Left)).Release.SetResult();
        (await p.Take(Right)).Release.SetResult();
        Require(await separate == 6 && await disjoint == 8 && !again.IsCompleted, "Wrong instance or group");
        p.NoMore();
        held.Release.SetResult();
        (await p.Take(Left)).Release.SetResult();
        Require(await first == 4 && await again == 7, "Overlapping updates lost a position");
    }

    private static async Task JointExclusion()
    {
        var p = new Probe();
        var pair = new CursorPair(p.Enter);
        var first = Cursors.MoveLeft(4, pair.AdvanceLeft, default);
        var owner = await p.Take(Left);
        var snapshot = Cursors.Inspect("x", "y", pair.Snapshot, default);
        // The pending snapshot needs both groups. A later right move must
        // not pass it merely because only the left group is currently held.
        var b = Cursors.MoveRight(2, pair.AdvanceRight, default);
        p.NoMore();
        owner.Release.SetResult();
        var held = await p.Take(Both);
        Require(await first == 4, "Initial move failed");
        var a = Cursors.MoveLeft(1, pair.AdvanceLeft, default);
        p.NoMore();
        held.Release.SetResult();
        var (x, y) = await p.TakePair();
        x.Release.SetResult();
        y.Release.SetResult();
        Require(await snapshot == "x=4 y=0" && await a == 5 && await b == 2, "Snapshot failed to hold both groups");
    }

    private static async Task FailedMove()
    {
        var p = new Probe();
        var pair = new CursorPair(p.Enter);
        var run = Cursors.AdvanceBoth(4, 8, "x", "y", pair.AdvanceLeft, pair.AdvanceRight, pair.Snapshot, default);
        var (a, b) = await p.TakePair();
        var error = new IOException("Failed before advancing left");
        a.Release.SetException(error);
        Require(!run.IsCompleted, "Failed without awaiting the admitted sibling");
        b.Release.SetResult();
        try { await run; throw new InvalidOperationException("Expected the move to fail"); }
        catch (IOException failure) when (failure == error) { }
        p.NoMore();
        var check = Cursors.Inspect("x", "y", pair.Snapshot, default);
        (await p.Take(Both)).Release.SetResult();
        Require(await check == "x=0 y=8", "Failure lost the independent update or leaked a lease");
    }

    private static async Task CanceledWaiter()
    {
        var p = new Probe();
        var pair = new CursorPair(p.Enter);
        var owner = Cursors.MoveLeft(4, pair.AdvanceLeft, default);
        var held = await p.Take(Left);
        using var stop = new CancellationTokenSource();
        var waiter = Cursors.Inspect("x", "y", pair.Snapshot, stop.Token);
        var disjoint = Cursors.MoveRight(2, pair.AdvanceRight, default);
        p.NoMore();
        stop.Cancel();
        try { await waiter; throw new InvalidOperationException("Expected a canceled waiter"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token && waiter.IsCanceled) { }
        (await p.Take(Right)).Release.SetResult();
        Require(await disjoint == 2 && !owner.IsCompleted, "Canceled joint claim continued to block the right cursor");
        p.NoMore();
        held.Release.SetResult();
        Require(await owner == 4, "Canceling a waiter disturbed the active provider");
    }

    private static async Task BindingValidation()
    {
        int starts = 0;
        Task Enter(string name, CancellationToken token)
        {
            Interlocked.Increment(ref starts);
            return Task.CompletedTask;
        }

        var pair = new CursorPair(Enter);
        var other = new CursorPair(Enter);
        await Reject(() => Cursors.AdvanceBoth(1, 2, "x", "y", pair.AdvanceLeft, other.AdvanceRight, pair.Snapshot, default));
        await Reject(() => Cursors.AdvanceBoth(1, 2, "x", "y", pair.AdvanceRight, pair.AdvanceRight, pair.Snapshot, default));
        await Reject(() => Cursors.MaybeMoveLeft(0, 3, pair.AdvanceRight, default));
        Require(await Cursors.MaybeMoveLeft(0, 3, pair.AdvanceLeft, default) == 0 && starts == 0, "Unexpected callback");

        static async Task Reject(Func<Task> invoke)
        {
            try { await invoke(); throw new InvalidOperationException("Expected binding rejection"); }
            catch (ArgumentException) { }
        }
    }
}
