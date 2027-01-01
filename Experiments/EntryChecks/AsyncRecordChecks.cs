// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Source-free record demand gates. The async scheduler and the synchronous
// reference must agree on selected fields, failures, and final publication.
internal static class AsyncRecordChecks
{
    private const string Pair = "record.Pair.first.int.spare.int@unit.App";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Number(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Use(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Read(int id, string name) =>
        Use(id, "host." + name, "int", 1) with { Effect = Effect.Read };
    private static HostBinding Binding(string name) =>
        new(new("host." + name, ["int"], "int", Effect.Read));
    private static TaskCompletionSource<object> Reply() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException("Async record: " + reason);
    }
    private static LinkedEntry Link(Plan plan, bool record, params HostBinding[] bindings)
    {
        if (!record)
            return new EntryRegistry([new("App.Main", plan)]).Link(["App.Main"], [.. bindings])["App.Main"];
        return LinkRecord(plan, Pair, bindings);
    }
    private static LinkedEntry LinkRecord(Plan plan, string type, params HostBinding[] bindings)
    {
        var package = new EntryPackage([new("App.Main", plan)], ["App.Main"], null, null,
            [new("App.Main", ["int"], type)]);
        return package.Link(["App.Main"], [.. bindings])["App.Main"];
    }
    private static async Task<T> Failure<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
    private static void SyncReference(LinkedEntry linked, object expected,
        Func<HostBinding, object[], object> host)
    {
        var runner = new EntryRunner(linked, host);
        foreach (bool strict in new[] { false, true })
        {
            object value = strict ? runner.RunChecked([1]) : runner.Run([1]);
            Check(Equals(value, expected), "synchronous checked/prepared projection changed");
        }
    }

    internal static async Task Run()
    {
        await LazyProjection().WaitAsync(Limit);
        await GuardedProjection().WaitAsync(Limit);
        await SharedOccurrence().WaitAsync(Limit);
        await WholePublication().WaitAsync(Limit);
        await FailingWholeRecord().WaitAsync(Limit);
        await NestedPublication().WaitAsync(Limit);
        await MandatoryAfter().WaitAsync(Limit);
        await HeldRootAndRecord().WaitAsync(Limit);
    }

    private static async Task LazyProjection()
    {
        // The spare field faults if demanded. A field projection owns only
        // the selected cell, so even a held left read may finish successfully.
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Number(3, 0),
            Use(4, "Div", "int", 1, 3), Use(5, "Record", Pair, 2, 4),
            Use(6, "Field.0", "int", 5)], 6);
        var linked = Link(plan, false, Binding("Left"));
        SyncReference(linked, 1, (_, _) => 1);
        foreach (bool strict in new[] { false, true })
        {
            var left = Reply();
            int calls = 0;
            var runner = new AsyncEntryRunner(linked, (_, _, _) => {
                calls++; return left.Task;
            });
            // The same runner is reused: first invocation populates prepared
            // state, second is warm. No state may carry across requests.
            for (int visit = 0; visit < 2; visit++)
            {
                if (visit == 1) left = Reply();
                var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
                Check(calls == visit + 1 && !work.IsCompleted, "selected projection read did not start");
                left.SetResult(7 + visit);
                Check(await work is int value && value == 7 + visit,
                    "dormant failure escaped projected field");
            }
        }
    }

    private static async Task GuardedProjection()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left"),
            Read(3, "Right"), Use(4, "Record", Pair, 2, 3),
            Use(5, "Field.0", "int", 4) with { Guards = [1] },
            Use(6, "Field.1", "int", 4) with { Guards = [-1] },
            new Activity(7, Form.Select, "Select", "int", [1, 5, 6], [], [])], 7);
        var linked = Link(plan, false, Binding("Left"), Binding("Right"));
        foreach (int flag in new[] { 0, 1 })
        {
            var calls = new List<string>();
            object Sync(HostBinding binding, object[] _) {
                calls.Add(binding.Contract.Name);
                return binding.Contract.Name == "host.Left" ? 6 : 4;
            }
            var reference = new EntryRunner(linked, Sync);
            Check((int)reference.Run([flag]) == (flag == 0 ? 4 : 6) &&
                calls.SequenceEqual([flag == 0 ? "host.Right" : "host.Left"]),
                "synchronous guarded projection forced another field");
            calls.Clear();
            Check((int)reference.RunChecked([flag]) == (flag == 0 ? 4 : 6) && calls.Count == 1,
                "checked guarded projection forced another field");
            foreach (bool strict in new[] { false, true })
            {
                calls.Clear();
                var runner = new AsyncEntryRunner(linked, (binding, _, _) =>
                    Task.FromResult(Sync(binding, [])));
                object value = strict ? await runner.RunCheckedAsync([flag]) : await runner.RunAsync([flag]);
                Check((int)value == (flag == 0 ? 4 : 6) &&
                    calls.SequenceEqual([flag == 0 ? "host.Right" : "host.Left"]),
                    "async guarded projection forced an unselected field");
            }
        }
    }

    private static async Task SharedOccurrence()
    {
        // Both fields alias one read occurrence. Demanding both projections
        // repeats the value, never the provider call.
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Use(3, "Record", Pair, 2, 2),
            Use(4, "Field.0", "int", 3), Use(5, "Field.1", "int", 3),
            Use(6, "Add", "int", 4, 5)], 6);
        var linked = Link(plan, false, Binding("Left"));
        int syncCalls = 0;
        SyncReference(linked, 12, (_, _) => { syncCalls++; return 6; });
        Check(syncCalls == 2, "synchronous references repeated a provider occurrence");
        foreach (bool strict in new[] { false, true })
        {
            var held = Reply();
            int calls = 0;
            var runner = new AsyncEntryRunner(linked, (_, _, _) => {
                calls++; return held.Task;
            });
            var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(calls == 1 && !work.IsCompleted, "async aliases repeated or withheld the provider");
            held.SetResult(6);
            Check(await work is 12 && calls == 1, "async shared occurrence result");
        }
    }

    private static async Task WholePublication()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Read(3, "Right"),
            Use(4, "Record", Pair, 2, 3)], 4);
        var linked = Link(plan, true, Binding("Left"), Binding("Right"));
        foreach (bool strict in new[] { false, true })
        {
            var reference = new EntryRunner(linked, (binding, _) =>
                binding.Contract.Name == "host.Left" ? 6 : 4);
            var expected = (PublishedRecord)(strict ? reference.RunChecked([1]) : reference.Run([1]));
            Check((int)expected.Fields["first"] == 6 && (int)expected.Fields["spare"] == 4,
                "synchronous whole-record reference");
            var left = Reply();
            var right = Reply();
            var called = new List<string>();
            var runner = new AsyncEntryRunner(linked, (binding, _, _) => {
                called.Add(binding.Contract.Name);
                return binding.Contract.Name == "host.Left" ? left.Task : right.Task;
            });
            for (int visit = 0; visit < 2; visit++)
            {
                if (visit == 1) { left = Reply(); right = Reply(); called.Clear(); }
                var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
                Check(called.SequenceEqual(["host.Left", "host.Right"]) && !work.IsCompleted,
                    "whole-record publication withheld a mandatory field");
                if (visit == 0) right.SetResult(4); else left.SetResult(6);
                Check(!work.IsCompleted, "published a partial record");
                if (visit == 0) left.SetResult(6); else right.SetResult(4);
                var result = (PublishedRecord)await work;
                Check(result.Type == "Pair" && (int)result.Fields["first"] == 6 &&
                    (int)result.Fields["spare"] == 4 && called.Count == 2,
                    "whole-record publication lost a field or repeated a read");
            }
        }
    }

    private static async Task FailingWholeRecord()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Number(3, 0),
            Use(4, "Div", "int", 1, 3), Use(5, "Record", Pair, 2, 4)], 5);
        var linked = Link(plan, true, Binding("Left"));
        var reference = new EntryRunner(linked, (_, _) => 7);
        foreach (bool strict in new[] { false, true })
        {
            try { _ = strict ? reference.RunChecked([1]) : reference.Run([1]);
                throw new InvalidDataException("Expected checked record failure."); }
            catch (DivideByZeroException) { }
            var held = Reply();
            int calls = 0;
            var runner = new AsyncEntryRunner(linked, (_, _, _) => { calls++; return held.Task; });
            var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(calls == 1 && !work.IsCompleted, "failing record skipped its admitted read");
            held.SetResult(7);
            await Failure<DivideByZeroException>(work);
            Check(calls == 1, "record failure repeated its read");
        }
    }

    private static async Task NestedPublication()
    {
        const string child = "record.Child.left.int.right.int@unit.App";
        const string outer = "record.Outer.inner.(Child.left.int.right.int).count.int@unit.App";
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Read(3, "Right"),
            Use(4, "Record", child, 2, 3), Number(5, 2),
            Use(6, "Record", outer, 4, 5)], 6);
        var linked = LinkRecord(plan, outer, Binding("Left"), Binding("Right"));
        foreach (bool strict in new[] { false, true })
        {
            var left = Reply();
            var right = Reply();
            var calls = new List<string>();
            var runner = new AsyncEntryRunner(linked, (binding, _, _) => {
                calls.Add(binding.Contract.Name);
                return binding.Contract.Name == "host.Left" ? left.Task : right.Task;
            });
            var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(calls.Count == 2 && !work.IsCompleted, "nested whole record withheld a leaf");
            right.SetResult(4);
            Check(!work.IsCompleted, "nested record published with a missing leaf");
            left.SetResult(6);
            var result = (PublishedRecord)await work;
            var nested = (PublishedRecord)result.Fields["inner"];
            Check(result.Type == "Outer" && nested.Type == "Child" &&
                (int)nested.Fields["left"] == 6 && (int)nested.Fields["right"] == 4 &&
                (int)result.Fields["count"] == 2,
                "nested whole publication changed a field");
        }
    }

    private static async Task MandatoryAfter()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Gate"), Read(3, "Left"),
            Read(4, "Right"), Use(5, "Record", Pair, 3, 4) with { After = [2] }], 5);
        var linked = Link(plan, true, Binding("Gate"), Binding("Left"), Binding("Right"));
        foreach (bool strict in new[] { false, true })
        foreach (bool fail in new[] { false, true })
        {
            var gate = Reply();
            var calls = new List<string>();
            var runner = new AsyncEntryRunner(linked, (binding, _, _) => {
                calls.Add(binding.Contract.Name);
                return binding.Contract.Name == "host.Gate" ? gate.Task :
                    Task.FromResult((object)(binding.Contract.Name == "host.Left" ? 6 : 4));
            });
            var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(calls.SequenceEqual(["host.Gate"]) && !work.IsCompleted,
                "whole record bypassed its mandatory After gate");
            if (fail)
            {
                var rejected = new IOException("gate");
                gate.SetException(rejected);
                Check(ReferenceEquals(await Failure<IOException>(work), rejected) && calls.Count == 1,
                    "failed After gate admitted a field");
            }
            else
            {
                gate.SetResult(1);
                var result = (PublishedRecord)await work;
                Check(calls.Count == 3 && (int)result.Fields["first"] == 6 &&
                    (int)result.Fields["spare"] == 4,
                    "successful After gate did not demand both fields");
            }
        }
    }

    private static async Task HeldRootAndRecord()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left"), Read(3, "Right"),
            Use(4, "Record", Pair, 2, 3),
            Use(5, "host.Audit", "int") with { Effect = Effect.Ordered, Resource = "ledger" }], 4);
        Check(plan.Roots.SequenceEqual([4, 5]) && plan.Steps[1].Previous == null &&
            plan.Steps[2].Previous == null, "test accidentally ordered field reads after Audit");
        var audit = new HostBinding(new("host.Audit", [], "int", Effect.Ordered, "ledger"), "book");
        var linked = Link(plan, true, Binding("Left"), Binding("Right"), audit);
        foreach (bool strictReference in new[] { false, true })
        {
            var syncCalls = new List<string>();
            var sync = new EntryRunner(linked, (binding, _) => {
                syncCalls.Add(binding.Contract.Name);
                return binding.Contract.Name == "host.Left" ? 6 :
                    binding.Contract.Name == "host.Right" ? 4 : 0;
            });
            var reference = (PublishedRecord)(strictReference ? sync.RunChecked([1]) : sync.Run([1]));
            Check((int)reference.Fields["first"] == 6 && (int)reference.Fields["spare"] == 4 &&
                syncCalls.Count == 3 && syncCalls.Distinct(StringComparer.Ordinal).Count() == 3,
                "synchronous whole record skipped an independent completion root");
        }
        foreach (bool strict in new[] { false, true })
        foreach (bool reverse in new[] { false, true })
        foreach (bool auditFirst in new[] { false, true })
        {
            var left = Reply();
            var right = Reply();
            var receipt = Reply();
            var calls = new List<string>();
            var runner = new AsyncEntryRunner(linked, (binding, _, _) => {
                calls.Add(binding.Contract.Name);
                return binding.Contract.Name switch {
                    "host.Left" => left.Task, "host.Right" => right.Task, _ => receipt.Task
                };
            });
            var work = strict ? runner.RunCheckedAsync([1]) : runner.RunAsync([1]);
            Check(calls.Count == 3 && calls.Distinct(StringComparer.Ordinal).Count() == 3 &&
                calls.Contains("host.Audit") && !work.IsCompleted,
                "independent Audit withheld whole-result fields");
            if (auditFirst) receipt.SetResult(0);
            if (reverse) right.SetResult(4); else left.SetResult(6);
            Check(!work.IsCompleted, "record or effect root published before drain");
            if (reverse) left.SetResult(6); else right.SetResult(4);
            if (!auditFirst) receipt.SetResult(0);
            var result = (PublishedRecord)await work;
            Check((int)result.Fields["first"] == 6 && (int)result.Fields["spare"] == 4,
                "root order changed returned record");
        }

        // The first field belongs to the first root; completion order of an
        // independent effect cannot choose a different primary failure.
        foreach (bool strict in new[] { false, true })
        foreach (bool auditFirst in new[] { false, true })
        {
            var firstError = new IOException("left");
            var auditError = new IOException("audit");
            var leftFault = Reply();
            var rightOk = Reply();
            var auditFault = Reply();
            var failedRunner = new AsyncEntryRunner(linked, (binding, _, _) => binding.Contract.Name switch {
                "host.Left" => leftFault.Task, "host.Right" => rightOk.Task, _ => auditFault.Task
            });
            var failed = strict ? failedRunner.RunCheckedAsync([1]) : failedRunner.RunAsync([1]);
            if (auditFirst) auditFault.SetException(auditError);
            leftFault.SetException(firstError);
            rightOk.SetResult(4);
            if (!auditFirst) auditFault.SetException(auditError);
            Check(ReferenceEquals(await Failure<IOException>(failed), firstError),
                "effect completion chose the primary failure over the result field");
        }

        foreach (bool strict in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            var pendingLeft = Reply();
            var pendingRight = Reply();
            var pendingAudit = Reply();
            var canceledRunner = new AsyncEntryRunner(linked, (binding, _, _) => binding.Contract.Name switch {
                "host.Left" => pendingLeft.Task, "host.Right" => pendingRight.Task, _ => pendingAudit.Task
            });
            var canceled = strict ? canceledRunner.RunCheckedAsync([1], stop.Token) :
                canceledRunner.RunAsync([1], stop.Token);
            stop.Cancel();
            Check(!canceled.IsCompleted, "cancellation abandoned admitted record or effect work");
            pendingRight.SetResult(4);
            pendingAudit.SetResult(0);
            Check(!canceled.IsCompleted, "cancellation released a held record field");
            pendingLeft.SetResult(6);
            var canceledError = await Failure<OperationCanceledException>(canceled);
            Check(canceled.IsCanceled && canceledError.CancellationToken == stop.Token,
                "record/effect cancellation did not drain before external stop");
        }
    }
}
