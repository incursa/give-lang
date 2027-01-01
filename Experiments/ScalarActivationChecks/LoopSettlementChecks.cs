// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    // A read is part of the inner stop decision. An admitted request may
    // outlive cancellation, but the next item must not be dispatched.
    private static async Task PendingReads()
    {
        const string source = """
            namespace Ledger;
            read int Rate(int line);
            public int Quote(int rows) {
                var cost=0;
                var units=0;
                for(var row=0;row<rows;row++){
                    for(var item=0;item<2;item++){
                        var price=Rate(row*2+item);
                        cost+=price;
                        units++;
                        if(price<0){break;}
                    }
                    if(units<0){break;}
                }
                return Recover(cost,units);
            }
            """;
        const string name = "Ledger.Quote";
        var app = new GivePackage([new SourceText(source, "Ledger.gv")], entries: [name]);
        var package = EntryPackage.Read(app.Model.Write());
        var binding = new HostBinding(new("host.Ledger.Rate", ["int"], "int", Effect.Read));
        var linked = package.Link([name], [binding])[name];
        foreach (bool reference in new[] { true, false })
        foreach (int cut in new[] { 0, 1, 4, 15 })
        foreach (string outcome in new[] { "settled", "failed", "canceled" })
        {
            var reply = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var admitted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var issued = new List<int>();
            var trace = new List<IterationEvent>();
            var log = new AsyncEntryLog();
            using var cancel = new CancellationTokenSource();
            var timeout = TimeSpan.FromSeconds(30);
            string label = $"checked={reference}, line {cut}, {outcome}";
            bool hold = true;
            var runner = new AsyncEntryRunner(linked, (_, args, token) =>
            {
                int line = (int)args[0];
                issued.Add(line);
                if (!hold || line != cut) return Task.FromResult<object>(line + 1);
                admitted.SetResult(token);
                return reply.Task;
            });
            Task<object> Run(CancellationToken token, AsyncEntryLog? recording) =>
                reference ? runner.RunCheckedAsync([8], token, new(24, trace.Add), recording)
                          : runner.RunAsync([8], token, new(24, trace.Add), recording);
            var task = Run(cancel.Token, log);
            await Task.WhenAny(admitted.Task, task).WaitAsync(timeout);
            if (task.IsCompleted) throw new Exception($"{label} returned before the held read: {await task}");
            var provider = await admitted.Task;
            cancel.Cancel();
            bool drainedEarly = task.IsCompleted || log.Read().Finished;
            if (outcome == "settled") reply.SetResult(1);
            else if (outcome == "failed") reply.SetException(new IOException("late read fault"));
            else reply.SetCanceled(provider);

            bool canceled = false;
            try { await task.WaitAsync(timeout); }
            catch (OperationCanceledException error) { canceled = error.CancellationToken == cancel.Token; }
            Check(canceled && provider.IsCancellationRequested && !drainedEarly, label + " cancellation identity and drain");
            Check(issued.SequenceEqual(Enumerable.Range(0, cut + 1)), label + " read past cancellation");
            var snapshot = log.Read();
            Check(snapshot.Finished && !snapshot.Truncated && snapshot.Events is
                [.., { Phase: "pending" }, { Phase: "cancel-requested" }, var last, { Phase: "canceled", Occurrence: 0 }]
                && last.Phase == outcome && last.Occurrence == cut + 1, label + " provider settlement before terminal");
            CheckRelease(trace, label);

            hold = false;
            trace.Clear();
            issued.Clear();
            Check((await Run(default, null).WaitAsync(timeout)).Equals(136) &&
                issued.SequenceEqual(Enumerable.Range(0, 16)), label + " fresh provider state");
            CheckRelease(trace, label);
        }
    }

    // The first operand has a pending provider. The second operand
    // exhausts its nested loop allowance while that provider is held.
    // A late provider fault cannot take the place of the quota refusal.
    private static async Task PendingQuota()
    {
        const string source = """
            namespace Supply;
            read int Rate(int n);
            public int Total(int n) {
                var rate=Rate(n);
                var sum=0;
                var count=0;
                for(var row=0;row<n;row++){
                    for(var item=0;item<3;item++){
                        sum+=row+item;
                        count++;
                    }
                    if(count<0){break;}
                }
                return rate+sum+count;
            }
            """;
        const string name = "Supply.Total";
        var app = new GivePackage([new SourceText(source, "Supply.gv")], entries: [name]);
        var binding = new HostBinding(new("host.Supply.Rate", ["int"], "int", Effect.Read));
        var linked = EntryPackage.Read(app.Model.Write()).Link([name], [binding])[name];
        foreach (bool reference in new[] { true, false })
        foreach (int quota in new[] { 1, 2, 7, 31 })
        foreach (bool fail in new[] { false, true })
        {
            int started = 0;
            var reply = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var log = new AsyncEntryLog();
            var trace = new List<IterationEvent>();
            var options = new IterationOptions(quota, trace.Add);
            var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runner = new AsyncEntryRunner(linked, (_, _, token) =>
            {
                started++;
                token.Register(() => withdrawn.TrySetResult());
                if (fail) token.Register(() => throw new IOException("provider cleanup"));
                return reply.Task;
            }, maxPending: 2);
            var pending = reference ? runner.RunCheckedAsync([8], iterations: options, log: log)
                                    : runner.RunAsync([8], iterations: options, log: log);
            await Task.WhenAny(withdrawn.Task, pending).WaitAsync(TimeSpan.FromSeconds(30));
            bool waiting = !pending.IsCompleted && withdrawn.Task.IsCompleted && !log.Read().Finished;
            if (fail) reply.SetException(new IOException("late provider fault"));
            else reply.SetResult(42);
            bool refused = false;
            try { await pending.WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (IterationLimitException error) { refused = error.Limit == quota; }
            string label = $"checked={reference}, quota {quota}, failure={fail}";
            Check(started == 1 && waiting && refused, label + " drain before refusal");
            Check(trace.Count(e => e.Phase == IterationPhase.Visit) == quota, label + " admitted visits");
            CheckRelease(trace, label);
            var result = log.Read();
            Check(result.Finished && !result.Truncated && result.Events[^1] is { Phase: "failed", Occurrence: 0 }
                && result.Events[^2].Phase == (fail ? "failed" : "settled")
                && result.Events.Count(e => e.Phase == "cancel-callback-failed") == (fail ? 1 : 0),
                label + " cleanup and settlement order");
        }
    }
}
