// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    private static async Task<int> DispatchEdges(EntryPackage package, LinkedEntry entry, EffectDomain domain,
        bool reference, string scan = "Dispatch.Units")
    {
        using var budget = CpuExecution.Limit(2);
        // Baseline and opt-in with a user observer must report all four
        // traversals in the same order. Immediate replies are never holds.
        var sample = new DispatchCase("baseline");
        var ordinary = new List<IterationEvent>();
        var observed = new List<IterationEvent>();
        int calls = 0, saves = 0;
        Task<object> Immediate(HostBinding b, object[] args, CancellationToken token)
        {
            calls++;
            if (b.Contract.Name == Save.Contract.Name) saves++;
            return Task.FromResult(b.Contract.Name == Supplier.Contract.Name
                ? (object)((int)args[0] == 2 ? 5 : 3) : args[1]);
        }
        var runner = new AsyncEntryRunner(entry, Immediate, domain, maxPending: 1);
        var options = new IterationOptions(observe: ordinary.Add);
        var answer = reference ? await runner.RunCheckedAsync(sample.Args, iterations: options)
            : await runner.RunAsync(sample.Args, iterations: options);
        string prefixName = scan[..(scan.LastIndexOf('.') + 1)];
        int visits = ordinary.Count(e => e.Step.StartsWith(prefixName, StringComparison.Ordinal) && e.Phase == IterationPhase.Visit);
        Check(answer.Equals(2052) && calls == 4 && saves == 2 && visits == 12,
            $"Ordinary visits for {scan}: {visits}");
        var disabled = new ReadyLoops(2);
        Check(answer.Equals(await runner.RunScheduledAsync(sample.Args, disabled, reference,
            iterations: new(observe: observed.Add))) && ordinary.SequenceEqual(observed) && disabled.Starts == 0,
            "Iteration observer changed");
        // Identical content in three argument slots is still three inputs.
        // Only the two occurrences of the common slot can share a traversal.
        byte[] same = [2, 0, 255, 100];
        var distinct = new ReadyLoops(2);
        Check((int)await runner.RunScheduledAsync([2, 8, same, same, same], distinct, reference) == 2040 &&
            distinct is { Demands: 4, Starts: 3, Hits: 1 },
            $"{scan} equal inputs: {distinct.Demands} demands, {distinct.Starts} starts, {distinct.Hits} hits");

        // Count the whole request, including library work. A one-event
        // recording cannot supply a receipt or change the execution budget.
        int cost = ordinary.Count(e => e.Phase == IterationPhase.Visit);
        foreach (int workers in new[] { 1, 3 })
        foreach (bool record in new[] { false, true })
        foreach (int limit in new[] { cost - 1, cost })
        {
            using var policy = CpuExecution.Limit(workers);
            var prefix = record ? new AsyncEntryLog(1) : null;
            var plan = new ReadyLoops(workers);
            int before = saves;
            try
            {
                var result = await runner.RunScheduledAsync(sample.Args, plan, reference,
                    iterations: new(limit), log: prefix);
                Check(limit == cost && result.Equals(2052) && saves - before == 2, "Incorrect exact-limit result");
            }
            catch (IterationLimitException e) when (e.Limit == limit && limit < cost)
            {
                Check(saves == before, "Quota failure published a partial order");
            }
            Check(plan.Candidates == 0 && (prefix == null || prefix.Read() is
                { Finished: true, Truncated: true, Events: [{ Phase: "admitted" }] }), "Quota or prefix bypass");
        }
        var canceled = new CancellationToken(canceled: true);
        int prior = calls;
        var unopened = new ReadyLoops(2);
        await Canceled(runner.RunScheduledAsync(sample.Args, unopened, reference, canceled), canceled);
        Check(calls == prior && unopened.Starts == 0, "Pre-canceled dispatch started work");
        foreach (var args in new[] { sample.Args, new DispatchCase("new", Edge: 1).Args, sample.Args })
        {
            var plan = new ReadyLoops(2);
            var value = await runner.RunScheduledAsync(args, plan, reference);
            Check((int)value == (((byte[])args[2]).Length == 1 ? 2033 : 2052) && plan.Starts == 3 &&
                plan.StartsWhilePending == 0 && plan.Hits == 1, "Ready provider or stale snapshot");
        }

        // The first reply settles inside traversal one. No second callback
        // can start until we return to the driver at capacity one.
        var release = new TaskCompletionSource<object>();
        var changing = new AsyncEntryRunner(entry, (b, args, token) =>
            b.Contract.Name == Supplier.Contract.Name && args[0].Equals(2) ? release.Task :
                Immediate(b, args, token), domain, maxPending: 1);
        var streamed = new ReadyLoops(1, (_, e) =>
        {
            if (e.Phase == IterationPhase.Visit) release.TrySetResult(5);
        });
        var progress = changing.RunScheduledAsync(sample.Args, streamed, reference);
        try
        {
            Check((int)await progress.WaitAsync(Limit) == 2052 && streamed.Starts == 3 &&
                streamed.StartsWhilePending == 1, "Did not sample provider completion at each start");
        }
        finally { release.TrySetResult(5); await Drain(progress); }
        using (CpuExecution.Limit(1))
        {
            var busy = new ReadyLoops(3);
            Check((int)await runner.RunScheduledAsync(sample.Args, busy, reference) == 2052 &&
                busy.Peak == 1, "Ignored the ambient worker ceiling");
            try
            {
                await runner.RunScheduledAsync(sample.Args, busy, reference);
                throw new Exception("Reused request evidence");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("fresh loop")) { }
        }

        var limited = new AsyncEntryRunner(entry, Immediate, domain, callLimit: 1);
        foreach (bool quota in new[] { true, false })
        {
            var plan = new ReadyLoops(2);
            try
            {
                await (quota ? runner : limited).RunScheduledAsync(sample.Args, plan, reference,
                    iterations: quota ? new(0) : null);
                throw new Exception("Quota not enforced");
            }
            catch (IterationLimitException) when (quota) { }
            catch (EntryCallLimitException) when (!quota) { }
            Check(plan.Candidates == 0, "Quota bypass");
        }

        // A leaf marked pure may still enter a host. Keep it on the ordinary
        // driver, once per original occurrence, including equal arguments.
        var definitions = package.Definitions.Select(def =>
        {
            if (def.Name != scan) return def;
            var body = def.Plan;
            int next = body.Steps.Length + 1;
            return new NamedPlan(def.Name, Plan.Create([.. body.Steps.Select(s => s.Activity),
                new(next, Form.Apply, "host.Measure", "int", [body.Result], [], [])], next));
        });
        var measure = new HostBinding(new("host.Measure", ["int"], "int", Effect.Pure));
        var withHost = new EntryPackage([.. definitions], [Place]).Link([Place], [Supplier, Save, measure])[Place];
        int measured = 0;
        var retained = new AsyncEntryRunner(withHost, (b, args, token) =>
        {
            if (b.Contract.Name != "host.Measure") return Immediate(b, args, token);
            measured++;
            return Task.FromResult(args.Single());
        });
        var excluded = new ReadyLoops(2);
        Check((int)await retained.RunScheduledAsync(sample.Args, excluded, reference) == 2052 &&
            measured == 4 && excluded.Candidates == 0, "Merged a provider marked pure");

        return visits;
    }

    private static async Task DispatchOrdering(bool reference)
    {
        const string source = """
            namespace Parcels;
            read int Rate(int code);
            ordered book int Book(int amount);
            private int UnitsDue(bytes data) {
                var sum = 0;
                foreach (var n in data) { sum = sum + 12 / n; }
                return sum;
            }
            public int Order(bytes data, int active) {
                var baseCost = Rate(Rate(1)) + Rate(2);
                return baseCost + if (active > 0) { UnitsDue(data) } else { 0 };
            }
            public int Live(bytes data) {
                return Book(Rate(UnitsDue(data)) + Rate(2));
            }
            public int Safe(bytes data) {
                return Recover(UnitsDue(data), 7) + Recover(UnitsDue(data), 9);
            }
            private int ParcelCharge(bytes data) {
                return if (data[0] == 0) { 5 } else { UnitsDue(data) };
            }
            public int TwoCharges(bytes data) {
                return Recover(ParcelCharge(data), 7) + Recover(ParcelCharge(data), 9);
            }
            """;
        var package = new GivePackage([new(source, "Parcels.gv")],
            entries: ["Parcels.Order", "Parcels.Safe", "Parcels.Live", "Parcels.TwoCharges"]).Model;
        var link = package.Link(package.Exports, [new(new("host.Parcels.Rate", ["int"], "int", Effect.Read)),
            new(new("host.Parcels.Book", ["int"], "int", Effect.Ordered, "book"), "book")]);
        foreach (int active in new[] { 0, 1 })
        foreach (bool held in new[] { false, true })
        foreach (bool schedule in new[] { false, true })
        {
            var queue = new List<int>();
            var reply = Gate();
            var runner = new AsyncEntryRunner(link["Parcels.Order"], (_, args, _) =>
            {
                int code = (int)args.Single();
                queue.Add(code);
                return held && code == 1 ? reply.Task : Task.FromResult<object>(code + 10);
            }, maxPending: 1);
            object[] inputs = [active == 0 ? new byte[] { 0 } : new byte[] { 2, 4 }, active];
            var loops = new ReadyLoops(2);
            var request = schedule ? runner.RunScheduledAsync(inputs, loops, reference) :
                reference ? runner.RunCheckedAsync(inputs) : runner.RunAsync(inputs);
            try
            {
                if (held) Check(queue.SequenceEqual([1]), "Crossed admission cap");
                reply.SetResult(11);
                Check((int)await request.WaitAsync(Limit) == 33 + 9 * active && queue.SequenceEqual([1, 11, 2]) &&
                    loops.Starts == (schedule ? active : 0), "Nested provider order or lazy arm");
            }
            finally { reply.TrySetResult(11); await Drain(request); }
        }
        // A call used as a lookup key cannot wait for the second lookup.
        // A failed key suppresses only the first Rate and the publication.
        foreach (byte item in new byte[] { 3, 0 })
        {
            var order = new List<int>();
            var live = new AsyncEntryRunner(link["Parcels.Live"], (b, args, _) =>
            {
                int n = (int)args[0];
                order.Add(n);
                return Task.FromResult<object>(n);
            }, maxPending: 1);
            try
            {
                var result = await live.RunScheduledAsync([new byte[] { item }], new ReadyLoops(2), reference);
                Check(item == 3 && result.Equals(6) && order.SequenceEqual([4, 2, 6]), "Moved provider input");
            }
            catch (DivideByZeroException) when (item == 0 && order.SequenceEqual([2])) { }
        }
        // A worker can run the wrapper without starting its dormant loop.
        var pair = new AsyncEntryRunner(link["Parcels.TwoCharges"], (_, _, _) => throw new Exception("Unexpected host"));
        foreach (var (data, total, starts, visits) in new[]
        {
            (new byte[] { 0 }, 10, 1, 0),
            (new byte[] { 2, 4 }, 18, 1, 2),
            (new byte[] { 2, 0 }, 16, 2, 4)
        })
        {
            int count = 0;
            var plan = new ReadyLoops(2, (_, e) =>
            {
                if (e.Phase == IterationPhase.Visit) Interlocked.Increment(ref count);
            });
            Check((int)await pair.RunScheduledAsync([data], plan, reference) == total &&
                plan.Demands == 2 && plan.Starts == starts && plan.Hits == 2 - starts && count == visits,
                $"Guarded scan for {total}: {plan.Starts} starts, {plan.Hits} hits, {count} visits");
        }
        var safe = new AsyncEntryRunner(link["Parcels.Safe"], (_, _, _) => throw new Exception("Unexpected host"));
        int emptyVisits = 0;
        var empty = new ReadyLoops(2, (_, e) =>
        {
            if (e.Phase == IterationPhase.Visit) Interlocked.Increment(ref emptyVisits);
        });
        Check((int)await safe.RunScheduledAsync([Array.Empty<byte>()], empty, reference) == 0 &&
            empty is { Demands: 2, Starts: 1, Hits: 1 } && emptyVisits == 0, "Empty traversal forced a division");
        var failure = new ReadyLoops(2);
        Check((int)await safe.RunScheduledAsync([new byte[] { 0 }], failure, reference) == 16 &&
            failure.Starts == 2 && failure.Hits == 0, "Reused a failed call or lost recovery");
        var success = new ReadyLoops(2);
        Check((int)await safe.RunScheduledAsync([new byte[] { 2 }], success, reference) == 12 &&
            success.Starts == 1 && success.Hits == 1, "Unrelated helper reuse");
        var observer = new DivideByZeroException();
        try
        {
            await safe.RunScheduledAsync([new byte[] { 1 }], new ReadyLoops(2), reference,
                iterations: new(observe: _ => throw observer));
            throw new Exception("Recovered user observer");
        }
        catch (DivideByZeroException error) when (error == observer) { }
    }

    private static async Task ConcurrentDispatch(LinkedEntry entry, EffectDomain domain, bool reference)
    {
        using var budget = CpuExecution.Limit(2);
        using var cancel = new CancellationTokenSource();
        var held = Gate();
        var cleaning = Gate();
        var finish = Gate();
        var ledger = domain.Scope("ledger");
        var totals = new List<int>();
        var runner = new AsyncEntryRunner(entry, async (binding, args, _) =>
        {
            Check(binding.Contract.Name == Save.Contract.Name, "Stored hit called supplier");
            totals.Add((int)args[2]);
            if (totals.Count != 1) return args[1];
            try { return await held.Task; }
            finally
            {
                cleaning.SetResult(0);
                await finish.Task;
            }
        }, domain);
        var plans = new[] { new ReadyLoops(2), new ReadyLoops(2), new ReadyLoops(2) };
        Task<object> Order(byte units, CancellationToken token = default) =>
            runner.RunScheduledAsync(new DispatchCase("shared", 1, 7, Edge: units).Args, plans[units - 1], reference, token);
        var first = Order(1);
        var queued = Order(2, cancel.Token);
        try
        {
            Check(ledger.Waiting == 1 && totals.SequenceEqual([3303]), "Second order missed receiver queue");
            held.SetResult(1);
            await cleaning.Task.WaitAsync(Limit);
            Check(ledger.Waiting == 1 && totals.SequenceEqual([3303]) && !first.IsCompleted,
                "Second write crossed provider cleanup");
            cancel.Cancel();
            await Canceled(queued, cancel.Token);
            Check(!first.IsCompleted && ledger.Waiting == 0, "Cancellation escaped the waiting order");
            finish.SetResult(0);
            Check((int)await first.WaitAsync(Limit) == 3303 && (int)await Order(3).WaitAsync(Limit) == 3305 &&
                totals.SequenceEqual([3303, 3303, 3305, 3305]) && ledger.Waiting == 0 &&
                plans.All(p => p.Demands == 4 && p.Starts == 3 && p.Hits == 1), "Cross-request reuse or stale waiter");
        }
        finally
        {
            held.TrySetResult(1);
            finish.TrySetResult(0);
            await Drain(Task.WhenAll(first, queued));
        }
    }
}
