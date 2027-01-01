// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class Program
{
    private static async Task DispatchRun(LinkedEntry entry, EffectDomain domain, DispatchCase c, bool reference,
        bool json, int? ordinaryVisits = null)
    {
        using var budget = CpuExecution.Limit(c.Workers);
        using var stop = new CancellationTokenSource();
        var name = c.Name;
        var log = new AsyncEntryLog();
        var ledger = domain.Scope("ledger");
        var reads = new List<int>();
        var saves = new List<int[]>();
        var events = new ConcurrentQueue<string>();
        var entered = Enumerable.Range(0, 4).Select(_ => Gate()).ToArray();
        var gates = entered.Select(_ => Gate()).ToArray();
        var errors = entered.Select((_, i) => new IOException($"failure-{i}")).ToArray();
        int active = 0, confirmed = 0;
        async Task<object> Host(HostBinding binding, object[] args, CancellationToken token)
        {
            bool read = binding.Contract.Name == Supplier.Contract.Name;
            int index;
            if (read)
            {
                index = reads.Count;
                reads.Add((int)args.Single());
            }
            else
            {
                Check(binding.Contract.Name == Save.Contract.Name && confirmed == saves.Count, "Ledger order");
                index = 2 + saves.Count;
                saves.Add(args.Cast<int>().ToArray());
            }
            Interlocked.Increment(ref active);
            events.Enqueue($"enter {index}");
            entered[index].SetResult(0);
            try
            {
                var answer = await gates[index].Task;
                if (!read) confirmed++;
                events.Enqueue($"ack {index} {answer}");
                return answer;
            }
            finally
            {
                Interlocked.Decrement(ref active);
                events.Enqueue($"leave {index}");
            }
        }
        void Release(int index, int reply, bool fail = false)
        {
            events.Enqueue($"release {index} {(fail ? "fault" : reply)}");
            if (fail) gates[index].SetException(errors[index]);
            else gates[index].SetResult(reply);
        }
        void Cancel(string point)
        {
            events.Enqueue("cancel " + point);
            stop.Cancel();
        }
        using var barrier = c.GateWorkers ? new Barrier(c.Workers) : null;
        int visits = 0, opens = 0, closes = 0;
        var threads = new ConcurrentDictionary<int, int>();
        void Visit(int slot, IterationEvent e)
        {
            if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closes);
            if (e.Phase != IterationPhase.Visit) return;
            if (Interlocked.Increment(ref visits) == 1 && name == "cancel-loop") Cancel("packing");
            if (e.Visits != 1 || !c.GateWorkers || Interlocked.Increment(ref opens) > c.Workers) return;
            Check(Volatile.Read(ref active) == c.ExpectedPending,
                "Unexpected host work during CPU visit");
            threads.TryAdd(Environment.CurrentManagedThreadId, slot);
            if (!barrier!.SignalAndWait(Limit)) throw new TimeoutException("Missing concurrent loop");
        }
        var evidence = name == "custom" ? new ReadyLoops(c.Workers) : new ReadyLoops(c.Workers, Visit);
        var runner = new AsyncEntryRunner(entry, Host, domain, maxPending: c.Capacity);
        var releaseLedger = Gate();
        var owner = name == "cancel-queued" ? ledger.RunExclusiveAsync(_ => releaseLedger.Task) : Task.FromResult<object>(0);
        var task = runner.RunScheduledAsync(c.Args, evidence, reference, stop.Token, log: log);
        int held = reads.Count;
        string outcome;
        try
        {
            Check(log.Read().Events.Count(e => e.Phase == "pending" && e.Provider == Supplier.Contract.Name) == held &&
                gates.Take(held).All(g => !g.Task.IsCompleted), "Counted a settled supplier as a wait");
            if (c.GateWorkers)
                Check(held == c.ExpectedPending && (held == 0 || saves.Count == 0) &&
                    evidence is { Candidates: 4, Demands: 4, Starts: 3, Hits: 1 } && closes == 3 && visits == 9 &&
                    evidence.Peak == c.Workers && threads.Count == c.Workers &&
                    threads.Values.Distinct().Count() == c.Workers && !task.IsCompleted,
                    $"Missed demand or overlap {c} reads {held} starts {evidence.Starts} hits {evidence.Hits} peak {evidence.Peak} visits {visits}");
            if (name is "cancel-read" or "cancel-loop")
            {
                if (name == "cancel-read") Cancel("supplier");
                Check(!task.IsCompleted && held > 0, "Returned before supplier drain");
                for (int i = 0; i < held; i++) Release(i, 5);
            }
            else
            {
                bool fail = name is "reads-fail" or "reads-fail-forward";
                if (held == 2)
                {
                    int first = name is "forward" or "reads-fail-forward" ? 0 : 1;
                    Release(first, first == 0 ? 5 : 3, fail);
                    await Observe(log, first + 1, fail ? "failed" : "settled");
                    Check(saves.Count == 0, "Save before both replies");
                    Release(1 - first, first == 0 ? 3 : 5, fail);
                }
                else if (held == 1) Release(0, name == "supplied-zero" ? 0 : 5, fail);
                if (held == 1 && await Task.WhenAny(task, entered[1].Task, entered[2].Task).WaitAsync(Limit) == entered[1].Task)
                    Release(1, 3);
                if (name == "cancel-queued")
                {
                    Check(ledger.Waiting == 1 && saves.Count == 0, "Expected a queued claim");
                    Cancel("queue");
                }
                else if (await Task.WhenAny(task, entered[2].Task).WaitAsync(Limit) == entered[2].Task)
                {
                    Check(saves.Count == 1 && saves[0][0] == c.First, "First ledger claim");
                    if (name is "cancel-save" or "cancel-unknown")
                    {
                        Cancel("save");
                        Check(!task.IsCompleted, "Returned before ledger cleanup");
                    }
                    Release(2, name == "receipts" ? int.MaxValue : saves[0][1], name is "save-fails" or "cancel-unknown");
                    if (await Task.WhenAny(task, entered[3].Task).WaitAsync(Limit) == entered[3].Task)
                    {
                        Check(saves.Count == 2 && saves[1][0] == c.Second, "Second ledger claim");
                        Release(3, name == "receipts" ? 1 : saves[1][1]);
                    }
                }
            }
            try { outcome = (await task.WaitAsync(Limit)).ToString()!; }
            catch (Exception ex) when (ScalarRunner.Classify(ex) != null) { outcome = ScalarRunner.Classify(ex).ToString()!; }
            catch (IOException ex) when (ex == errors[0] || ex == errors[2]) { outcome = ex.Message; }
            catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token && task.IsCanceled)
            { outcome = "canceled"; }
        }
        finally
        {
            releaseLedger.TrySetResult(0);
            foreach (var g in gates) g.TrySetResult(0);
            await Drain(Task.WhenAll(task, owner));
        }
        var view = log.Read();
        Check(active == 0 && ledger.Waiting == 0 && view.Finished && !view.Truncated, "Dispatch did not drain");
        await ledger.RunExclusiveAsync(_ => Task.FromResult(0)).WaitAsync(Limit);
        if (name != "custom")
        {
            int[] expectedReads = name switch
            {
                "zero" or "inline-zero" or "wrapped-zero" or "last-fit" or "overflow" or "invalid" or "serial-invalid" or "cancel-queued" => [],
                "one" or "other" or "supplied-zero" => [8],
                "same-key" => [2, 2],
                "named" or "cancel-read" => [2],
                _ => [2, 8]
            };
            (int left, int right) = name switch
            {
                "named" => (1279, 1281), "zero" or "inline-zero" or "wrapped-zero" => (9, 3313),
                "one" => (9, 1281), "other" => (1279, 11),
                "supplied-zero" => (9, 11), "last-fit" => (int.MaxValue, 0), _ => (1279, 773)
            };
            string expected = name switch
            {
                "invalid" or "serial-invalid" => "Contract",
                "overflow" or "receipts" => "Overflow",
                "reads-fail" or "reads-fail-forward" => "failure-0", "save-fails" => "failure-2",
                _ when name.StartsWith("cancel-") => "canceled",
                _ => (left + right).ToString()
            };
            int writes = name switch
            {
                "save-fails" or "cancel-save" or "cancel-unknown" => 1,
                "receipts" => 2,
                _ => int.TryParse(expected, out _) ? 2 : 0
            };
            int[][] expectedSaves = [[c.First, left, left + right], [c.Second, right, left + right]];
            Check(reads.SequenceEqual(expectedReads) && outcome == expected && saves.Count == writes &&
                confirmed == (name is "save-fails" or "cancel-unknown" ? 0 : writes) &&
                saves.Select((s, i) => s.SequenceEqual(expectedSaves[i])).All(ok => ok),
                $"{name} unexpected {outcome}, reads [{string.Join(",", reads)}], writes {saves.Count}, acks {confirmed}");
            Check(evidence.Peak <= c.Workers && view.Events.Count(e => e.Phase == "started") == reads.Count + writes,
                "Dispatch exceeded admissions");
            if (name == "serial-invalid") Check(evidence.Starts == 0, "Packing crossed a failed serial edge");
            if (name == "serial") Check(held == 1 && evidence.StartsWhilePending == 0, "Packing crossed a serial edge");
            if (c.GateWorkers)
                Check(evidence.StartsWhilePending == (held == 0 ? 0 : 3), "Wrong pending work at traversal start");
            if (name is "reads-fail" or "reads-fail-forward")
            {
                var failed = view.Events.Where(e => e.Provider == Supplier.Contract.Name && e.Phase == "failed")
                    .Select(e => e.Occurrence);
                Check(held == 2 && failed.SequenceEqual(name == "reads-fail" ? [2, 1] : [1, 2]) &&
                    view.Events[^1] is { Occurrence: 0, Phase: "failed" }, "Wrong supplier or request failure order");
            }
            if (name == "cancel-queued") Check(view.Events.Any(e => e.Phase == "canceled"), "Lost withdrawal");
            if (name is "cancel-save" or "cancel-unknown")
                Check(view.Events[^1].Phase == "canceled" && view.Events.Any(e =>
                    e.Provider == Save.Contract.Name && e.Phase == (confirmed == 1 ? "settled" : "failed")),
                    "Lost the provider's outcome during cancellation");
        }
        // A fault or stop can also prevent dispatch. Count avoided reads only on success.
        int? skipped = int.TryParse(outcome, out _)
            ? entry.Entry.Plan.Steps.Count(s => s.Activity.Name == Supplier.Contract.Name) - reads.Count : null;
        if (name is "zero" or "inline-zero" or "wrapped-zero") Check(skipped == 2, "A stored hit lost a dormant supplier");
        if (name is "one" or "other" or "supplied-zero") Check(skipped == 1, "Mixed stored and supplied cuts");
        int? gatedThreads = c.GateWorkers ? threads.Count : null;
        if (json)
            Console.WriteLine(JsonSerializer.Serialize(new { name, reference, c.Workers, c.Capacity, c.First, c.Second,
                c.Edge, reads, skipped, held, saves, confirmed, events, view.Events, view.Finished, active, evidence.Candidates,
                evidence.Demands, evidence.Starts, evidence.Hits, evidence.Peak, evidence.StartsWhilePending,
                gatedThreads, ordinaryVisits, visits, closes, outcome }));
        else
            Console.WriteLine($"{name} {(reference ? "checked" : "prepared")} workers {c.Workers} cap {c.Capacity} " +
                $"suppliers [{string.Join(",", reads)}] skipped {skipped?.ToString() ?? "n/a"} pending {held} eligible {evidence.Candidates} " +
                $"demanded {evidence.Demands} ran {evidence.Starts} reused {evidence.Hits} peak {evidence.Peak} " +
                (ordinaryVisits == null ? "" : $"visits {ordinaryVisits} to {visits} on {gatedThreads} gated threads ") +
                $"during holds {evidence.StartsWhilePending} writes [{string.Join(" then ", saves.Select(s => string.Join(",", s)))}] " +
                $"confirmed {confirmed} -> {outcome}");
    }
}
