// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Threading.Channels;
using Monad.Computation;
using Monad.MapExecution;

// An independent, finite outcome/admission oracle for nested retained values.
// The expectations below are written in terms of named sites and field order;
// the Plan.Create graph is constructed separately and is never inspected by
// the oracle to decide a value, demand or primary fault.
internal static class NestedSchedules
{
    private const string Child = "record.Child.a.int.b.int@unit.App";
    private const string Outer = "record.Outer.inner.(Child.a.int.b.int).mirror.int@unit.App";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Read(int id, char site) => Op(id, "host." + site, "int", 1) with { Effect = Effect.Read };
    private static Activity Audit(int id) => Op(id, "host.W", "int") with {
        Effect = Effect.Ordered, Resource = "audit"
    };
    private static HostBinding Binding(char site) => site == 'W'
        ? new(new("host.W", [], "int", Effect.Ordered, "audit"), "ledger")
        : new(new("host." + site, ["int"], "int", Effect.Read));
    private static TaskCompletionSource<object> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool valid, string detail)
    {
        if (!valid) throw new InvalidDataException("Nested schedules: " + detail);
    }
    private static async Task<T> Failure<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    private sealed record Specification(bool Whole)
    {
        // The Gate is a success prerequisite; Audit is an independent ordered
        // completion root. A projected mirror needs B only; publishing the
        // whole Outer needs A and B, while B remains one occurrence despite
        // both inner and mirror paths.
        public string Initial => "CW";
        public string AfterGate => Whole ? "AB" : "B";
        public string ExpectedSites(bool gateFails) => gateFails ? "CW" : Whole ? "CWAB" : "CWB";
        public char Primary(string faults) =>
            faults.Contains('C') ? 'C' :
            Whole && faults.Contains('A') ? 'A' :
            faults.Contains('B') ? 'B' :
            faults.Contains('W') ? 'W' : default;
        public int Value => 3;
    }

    private static LinkedEntry Model(bool whole)
    {
        var steps = new List<Activity> { Arg(1), Read(2, 'A'), Read(3, 'B'),
            Op(4, "Record", Child, 2, 3), Op(5, "Field.1", "int", 4), Read(6, 'C'),
            Op(7, "Record", Outer, 4, 5) with { After = [6] } };
        int result;
        if (whole) result = 7;
        else { steps.Add(Op(8, "Field.2", "int", 7)); result = 8; }
        steps.Add(Audit(steps.Count + 1));
        var plan = Plan.Create([.. steps], result);
        Check(plan.Roots.SequenceEqual([result, result + 1]), "fixture lost independent completion root");
        var package = whole
            ? new EntryPackage([new("App.Main", plan)], ["App.Main"], null, null,
                [new("App.Main", ["int"], Outer)])
            : new EntryPackage([new("App.Main", plan)], ["App.Main"]);
        // Force the same checked wire reader used by a stored package.
        var copy = EntryPackage.Read(package.Write());
        return copy.Link(["App.Main"], [Binding('A'), Binding('B'), Binding('C'), Binding('W')])["App.Main"];
    }

    private static void Value(Specification spec, object? result)
    {
        if (!spec.Whole) { Check(result is 3, "projected mirror value"); return; }
        var outer = result as PublishedRecord;
        Check(outer is { Type: "Outer" } && outer.Fields["mirror"] is 3,
            "outer whole-value publication");
        var inner = outer!.Fields["inner"] as PublishedRecord;
        Check(inner is { Type: "Child" } && inner.Fields["a"] is 2 && inner.Fields["b"] is 3,
            "nested field order or shared mirror");
    }

    private sealed class Trial(Specification spec, string faults, string ready)
    {
        private readonly ConcurrentQueue<char> seen = new();
        private readonly Channel<char> started = Channel.CreateUnbounded<char>();
        private readonly Dictionary<char, TaskCompletionSource<object>> gates =
            "CWAB".ToDictionary(site => site, _ => Gate());
        private readonly Dictionary<char, IOException> errors =
            "CWAB".ToDictionary(site => site, site => new IOException("site " + site));
        public string Seen => new(seen.ToArray());
        public TaskCompletionSource<object> At(char site) => gates[site];
        public IOException Error(char site) => errors[site];
        public object Sync(HostBinding binding, object[] args)
        {
            char site = Enter(binding, args);
            if (faults.Contains(site)) throw errors[site];
            return Response(site);
        }
        public Task<object> Async(HostBinding binding, object[] args, CancellationToken token)
        {
            Check(token.CanBeCanceled && !token.IsCancellationRequested, "invalid callback token");
            char site = Enter(binding, args);
            if (ready.Contains(site))
                return faults.Contains(site) ? Task.FromException<object>(errors[site]) :
                    Task.FromResult<object>(Response(site));
            return gates[site].Task;
        }
        private char Enter(HostBinding binding, object[] args)
        {
            char site = binding.Contract.Name[^1];
            Check(site == 'W' ? args.Length == 0 : args is [int n] && n == 1,
                "wrong host argument");
            seen.Enqueue(site);
            started.Writer.TryWrite(site);
            Check(seen.Count(c => c == site) == 1, "duplicate site " + site);
            return site;
        }
        private static int Response(char site) => site switch {
            'A' => 2, 'B' => 3, 'C' => 5, 'W' => 7, _ => throw new InvalidOperationException()
        };
        public void Release(char site) {
            if (faults.Contains(site)) gates[site].SetException(errors[site]);
            else gates[site].SetResult(Response(site));
        }
        public async Task<char> AwaitStart() =>
            await started.Reader.ReadAsync().AsTask().WaitAsync(Limit);
        public void CheckSites(bool gateFails)
        {
            string expected = spec.ExpectedSites(gateFails);
            Check(Seen.Length == expected.Length &&
                Seen.OrderBy(c => c).SequenceEqual(expected.OrderBy(c => c)),
                $"expected site set {expected}, saw {Seen}");
        }
        public void CheckOutcome(object? value, Exception? error)
        {
            char primary = spec.Primary(faults);
            if (primary == default) { Check(error == null, "unexpected failure " + error); Value(spec, value); }
            else Check(ReferenceEquals(error, errors[primary]),
                $"expected primary {primary}, saw {error}");
        }
    }

    internal static async Task Run()
    {
        foreach (bool whole in new[] { false, true })
        {
            var spec = new Specification(whole);
            var entry = Model(whole);
            foreach (string faults in new[] { "", "BW", "ABW", "CW", "AW" })
            {
                Reference(spec, entry, faults);
                await Ready(spec, entry, faults).WaitAsync(Limit);
                foreach (string roots in new[] { "CW", "WC" })
                foreach (string fields in whole ? new[] { "AB", "BA" } : new[] { "B" })
                    await Held(spec, entry, faults, roots, fields).WaitAsync(Limit);
            }
            await Mixed(spec, entry).WaitAsync(Limit);
            await Canceled(spec, entry, afterGate: false).WaitAsync(Limit);
            await Canceled(spec, entry, afterGate: true).WaitAsync(Limit);
        }
        await Guards().WaitAsync(Limit);
        await ContendedReceiver().WaitAsync(Limit);
    }

    private static void Reference(Specification spec, LinkedEntry entry, string faults)
    {
        foreach (bool checkedMode in new[] { false, true })
        {
            var trial = new Trial(spec, faults, "CWAB");
            var runner = new EntryRunner(entry, trial.Sync);
            object? value = null;
            Exception? error = null;
            try { value = checkedMode ? runner.RunChecked([1]) : runner.Run([1]); }
            catch (Exception observed) { error = observed; }
            trial.CheckSites(faults.Contains('C'));
            trial.CheckOutcome(value, error);
        }
    }

    private static async Task Ready(Specification spec, LinkedEntry entry, string faults)
    {
        foreach (bool checkedMode in new[] { false, true })
        {
            var trial = new Trial(spec, faults, "CWAB");
            var runner = new AsyncEntryRunner(entry, trial.Async);
            object? value = null;
            Exception? error = null;
            try { value = await (checkedMode ? runner.RunCheckedAsync([1]) :
                runner.RunAsync([1])).WaitAsync(Limit); }
            catch (Exception observed) { error = observed; }
            trial.CheckSites(faults.Contains('C'));
            trial.CheckOutcome(value, error);
        }
    }

    private static async Task Held(Specification spec, LinkedEntry entry, string faults,
        string rootOrder, string fieldOrder)
    {
        foreach (bool checkedMode in new[] { false, true })
        {
            var trial = new Trial(spec, faults, "");
            var runner = new AsyncEntryRunner(entry, trial.Async);
            var work = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            var initial = new[] { await trial.AwaitStart(), await trial.AwaitStart() };
            Check(initial.Order().SequenceEqual(spec.Initial.Order()) && !work.IsCompleted,
                "initial independent roots were withheld");
            foreach (char site in rootOrder)
            {
                trial.Release(site);
                if (site == 'C' && !faults.Contains('C'))
                {
                    var fields = new char[spec.AfterGate.Length];
                    for (int i = 0; i < fields.Length; i++) fields[i] = await trial.AwaitStart();
                    Check(fields.Order().SequenceEqual(spec.AfterGate.Order()),
                        "After or nested field demand differs from oracle");
                }
                if (rootOrder[^1] != site) Check(!work.IsCompleted, "early publication of a held root");
            }
            if (!faults.Contains('C'))
                foreach (char site in fieldOrder) { trial.Release(site); if (site != fieldOrder[^1])
                    Check(!work.IsCompleted, "partial nested publication"); }
            object? value = null;
            Exception? error = null;
            try { value = await work.WaitAsync(Limit); }
            catch (Exception observed) { error = observed; }
            trial.CheckSites(faults.Contains('C'));
            trial.CheckOutcome(value, error);
        }
    }

    private static async Task Mixed(Specification spec, LinkedEntry entry)
    {
        // Gate is ready, Audit and B are held. A is ready for a whole
        // result; a projected mirror must not even admit A.
        foreach (bool checkedMode in new[] { false, true })
        foreach (bool auditFirst in new[] { false, true })
        {
            var trial = new Trial(spec, "", spec.Whole ? "CA" : "C");
            var runner = new AsyncEntryRunner(entry, trial.Async);
            var work = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            string expected = spec.ExpectedSites(false);
            var started = new char[expected.Length];
            for (int i = 0; i < started.Length; i++) started[i] = await trial.AwaitStart();
            Check(started.Order().SequenceEqual(expected.Order()),
                "mixed ready/held responses changed admission");
            char first = auditFirst ? 'W' : 'B';
            char last = auditFirst ? 'B' : 'W';
            trial.Release(first);
            Check(!work.IsCompleted, "mixed case published before both held responses");
            trial.Release(last);
            Value(spec, await work.WaitAsync(Limit));
            trial.CheckSites(false);
        }
    }

    private static async Task Canceled(Specification spec, LinkedEntry entry, bool afterGate)
    {
        foreach (bool checkedMode in new[] { false, true })
        {
            var trial = new Trial(spec, "", "");
            using var stop = new CancellationTokenSource();
            var runner = new AsyncEntryRunner(entry, trial.Async);
            var work = checkedMode ? runner.RunCheckedAsync([1], stop.Token) : runner.RunAsync([1], stop.Token);
            var initial = new[] { await trial.AwaitStart(), await trial.AwaitStart() };
            Check(initial.Order().SequenceEqual(spec.Initial.Order()), "cancel initial roots");
            if (afterGate)
            {
                trial.Release('C');
                var fields = new char[spec.AfterGate.Length];
                for (int i = 0; i < fields.Length; i++) fields[i] = await trial.AwaitStart();
                Check(fields.Order().SequenceEqual(spec.AfterGate.Order()), "cancel after-gate field starts");
            }
            stop.Cancel();
            Check(!work.IsCompleted, "cancellation abandoned admitted tasks");
            trial.Release('W');
            if (!afterGate) trial.Release('C');
            else foreach (char site in spec.AfterGate) trial.Release(site);
            var error = await Failure<OperationCanceledException>(work.WaitAsync(Limit));
            Check(work.IsCanceled && error.CancellationToken == stop.Token,
                "external cancellation lost identity or cleanup");
            trial.CheckSites(!afterGate);
        }
    }

    private static async Task Guards()
    {
        const string pair = "record.Pair.left.int.right.int@unit.App";
        var plan = Plan.Create([Arg(1), Read(2, 'A'), Read(3, 'B'),
            Op(4, "Record", pair, 2, 3),
            Op(5, "Field.0", "int", 4) with { Guards = [1] },
            Op(6, "Field.1", "int", 4) with { Guards = [-1] },
            new Activity(7, Form.Select, "Select", "int", [1, 5, 6], [], []), Audit(8)], 7);
        var entry = new EntryRegistry([new("App.Main", plan)]).Link(["App.Main"],
            [Binding('A'), Binding('B'), Binding('W')])["App.Main"];
        foreach (int flag in new[] { 0, 1 })
        foreach (bool checkedMode in new[] { false, true })
        {
            char selected = flag == 0 ? 'B' : 'A';
            char unused = flag == 0 ? 'A' : 'B';
            var sites = new ConcurrentQueue<char>();
            object Sync(HostBinding binding, object[] _) {
                char site = binding.Contract.Name[^1]; sites.Enqueue(site);
                if (site == unused) throw new IOException("unselected");
                return site == 'W' ? 7 : site == 'A' ? 2 : 3;
            }
            var sync = new EntryRunner(entry, Sync);
            Check((int)(checkedMode ? sync.RunChecked([flag]) : sync.Run([flag])) ==
                (flag == 0 ? 3 : 2) && sites.Count == 2 && !sites.Contains(unused),
                "synchronous guarded projection admitted loser");
            sites.Clear();
            var async = new AsyncEntryRunner(entry, (binding, args, _) => Task.FromResult(Sync(binding, args)));
            Check((int)await (checkedMode ? async.RunCheckedAsync([flag]) : async.RunAsync([flag])).WaitAsync(Limit) ==
                (flag == 0 ? 3 : 2) && sites.Count == 2 && !sites.Contains(unused),
                "asynchronous guarded projection admitted loser");
        }
    }

    private static async Task ContendedReceiver()
    {
        var spec = new Specification(true);
        foreach (bool checkedMode in new[] { false, true })
        {
            var entry = Model(true);
            var domain = new EffectDomain();
            var first = Gate();
            var second = Gate();
            var started = Channel.CreateUnbounded<int>();
            int audits = 0;
            var runner = new AsyncEntryRunner(entry, (binding, _, _) => {
                if (binding.Contract.Name != "host.W") return Task.FromResult<object>(binding.Contract.Name switch {
                    "host.A" => 2, "host.B" => 3, _ => 5
                });
                int id = Interlocked.Increment(ref audits);
                started.Writer.TryWrite(id);
                return id == 1 ? first.Task : second.Task;
            }, domain);
            var one = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(await started.Reader.ReadAsync().AsTask().WaitAsync(Limit) == 1,
                "first ordered root did not start");
            var two = checkedMode ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(audits == 1 && domain.Scope("ledger").Waiting == 1 &&
                !one.IsCompleted && !two.IsCompleted, "receiver claim allowed overtaking");
            first.SetResult(7);
            Value(spec, await one.WaitAsync(Limit));
            Check(await started.Reader.ReadAsync().AsTask().WaitAsync(Limit) == 2,
                "second ordered root did not start after cleanup");
            second.SetResult(7);
            Value(spec, await two.WaitAsync(Limit));
            Check(audits == 2 && domain.Scope("ledger").Waiting == 0,
                "receiver claim leaked after nested publication");
        }
    }
}
