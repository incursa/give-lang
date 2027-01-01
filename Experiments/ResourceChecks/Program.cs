// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace ResourceChecks;

internal static class Program
{
    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    private static async Task<T> Throws<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    // A probe admits its body exactly once. The driver owns its reply. Check
    // predecessors at callback entry so a late assertion cannot hide overlap.
    private sealed class Probe
    {
        private readonly TaskCompletionSource entered = Gate();
        private readonly TaskCompletionSource<int> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Completion { get; }

        public Probe(ResourceScope scope, string[] groups, params Task[] waitFor)
        {
            Completion = scope.RunAsync(groups, _ =>
            {
                Check(waitFor.All(t => t.IsCompleted), $"Early admission of {string.Join(",", groups)}");
                entered.SetResult();
                return reply.Task;
            });
        }

        public Task Released => reply.Task;

        public void Waiting() =>
            Check(!entered.Task.IsCompleted && !Completion.IsCompleted, "Expected a pending request");

        public async Task Enter()
        {
            if (await Task.WhenAny(entered.Task, Completion) == Completion)
            {
                await Completion;
                throw new InvalidDataException("Request completed without a reply");
            }
            Check(!Completion.IsCompleted, "Request returned before its body completed");
        }

        public async Task Finish(int value)
        {
            await Enter();
            reply.SetResult(value);
            Check(await Completion == value, "Reply crossed requests");
        }
    }

    private static async Task Names()
    {
        var scope = new ResourceScope();
        int calls = 0;
        Task<int> Body(CancellationToken _) => Task.FromResult(++calls);
        string longest = new('A', 200);
        string[][] invalid =
        [
            null!, [], [null!], [""], [" "], ["9start"], ["a.b"], ["a/b"], ["one", "one"],
            ["é"], ["trailing\n"], ["x\0y"], [longest + "x"], [.. Enumerable.Range(1, 17).Select(i => $"g{i}")]
        ];
        foreach (var groups in invalid)
            await Throws<ArgumentException>(() => scope.RunAsync(groups, Body));
        await Throws<ArgumentException>(() => scope.RunAsync<int>(["a"], null!));
        Check(calls == 0, "Invalid input reached the provider");
        string[] valid = ["_", "A", "a", longest, .. Enumerable.Range(1, 12).Select(i => $"group_{i}")];
        Check(await scope.RunAsync(valid, Body) == 1, "Expected 16 distinct names including ordinal variants");
    }

    private static async Task Binding()
    {
        var scope = new ResourceScope();
        string[] groups = ["balance", "statement"];
        var read = scope.Bind<int, int>(groups, (key, _) => Task.FromResult(key));
        var move = scope.Bind<int, int, int>(groups, (a, b, _) => Task.FromResult(a + b));
        groups[0] = "unrelated";
        foreach (var names in new[] { read.AccessGroups, move.AccessGroups })
        {
            Check(names.SequenceEqual(new[] { "balance", "statement" }), "Mutated a provider binding");
            if (names is IList<string> list)
                await Throws<NotSupportedException>(() =>
                {
                    list[0] = "unrelated";
                    return Task.CompletedTask;
                });
        }
        await Throws<ArgumentException>(() => Task.FromResult(scope.Bind<int, int>(["A"], null!)));
        await Throws<ArgumentException>(() => Task.FromResult(scope.Bind<int, int, int>(["A", "B"], null!)));
        await Throws<ArgumentException>(() => Task.FromResult(
            scope.Bind<int, int, int>(["A", "A"], (a, b, _) => Task.FromResult(a + b))));
    }

    private static async Task Chain()
    {
        var scope = new ResourceScope();
        var alias = scope;
        var first = new Probe(scope, ["A"]);
        await first.Enter();
        var ab = new Probe(alias, ["B", "A"], first.Released);
        var bc = new Probe(scope, ["B", "C"], ab.Released);
        var c = new Probe(alias, ["C"], bc.Released);
        var independent = new Probe(scope, ["D", "a"]);
        var otherObject = new Probe(new ResourceScope(), ["A"]);
        await Task.WhenAll(independent.Enter(), otherObject.Enter());
        ab.Waiting();
        bc.Waiting();
        c.Waiting();
        await first.Finish(10);
        await ab.Finish(11);
        await bc.Finish(12);
        await c.Finish(13);
        await Task.WhenAll(independent.Finish(14), otherObject.Finish(15));
    }

    private static async Task Snapshot()
    {
        var scope = new ResourceScope();
        var first = new Probe(scope, ["A"]);
        await first.Enter();
        string[] names = ["B", "A"];
        var queued = new Probe(scope, names, first.Released);
        Check(names.SequenceEqual(new[] { "B", "A" }), "Scope reordered caller storage");
        names[0] = "C";
        names[1] = "D";
        var follower = new Probe(scope, ["B"], queued.Released);
        await new Probe(scope, ["C", "D"]).Finish(0);
        queued.Waiting();
        follower.Waiting();
        await first.Finish(1);
        await queued.Finish(2);
        await follower.Finish(3);
        await new Probe(scope, ["A", "B", "C", "D"]).Finish(4);
    }

