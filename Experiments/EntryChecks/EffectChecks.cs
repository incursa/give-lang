// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static class EffectChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Incorrect ordered callback admission.");
    }
    private static T Throws<T>(Action work) where T : Exception
    {
        try { work(); }
        catch (T expected) { return expected; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    public static void Test()
    {
        static NamedPlan Route(string name, params string[] groups) =>
            new("Api." + name, Plan.Create([new Activity(1, Form.Apply, "host." + name,
                "int", [], [], [], Effect.Ordered, "ledger")
                { Groups = groups.Length == 0 ? default : [.. groups] }], 1));
        var registry = new EntryRegistry([Route("West", "w"), Route("East", "e"),
            Route("Join", "e", "w"), Route("Both", "w", "e"), Route("All")]);
        var names = new[] { "Api.West", "Api.East", "Api.Join", "Api.Both" };
        var routes = registry.Link([.. names], [.. names.Select(name =>
            new HostBinding(registry.Analyze(name).Requirements.Single(), "book"))]);
        var domain = new EffectDomain();
        var queue = domain.Scope("book");
        LinkedEntry All(string scope) => registry.Link(["Api.All"],
            [new(registry.Analyze("Api.All").Requirements.Single(), scope)])["Api.All"];
        var all = new EntryRunner(All("book"), (_, _) => 99, domain);
        Throws<InvalidDataException>(() => new EntryRunner(All("other"), (_, _) => 0, domain));

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int admissions = 0;
        var west = new EntryRunner(routes["Api.West"], (_, _) =>
        {
            entered.Set();
            Check(release.Wait(Limit));
            throw new IOException("release the claim after failure");
        }, domain);
        Throws<InvalidOperationException>(() => new EntryRunner(routes["Api.East"], (_, _) => 7, new EffectDomain()));
        var east = new EntryRunner(routes["Api.East"], (_, _) => 7);
        var join = new EntryRunner(routes["Api.Join"], (_, _) => Interlocked.Increment(ref admissions), domain);
        static Task<T> Start<T>(Func<T> body) => Task.Factory.StartNew(body, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var owner = Start(() => Throws<IOException>(() => west.Run([])));
        try
        {
            Check(entered.Wait(Limit));
            using var stop = new CancellationTokenSource();
            var canceled = Start(() => Throws<OperationCanceledException>(() => join.Run([], stop.Token)));
            Check(SpinWait.SpinUntil(() => queue.Waiting == 1, Limit));
            var second = Start(() => east.Run([]));
            Check(SpinWait.SpinUntil(() => queue.Waiting == 2, Limit));
            // East cannot overtake the earlier compound claim. A third
            // disjoint group can proceed via the async provider queue.
            Check(queue.RunAsync(["north"], _ => Task.FromResult(8)).WaitAsync(Limit).GetAwaiter().GetResult() == 8);
            Check(!second.IsCompleted);
            stop.Cancel();
            Check(canceled.WaitAsync(Limit).GetAwaiter().GetResult().CancellationToken == stop.Token);
            Check(second.WaitAsync(Limit).GetAwaiter().GetResult() is 7);
            var blocked = Start(() => all.Run([]));
            Check(SpinWait.SpinUntil(() => queue.Waiting == 1, Limit));
            Check(queue.Waiting == 1 && admissions == 0 && !blocked.IsCompleted);
            release.Set();
            Check(blocked.WaitAsync(Limit).GetAwaiter().GetResult() is 99);
        }
        finally { release.Set(); }
        owner.WaitAsync(Limit).GetAwaiter().GetResult();
        Check(join.Run([]) is 1 && queue.Waiting == 0);
        var nested = new EntryRunner(routes["Api.Join"], (_, _) => all.Run([]), domain);
        Throws<InvalidOperationException>(() => nested.Run([]));
        Check(all.Run([]) is 99);

        // An asynchronous provider keeps its claim throughout cleanup, even
        // after cancellation. A pending exclusive blocks later, unrelated names.
        using var cancelOwner = new CancellationTokenSource();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = queue.RunAsync(["w"], async token =>
        {
            await cleanup.Task.WaitAsync(Limit);
            token.ThrowIfCancellationRequested();
            return 0;
        }, cancelOwner.Token);
        var pending = Start(() => all.Run([]));
        try
        {
            Check(SpinWait.SpinUntil(() => queue.Waiting == 1, Limit));
            cancelOwner.Cancel();
            var later = queue.RunAsync(["unseen"], _ => Task.FromResult(17));
            Check(queue.Waiting == 2 && !pending.IsCompleted && !later.IsCompleted);
            cleanup.SetResult();
            Check(Throws<OperationCanceledException>(() =>
                provider.WaitAsync(Limit).GetAwaiter().GetResult()).CancellationToken == cancelOwner.Token);
            Check(pending.WaitAsync(Limit).GetAwaiter().GetResult() is 99);
            Check(later.WaitAsync(Limit).GetAwaiter().GetResult() == 17 && queue.Waiting == 0);
        }
        finally { cleanup.TrySetResult(); }

        // One Link automatically supplies a common domain. Reversed group order
        // must not deadlock. All runners share the same physical receiver.
        int active = 0, count = 0;
        object Update(HostBinding _, object[] values)
        {
            Check(Interlocked.Increment(ref active) == 1);
            int prior = count;
            Thread.SpinWait(5000);
            count = prior + 1;
            Interlocked.Decrement(ref active);
            return count;
        }
        var fresh = registry.Link([.. names], [.. names.Select(name =>
            new HostBinding(registry.Analyze(name).Requirements.Single(), "book"))]);
        var left = new EntryRunner(fresh["Api.Both"], Update);
        var right = new EntryRunner(fresh["Api.Join"], Update);
        Parallel.For(0, 512, new ParallelOptions { MaxDegreeOfParallelism = 4 },
            i => (i % 2 == 0 ? left : right).Run([]));
        Check(count == 512 && active == 0);
        Console.WriteLine("PASS shared scopes, disjoint groups, atomic joins, cancellation, reentry and 512 writes");
    }
}
