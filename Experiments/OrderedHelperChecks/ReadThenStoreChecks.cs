// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Independent read -> ordered-store contract. The Plan.Create graph below is
// authored separately from the Give source variants and never synthesized
// from their output. A host ledger is separate from the caller's receipt.
internal static class ReadThenStoreChecks
{
    private const string Entry = "Review.Forward";
    private const string Direct = """
        namespace Review;
        read int Price(int item);
        ordered ledger int Store(int price);
        private int Get(int item) { return Price(item); }
        public int Forward(int item) {
            var cents = Get(item);
            return Store(cents);
        }
        """;
    private const string Loop = """
        namespace Review;
        read int Price(int item);
        ordered ledger int Store(int price);
        private int Get(int item) { return Price(item); }
        public int Forward(int item) {
            var cents = 0;
            for (var i=0; i<1; i++) { cents = Get(item); }
            return Store(cents);
        }
        """;
    private const string Guarded = """
        namespace Review;
        read int Price(int item);
        ordered ledger int Store(int price);
        public int Forward(int item) {
            var cents = if(item==0){0}else{Price(item)};
            return Store(cents);
        }
        """;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly HostBinding Price = new(new("host.Review.Price", ["int"], "int", Effect.Read));
    private static readonly HostBinding Store = new(new("host.Review.Store", ["int"], "int", Effect.Ordered, "ledger"), "ledger");
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException("Read then Store: " + message);
    }
    private static TaskCompletionSource<object> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task<T> Failure<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
    private static EntryPackage Package(string source, string name)
    {
        var model = new GivePackage([new SourceText(source, name + ".gv")], entries: [Entry]).Model;
        var bytes = model.Write();
        var copy = EntryPackage.Read(bytes);
        Check(copy.Write().SequenceEqual(bytes), "source package round trip " + name);
        return copy;
    }
    private static EntryPackage DirectPlan()
    {
        var plan = Plan.Create([Arg(1), Op(2, "host.Review.Price", 1) with { Effect = Effect.Read },
            Op(3, "host.Review.Store", 2) with { Effect = Effect.Ordered, Resource = "ledger" }], 3);
        return EntryPackage.Read(new EntryPackage([new(Entry, plan)], [Entry]).Write());
    }
    private static LinkedEntry Link(EntryPackage package) => package.Link([Entry], [Price, Store])[Entry];
    private static IEnumerable<(string Name, LinkedEntry Link, bool Guarded)> Routes()
    {
        yield return ("Plan.Create", Link(DirectPlan()), false);
        yield return ("one-visit loop", Link(Package(Loop, "Loop")), false);
        yield return ("guarded source", Link(Package(Guarded, "Guarded")), true);
        yield return ("direct helper", Link(Package(Direct, "Direct")), false);
    }

    internal static async Task Run()
    {
        foreach (var (name, link, guarded) in Routes())
        {
            Sync(link, guarded, name);
            await Ready(link, guarded, name).WaitAsync(Limit);
            await Held(link, guarded, name).WaitAsync(Limit);
            await Faults(link, name).WaitAsync(Limit);
            await Cancellation(link, name).WaitAsync(Limit);
        }
        await Cleanup().WaitAsync(Limit);
    }

    private static void Sync(LinkedEntry link, bool guarded, string route)
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (int input in guarded ? new[] { 0, 1 } : new[] { 1 })
        {
            var events = new List<string>();
            var ledger = new List<int>();
            var runner = new EntryRunner(link, (binding, args) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    events.Add("read"); Check(args is [1], route + " wrong read input"); return 7;
                }
                events.Add("store");
                int value = (int)args.Single();
                ledger.Add(value);
                return value + 100;
            });
            int expected = input == 0 ? 100 : 107;
            int actual = (int)(checkedMode ? runner.RunChecked([input], default, new(10)) :
                runner.Run([input], default, new(10)));
            Check(actual == expected && ledger.SequenceEqual([expected - 100]) &&
                events.SequenceEqual(input == 0 ? ["store"] : ["read", "store"]),
                route + " synchronous read/store reference");
        }
    }

    private static async Task Ready(LinkedEntry link, bool guarded, string route)
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (int input in guarded ? new[] { 0, 1 } : new[] { 1 })
        {
            var events = new ConcurrentQueue<string>();
            var ledger = new ConcurrentQueue<int>();
            var runner = new AsyncEntryRunner(link, (binding, args, _) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    events.Enqueue("read"); Check(args is [1], route + " ready read input");
                    return Task.FromResult<object>(7);
                }
                events.Enqueue("store");
                int value = (int)args.Single();
                ledger.Enqueue(value);
                return Task.FromResult<object>(value + 100);
            }, callLimit: 16);
            var task = checkedMode ? runner.RunCheckedAsync([input], iterations: new(10)) :
                runner.RunAsync([input], iterations: new(10));
            int expected = input == 0 ? 100 : 107;
            Check((int)await task.WaitAsync(Limit) == expected &&
                ledger.SequenceEqual([expected - 100]) &&
                events.SequenceEqual(input == 0 ? ["store"] : ["read", "store"]),
                route + " ready read/store receipt");
        }
    }

    private static async Task Held(LinkedEntry link, bool guarded, string route)
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (int input in guarded ? new[] { 0, 1 } : new[] { 1 })
        {
            var read = Gate();
            var store = Gate();
            var ledger = new ConcurrentQueue<int>();
            var storeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0, stores = 0;
            var runner = new AsyncEntryRunner(link, (binding, args, _) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    Interlocked.Increment(ref reads); return read.Task;
                }
                Interlocked.Increment(ref stores);
                ledger.Enqueue((int)args.Single());
                storeStarted.TrySetResult();
                return store.Task;
            }, callLimit: 16);
            var work = checkedMode ? runner.RunCheckedAsync([input], iterations: new(10)) :
                runner.RunAsync([input], iterations: new(10));
            if (input != 0)
            {
                Check(reads == 1 && stores == 0 && !work.IsCompleted,
                    route + " sent Store before held read settled");
                read.SetResult(7);
            }
            // The provider-owned latch confirms admission without relying
            // on the timing of an asynchronous continuation.
            await storeStarted.Task.WaitAsync(Limit);
            Check(stores == 1 && ledger.SequenceEqual([input == 0 ? 0 : 7]) &&
                !work.IsCompleted, route + " missing ordered send or premature receipt");
            store.SetResult(input == 0 ? 100 : 107);
            Check((int)await work.WaitAsync(Limit) == (input == 0 ? 100 : 107) &&
                reads == (input == 0 ? 0 : 1), route + " held receipt");
        }
    }

    private static async Task Faults(LinkedEntry link, string route)
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (bool readFails in new[] { false, true })
        {
            var fault = new IOException(readFails ? "read" : "store");
            int reads = 0, stores = 0;
            var ledger = new List<int>();
            var runner = new AsyncEntryRunner(link, (binding, args, _) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    reads++; return readFails ? Task.FromException<object>(fault) : Task.FromResult<object>(7);
                }
                stores++;
                ledger.Add((int)args.Single());
                return Task.FromException<object>(fault);
            });
            var work = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(ReferenceEquals(await Failure<IOException>(work.WaitAsync(Limit)), fault) &&
                reads == 1 && stores == (readFails ? 0 : 1) &&
                ledger.Count == (readFails ? 0 : 1), route + " fault order or write admission");

            var pending = Gate();
            var storeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int heldReads = 0, heldStores = 0;
            var heldLedger = new ConcurrentQueue<int>();
            var held = new AsyncEntryRunner(link, (binding, args, _) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    heldReads++;
                    return readFails ? pending.Task : Task.FromResult<object>(7);
                }
                heldStores++;
                heldLedger.Enqueue((int)args.Single());
                storeStarted.TrySetResult();
                return pending.Task;
            });
            var heldWork = checkedMode ? held.RunCheckedAsync([1]) : held.RunAsync([1]);
            if (!readFails) await storeStarted.Task.WaitAsync(Limit);
            Check(heldReads == 1 && heldStores == (readFails ? 0 : 1) && !heldWork.IsCompleted,
                route + " held fault setup");
            pending.SetException(fault);
            Check(ReferenceEquals(await Failure<IOException>(heldWork.WaitAsync(Limit)), fault) &&
                heldStores == (readFails ? 0 : 1) && heldLedger.Count == (readFails ? 0 : 1),
                route + " held fault changed admission or identity");
        }
    }

    private static async Task Cancellation(LinkedEntry link, string route)
    {
        foreach (bool checkedMode in new[] { false, true })
        foreach (bool duringRead in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            var read = Gate();
            var store = Gate();
            var ledger = new ConcurrentQueue<int>();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0, stores = 0;
            var runner = new AsyncEntryRunner(link, (binding, args, _) => {
                if (binding.Contract.Name == Price.Contract.Name) {
                    reads++; return read.Task;
                }
                stores++;
                ledger.Enqueue((int)args.Single());
                started.TrySetResult();
                return store.Task;
            });
            var work = checkedMode ? runner.RunCheckedAsync([1], stop.Token) : runner.RunAsync([1], stop.Token);
            Check(reads == 1 && !work.IsCompleted, route + " cancel setup");
            if (!duringRead)
            {
                read.SetResult(7);
                await started.Task.WaitAsync(Limit);
                Check(stores == 1, route + " Store was not admitted");
            }
            stop.Cancel();
            Check(!work.IsCompleted, route + " abandoned admitted provider on cancel");
            if (duringRead) read.SetResult(7); else store.SetResult(107);
            var canceled = await Failure<OperationCanceledException>(work.WaitAsync(Limit));
            Check(work.IsCanceled && canceled.CancellationToken == stop.Token &&
                reads == 1 && stores == (duringRead ? 0 : 1) &&
                ledger.SequenceEqual(duringRead ? [] : [7]),
                route + " cancel receipt/ledger/drain mismatch");
        }
    }

    private static async Task Cleanup()
    {
        foreach (bool checkedMode in new[] { false, true })
        {
            var response = Gate();
            var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ledger = new ConcurrentQueue<int>();
            var domain = new EffectDomain();
            int sends = 0;
            async Task<object> Provider(HostBinding binding, object[] args, CancellationToken _)
            {
                if (binding.Contract.Name == Price.Contract.Name) return 7;
                Interlocked.Increment(ref sends);
                ledger.Enqueue((int)args.Single());
                try { return await response.Task; }
                finally { entered.TrySetResult(); await cleanup.Task; }
            }
            // A fresh link supplies a fresh application identity for each
            // explicit domain. The ordered claim belongs to this invocation.
            var fresh = Link(DirectPlan());
            var runner = new AsyncEntryRunner(fresh, Provider, domain);
            var work = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            response.SetResult(107);
            await entered.Task.WaitAsync(Limit);
            var rivalEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rival = domain.Scope("ledger").RunExclusiveAsync(_ => {
                rivalEntered.TrySetResult(); return Task.FromResult(true);
            });
            Check(domain.Scope("ledger").Waiting == 1 && !rivalEntered.Task.IsCompleted &&
                !work.IsCompleted, "receiver released before provider cleanup");
            cleanup.SetResult();
            Check((int)await work.WaitAsync(Limit) == 107 && await rival.WaitAsync(Limit) &&
                sends == 1 && ledger.SequenceEqual([7]),
                "cleanup lost receipt or repeated write");
        }
    }
}