    private static async Task QueueCancellation()
    {
        var scope = new ResourceScope();
        using var cancel = new CancellationTokenSource();
        var owner = new Probe(scope, ["B"]);
        await owner.Enter();
        int starts = 0;
        Task<int> Body(CancellationToken _) => Task.FromResult(Interlocked.Increment(ref starts));
        var queued = scope.RunAsync(["A", "B"], Body, cancel.Token);
        var behind = new Probe(scope, ["A"]);
        var same = new Probe(scope, ["B"], owner.Released);
        await new Probe(scope, ["C"]).Finish(0);
        behind.Waiting();
        await cancel.CancelAsync();
        var error = await Throws<OperationCanceledException>(() => queued);
        Check(error.CancellationToken == cancel.Token && queued.IsCanceled, "Lost queued cancellation");
        // A must become available before B completes. B must still be held.
        await behind.Finish(1);
        same.Waiting();
        await owner.Finish(2);
        await same.Finish(3);
        await Throws<OperationCanceledException>(() => scope.RunAsync(["A", "B"], Body, cancel.Token));
        await new Probe(scope, ["B", "A"]).Finish(4);
        Check(starts == 0, "Canceled caller admitted");
    }

    private static async Task Cleanup()
    {
        var scope = new ResourceScope();
        using var cancel = new CancellationTokenSource();
        var entered = Gate();
        var notified = Gate();
        var release = Gate();
        var cleaned = Gate();
        var task = scope.RunAsync(["A", "B"], async ct =>
        {
            Check(ct == cancel.Token, "Substituted caller token");
            entered.SetResult();
            try { await Gate().Task.WaitAsync(ct); }
            finally
            {
                notified.SetResult();
                await release.Task;
                cleaned.SetResult();
            }
            return 0;
        }, cancel.Token);
        await entered.Task;
        var a = new Probe(scope, ["A"], cleaned.Task);
        var b = new Probe(scope, ["B"], cleaned.Task);
        await cancel.CancelAsync();
        await notified.Task;
        await new Probe(scope, ["C"]).Finish(0);
        Check(!task.IsCompleted, "Request returned during cancellation cleanup");
        a.Waiting();
        b.Waiting();
        release.SetResult();
        var error = await Throws<OperationCanceledException>(() => task);
        Check(error.CancellationToken == cancel.Token && task.IsCanceled, "Lost active cancellation");
        await Task.WhenAll(a.Enter(), b.Enter());
        await Task.WhenAll(a.Finish(1), b.Finish(2));
    }

    private static async Task Faults()
    {
        var scope = new ResourceScope();
        var error = new IOException("provider");
        Check(ReferenceEquals(error, await Throws<IOException>(() =>
            scope.RunAsync<int>(["A", "B"], _ => throw error))), "Changed synchronous exception");
        var entered = Gate();
        var fault = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = scope.RunAsync(["B", "A"], _ =>
        {
            entered.SetResult();
            return fault.Task;
        });
        await entered.Task;
        var next = new Probe(scope, ["A", "B"], fault.Task);
        next.Waiting();
        fault.SetException(error);
        Check(ReferenceEquals(error, await Throws<IOException>(() => task)), "Changed asynchronous exception");
        await next.Finish(3);
    }

    private static async Task Reentry()
    {
        var scope = new ResourceScope();
        var nested = new ResourceScope();
        int starts = 0;
        Task<int> Reenter(string key) => scope.RunAsync([key], _ => Task.FromResult(++starts));
        var release = Gate();
        Task<int>? delayed = null;
        int result = await scope.RunAsync(["A"], async _ =>
        {
            await Task.Yield();
            await Throws<InvalidOperationException>(() => Reenter("A"));
            await Throws<InvalidOperationException>(() => Reenter("B"));
            await Throws<InvalidOperationException>(() => Task.Run(() => Reenter("A")));
            delayed = Task.Run(async () =>
            {
                await release.Task;
                return await Reenter("A");
            });
            return await nested.RunAsync(["A"], async _ =>
            {
                await Throws<InvalidOperationException>(() => Reenter("C"));
                return 9;
            });
        });
        Check(result == 9 && starts == 0, "Unwanted provider admission");
        // The child captured the execution context inside A. It only calls
        // back after A has released ownership, so no reentry remains.
        release.SetResult();
        Check(await delayed! == 1, "Expired ownership blocked a later request");
    }

    private static async Task Compound()
    {
        var scope = new ResourceScope();
        int balance = 0, reads = 0;
        var both = Gate();
        async Task<int> Split()
        {
            int old = await scope.RunAsync(["balance"], _ => Task.FromResult(balance));
            if (Interlocked.Increment(ref reads) == 2) both.SetResult();
            await both.Task;
            return await scope.RunAsync(["balance"], _ => Task.FromResult(balance = old + 1));
        }
        await Task.WhenAll(Split(), Split());
        Check(balance == 1, "The split-call control did not lose an update");

        balance = 0;
        var release = Gate();
        int inside = 0;
        async Task<int> Increment(CancellationToken _)
        {
            Check(Interlocked.Increment(ref inside) == 1, "Concurrent balance access");
            int old = balance;
            await release.Task;
            await Task.Yield();
            balance = old + 1;
            Interlocked.Decrement(ref inside);
            return balance;
        }

        var increments = Enumerable.Range(0, 64).Select(_ => scope.RunAsync(["balance"], Increment)).ToArray();
        release.SetResult();
        var totals = await Task.WhenAll(increments);
        Check(balance == 64 && totals.SequenceEqual(Enumerable.Range(1, 64)), "Lost update or wrong FIFO order");
    }

    private static async Task Contention()
    {
        var scope = new ResourceScope();
        var launch = Gate();
        var active = new HashSet<string>();
        string[][] sets = [["A", "B"], ["B", "A"], ["B", "C"], ["C"], ["D", "A"], ["D"]];
        var calls = Enumerable.Range(0, 96).Select(async id =>
        {
            await launch.Task;
            var names = sets[id % sets.Length];
            return await scope.RunAsync(names, async _ =>
            {
                lock (active)
                {
                    Check(!active.Overlaps(names), "Conflicting concurrent admissions");
                    active.UnionWith(names);
                }
                await Task.Yield();
                lock (active) active.ExceptWith(names);
                return id;
            });
        }).ToArray();
        launch.SetResult();
        var results = await Task.WhenAll(calls);
        Check(active.Count == 0 && results.SequenceEqual(Enumerable.Range(0, calls.Length)),
            "Mixed results under contention");
    }

    private static async Task GrantRace()
    {
        var scope = new ResourceScope();
        for (int i = 0; i < 64; i++)
        {
            using var cancel = new CancellationTokenSource();
            var owner = new Probe(scope, ["B"]);
            await owner.Enter();
            int entered = 0;
            var challenger = scope.RunAsync(["A", "B"], ct =>
            {
                Check(owner.Released.IsCompleted, "Granted before owner completion");
                Check(Interlocked.Increment(ref entered) == 1, "Duplicate grant");
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(7);
            }, cancel.Token);
            // Cancellation and owner completion race. Either winner is legal,
            // but both reservations must eventually become reusable.
            var release = Task.Run(() => owner.Finish(0));
            var stop = Task.Run(cancel.Cancel);
            await Task.WhenAll(release, stop);
            try { Check(await challenger == 7 && entered == 1, "Unexpected challenger result"); }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token && challenger.IsCanceled) { }
            await new Probe(scope, ["B", "A"]).Finish(8);
        }
    }

    private static async Task ExclusiveGrantRace()
    {
        var scope = new ResourceScope();
        for (int i = 0; i < 96; i++)
        {
            using var cancel = new CancellationTokenSource();
            var owner = new Probe(scope, ["west"]);
            await owner.Enter();
            int entered = 0;
            var challenger = Task.Factory.StartNew(() => scope.RunExclusive(() =>
            {
                Check(owner.Released.IsCompleted && Interlocked.Increment(ref entered) == 1,
                    "Early or duplicate exclusive grant");
                cancel.Token.ThrowIfCancellationRequested();
                return 3;
            }, cancel.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Check(SpinWait.SpinUntil(() => scope.Waiting == 1, TimeSpan.FromSeconds(2)), "Missing exclusive waiter");
            var behind = new Probe(scope, ["east"]);
            behind.Waiting();
            // A cancelled head allows the unrelated east group through.
            // A granted head still owns the entire scope until it settles.
            if (i % 3 == 0)
            {
                cancel.Cancel();
                await behind.Enter();
                Check(entered == 0, "Cancelled owner entered");
                await owner.Finish(1);
            }
            else if (i % 3 == 1)
            {
                await owner.Finish(1);
                Check(await challenger == 3, "Lost exclusive grant");
            }
            else await Task.WhenAll(Task.Run(cancel.Cancel), Task.Run(() => owner.Finish(1)));
            try { Check(await challenger == 3 && entered == 1, "Unexpected exclusive result"); }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token && cancel.IsCancellationRequested) { }
            await behind.Finish(2);
            Check(scope.Waiting == 0 && scope.RunExclusive(() => 4) == 4, "Leaked exclusive claim");
        }
    }

    private static async Task Main()
    {
        Func<Task>[] cases =
        [
            Names, Binding, Chain, Snapshot, QueueCancellation, Cleanup, Faults,
            Reentry, Compound, Contention, GrantRace, ExclusiveGrantRace
        ];
        foreach (var run in cases)
        {
            try { await Task.Run(run).WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception error) { throw new InvalidDataException($"Failed {run.Method.Name}", error); }
            Console.WriteLine($"PASS {run.Method.Name}");
        }
        Console.WriteLine("PASS compound balance 64/64, split-call control 1/2");
    }
}
