// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Computation;
using Monad.MapExecution;

// Direct checked plans keep these gates independent of source lowering and
// the later application host. Every delayed callback is released by this test.
internal static class AsyncDemandChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Number(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Apply(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);
    private static Activity Read(int id, string name, params int[] inputs) =>
        Apply(id, "host." + name, inputs) with { Effect = Effect.Read };
    private static Activity Ordered(int id, string name, params int[] inputs) =>
        Apply(id, "host." + name, inputs) with { Effect = Effect.Ordered, Resource = "ledger" };
    private static HostBinding Binding(string name, Effect effect = Effect.Read, bool input = true) =>
        new(new("host." + name, input ? ["int"] : [], "int", effect,
            effect == Effect.Ordered ? "ledger" : null), effect == Effect.Ordered ? "book" : null);
    private static TaskCompletionSource<object> Reply() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException("Async demand: " + reason);
    }
    private static LinkedEntry Link(Plan plan, HostBinding[] bindings, params NamedPlan[] helpers) =>
        new EntryRegistry([new("App.Main", plan), .. helpers])
            .Link(["App.Main"], [.. bindings])["App.Main"];
    private static async Task<T> Failure<T>(Task work) where T : Exception
    {
        try { await work; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    internal static async Task Run()
    {
        await Independent(false).WaitAsync(Limit);
        await Independent(true).WaitAsync(Limit);
        await LazyAliases().WaitAsync(Limit);
        await GuardsAndRoots().WaitAsync(Limit);
        await OrderedCompletion().WaitAsync(Limit);
        await FailureAndCancellation().WaitAsync(Limit);
        await BoundsAndBindings().WaitAsync(Limit);
        foreach (bool check in new[] { false, true }) await Observation(check).WaitAsync(Limit);
    }

    private static async Task Independent(bool checkedMode)
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "Add", 2, 3)], 4);
        var linked = Link(plan, [Binding("Left"), Binding("Right")]);
        foreach (bool reverse in new[] { false, true })
        {
            var left = Reply();
            var right = Reply();
            var admissions = new ConcurrentQueue<string>();
            var runner = new AsyncEntryRunner(linked, (binding, values, token) =>
            {
                Check((int)values[0] == 5 && token.CanBeCanceled && !token.IsCancellationRequested,
                    "host argument or linked token");
                admissions.Enqueue(binding.Contract.Name);
                return binding.Contract.Name == "host.Left" ? left.Task : right.Task;
            });
            var work = checkedMode ? runner.RunCheckedAsync([5]) : runner.RunAsync([5]);
            Check(admissions.SequenceEqual(["host.Left", "host.Right"]) && !work.IsCompleted,
                $"independent reads were not admitted synchronously in operand order: {string.Join(',', admissions)}; {work.Status}");
            if (reverse) right.SetResult(4); else left.SetResult(6);
            Check(!work.IsCompleted, "published before both reads settled");
            if (reverse) left.SetResult(6); else right.SetResult(4);
            Check(await work is 10 && admissions.Count == 2, "reverse release changed value or repeated a read");
        }
    }

    private static async Task LazyAliases()
    {
        var first = new NamedPlan("Math.First", Plan.Create([Arg(1), Arg(2)], 1));
        var chooseFirst = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "call.Math.First", 2, 3)], 4);
        int leftCalls = 0, rightCalls = 0;
        var lazy = new AsyncEntryRunner(Link(chooseFirst, [Binding("Left"), Binding("Right")], first),
            (binding, _, _) => {
                if (binding.Contract.Name == "host.Left") leftCalls++;
                else rightCalls++;
                return Task.FromResult((object)7);
            });
        Check(await lazy.RunAsync([1]) is 7 && leftCalls == 1 && rightCalls == 0,
            "lazy call forced an unused aliased argument");

        var pair = new NamedPlan("Math.Pair", Plan.Create([Arg(1), Arg(2), Apply(3, "Add", 1, 2)], 3));
        var main = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "call.Math.Pair", 2, 3), Apply(5, "Add", 4, 2)], 5);
        var heldLeft = Reply();
        var heldRight = Reply();
        leftCalls = rightCalls = 0;
        var shared = new AsyncEntryRunner(Link(main, [Binding("Left"), Binding("Right")], pair),
            (binding, _, _) => {
                if (binding.Contract.Name == "host.Left") { leftCalls++; return heldLeft.Task; }
                rightCalls++; return heldRight.Task;
            });
        var pending = shared.RunCheckedAsync([1]);
        Check(leftCalls == 1 && rightCalls == 1 && !pending.IsCompleted,
            "helper boundary withheld a read or repeated a shared occurrence");
        heldRight.SetResult(4);
        heldLeft.SetResult(6);
        Check(await pending is 16 && leftCalls == 1 && rightCalls == 1,
            "helper result or shared reference changed");
    }

    private static async Task GuardsAndRoots()
    {
        var branch = Plan.Create([Arg(1), Read(2, "Left") with { Guards = [1] },
            Read(3, "Right") with { Guards = [-1] },
            new Activity(4, Form.Select, "Select", "int", [1, 2, 3], [], [])], 4);
        foreach (int flag in new[] { 0, 1 })
        {
            var calls = new List<string>();
            var runner = new AsyncEntryRunner(Link(branch, [Binding("Left", input: false),
                Binding("Right", input: false)]), (binding, _, _) => {
                    calls.Add(binding.Contract.Name);
                    return Task.FromResult((object)(binding.Contract.Name == "host.Left" ? 6 : 4));
                });
            Check(await runner.RunAsync([flag]) is int value && value == (flag == 0 ? 4 : 6) &&
                calls.SequenceEqual([flag == 0 ? "host.Right" : "host.Left"]),
                "unselected guard admitted a read");
        }

        var rooted = Plan.Create([Arg(1), Number(2, 7), Ordered(3, "Audit") with { Guards = [1] }], 2);
        Check(rooted.Roots.Contains(3), "test has no independent completion root");
        var audit = Binding("Audit", Effect.Ordered, input: false);
        int entered = 0;
        var gate = Reply();
        var rootRunner = new AsyncEntryRunner(Link(rooted, [audit]), (_, _, _) => {
            entered++; return gate.Task;
        });
        Check(await rootRunner.RunAsync([0]) is 7 && entered == 0,
            "unselected completion root performed an effect");
        var pendingRoot = rootRunner.RunAsync([1]);
        Check(entered == 1 && !pendingRoot.IsCompleted,
            "selected completion root did not delay publication");
        gate.SetResult(0);
        Check(await pendingRoot is 7, "completion root changed result");
    }

    private static async Task OrderedCompletion()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "Add", 2, 3), Ordered(5, "Publish", 4)], 5);
        var left = Reply();
        var right = Reply();
        var publish = Reply();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int publishes = 0;
        var runner = new AsyncEntryRunner(Link(plan, [Binding("Left"), Binding("Right"),
            Binding("Publish", Effect.Ordered)]), (binding, _, _) => binding.Contract.Name switch {
                "host.Left" => left.Task,
                "host.Right" => right.Task,
                _ => Publish()
            });
        Task<object> Publish() { publishes++; published.SetResult(); return publish.Task; }
        var work = runner.RunAsync([1]);
        Check(!work.IsCompleted && publishes == 0, "publication started before read settlement");
        right.SetResult(4);
        Check(!work.IsCompleted && publishes == 0, "publication started with one read pending");
        left.SetResult(6);
        await published.Task.WaitAsync(Limit);
        Check(!work.IsCompleted && publishes == 1, "ordered host returned before cleanup");
        publish.SetResult(10);
        Check(await work is 10, "ordered result changed");

        var gated = Plan.Create([Arg(1), Read(2, "Left", 1), Number(3, 11),
            Ordered(4, "Publish", 3) with { After = [2] }], 4);
        var predecessor = Reply();
        publishes = 0;
        var after = new AsyncEntryRunner(Link(gated, [Binding("Left"), Binding("Publish", Effect.Ordered)]),
            (binding, _, _) => binding.Contract.Name == "host.Left" ? predecessor.Task :
                Task.FromResult((object)Interlocked.Increment(ref publishes)));
        var delayed = after.RunAsync([1]);
        Check(publishes == 0 && !delayed.IsCompleted, "After success gate was bypassed");
        predecessor.SetException(new IOException("validation"));
        await Failure<IOException>(delayed);
        Check(publishes == 0, "failed predecessor admitted an ordered effect");
    }

    private static async Task FailureAndCancellation()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "Add", 2, 3)], 4);
        var linked = Link(plan, [Binding("Left"), Binding("Right")]);
        foreach (bool reverse in new[] { false, true })
        {
            var left = Reply();
            var right = Reply();
            var first = new IOException("left");
            var second = new IOException("right");
            var runner = new AsyncEntryRunner(linked, (binding, _, _) =>
                binding.Contract.Name == "host.Left" ? left.Task : right.Task);
            var work = runner.RunAsync([1]);
            if (reverse) right.SetException(second); else left.SetException(first);
            Check(!work.IsCompleted, "first failure escaped before admitted sibling drained");
            if (reverse) left.SetException(first); else right.SetException(second);
            Check(ReferenceEquals(await Failure<IOException>(work), first),
                "competing faults followed completion rather than operand order");
        }

        using var stop = new CancellationTokenSource();
        var pendingLeft = Reply();
        var pendingRight = Reply();
        CancellationToken providerToken = default;
        var canceledRunner = new AsyncEntryRunner(linked, (binding, _, token) => {
            providerToken = token;
            return binding.Contract.Name == "host.Left" ? pendingLeft.Task : pendingRight.Task;
        });
        var canceled = canceledRunner.RunAsync([1], stop.Token);
        Check(providerToken.CanBeCanceled && !canceled.IsCompleted, "provider lacked linked cancellation");
        stop.Cancel();
        Check(providerToken.IsCancellationRequested && !canceled.IsCompleted,
            "cancellation returned before admitted providers settled");
        pendingRight.SetException(new IOException("late cleanup"));
        Check(!canceled.IsCompleted, "late fault released an unfinished provider");
        pendingLeft.SetResult(6);
        var error = await Failure<OperationCanceledException>(canceled);
        Check(canceled.IsCanceled && error.CancellationToken == stop.Token,
            "late provider fault displaced final external cancellation");

        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        var unexpected = new AsyncEntryRunner(Link(Plan.Create([Arg(1), Read(2, "Left", 1)], 2),
            [Binding("Left")]), (_, _, _) => Task.FromCanceled<object>(foreign.Token));
        Check(await Failure<InvalidDataException>(unexpected.RunAsync([1])) is not null,
            "unrequested provider cancellation escaped");
    }

    // Reading and waiting never run a provider. Two observers of the same
    // prefix can withdraw independently, including at the last available slot.
    private static async Task Observation(bool check)
    {
        var plan = Plan.Create([Arg(1), Read(2, "Lookup", 1)], 2);
        var entry = Link(plan, [Binding("Lookup")]);
        Reject<ArgumentOutOfRangeException>(() => new AsyncEntryLog(0));
        Reject<ArgumentOutOfRangeException>(() => new AsyncEntryLog(4097));
        foreach (int capacity in new[] { 1, 3, 4, 5, 4096 })
        {
            var log = new AsyncEntryLog(capacity);
            var answer = Reply();
            int calls = 0;
            var runner = new AsyncEntryRunner(entry, (_, _, _) => {
                Interlocked.Increment(ref calls);
                return answer.Task;
            });
            var before = log.Read();
            Reject<ArgumentOutOfRangeException>(() => log.WaitForChangeAsync(-1));
            Reject<ArgumentOutOfRangeException>(() => log.WaitForChangeAsync(1));
            using var observer = new CancellationTokenSource();
            var first = log.WaitForChangeAsync(0);
            var second = log.WaitForChangeAsync(0, observer.Token);
            Check(!first.IsCompleted && !second.IsCompleted && calls == 0, "observers began an invocation");
            observer.Cancel();
            var withdrawn = await Failure<OperationCanceledException>(second);
            Check(withdrawn.CancellationToken == observer.Token && !first.IsCompleted, "observer cancellation leaked");

            var work = check ? runner.RunCheckedAsync([4], log: log) : runner.RunAsync([4], log: log);
            await first;
            var held = log.Read();
            string[] phases = ["admitted", "started", "pending", "settled", "completed"];
            Check(calls == 1 && !work.IsCompleted && !held.Finished && held.Truncated == (capacity < 3) &&
                held.Events.Select(e => e.Phase).SequenceEqual(phases.Take(Math.Min(capacity, 3))) &&
                held.Events.All(e => e is { Provider: "host.Lookup", Slot: 2, Occurrence: 1 }),
                "held prefix");
            Check(log.WaitForChangeAsync(0).IsCompletedSuccessfully, "missed advance");
            var waiting = log.WaitForChangeAsync(held.Events.Count);
            Check(waiting.IsCompletedSuccessfully == held.Truncated, "truncation wakeup");
            await Failure<InvalidOperationException>(runner.RunAsync([4], log: log));
            Check(!log.Read().Finished && calls == 1, "recording reused while pending");
            answer.SetResult(13);
            await waiting;
            Check(await work is 13 && calls == 1, "recording changed result");
            var final = log.Read();
            Check(final.Finished && final.Truncated == (capacity < phases.Length) &&
                final.Events.Select(e => e.Phase).SequenceEqual(phases.Take(capacity)) &&
                log.WaitForChangeAsync(final.Events.Count).IsCompletedSuccessfully, "terminal wakeup");
            Check(!before.Finished && !before.Truncated && before.Events.Count == 0 && !held.Finished &&
                held.Events.Count == Math.Min(3, capacity), "published prefix changed");
            await Failure<InvalidOperationException>(runner.RunCheckedAsync([4], log: log));
            Check(log.Read().Events.SequenceEqual(final.Events) && calls == 1, "finished recording reused");
        }

        var unused = new AsyncEntryRunner(entry, (_, _, _) => throw new InvalidDataException("unexpected provider"));
        var invalid = new AsyncEntryLog();
        var changed = invalid.WaitForChangeAsync(0);
        await Failure<InvalidDataException>(check ? unused.RunCheckedAsync([], log: invalid) :
            unused.RunAsync([], log: invalid));
        await changed;
        Check(invalid.Read() is { Finished: true, Events: [{ Phase: "failed", Occurrence: 0 }] },
            "invalid input did not close the recording");
        var canceled = new AsyncEntryLog();
        var stop = new CancellationToken(canceled: true);
        await Failure<OperationCanceledException>(check ? unused.RunCheckedAsync([3], stop, log: canceled) :
            unused.RunAsync([3], stop, log: canceled));
        Check(canceled.Read() is { Finished: true, Events: [{ Phase: "cancel-requested" }, { Phase: "canceled" }] },
            "pre-canceled recording did not terminate");
    }

    private static async Task BoundsAndBindings()
    {
        var plan = Plan.Create([Arg(1), Read(2, "Left", 1), Read(3, "Right", 1),
            Apply(4, "Add", 2, 3)], 4);
        Reject<InvalidDataException>(() => Link(plan, [Binding("Left")]));
        var linked = Link(plan, [Binding("Left"), Binding("Right")]);
        Reject<InvalidDataException>(() => new AsyncEntryRunner(linked with {
            Bindings = linked.Bindings.Remove("host.Right")
        }, (_, _, _) => Task.FromResult((object)0)));
        Reject<ArgumentOutOfRangeException>(() => new AsyncEntryRunner(linked,
            (_, _, _) => Task.FromResult((object)0), maxPending: 0));

        var first = Reply();
        var second = Reply();
        var rightEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int leftCalls = 0, rightCalls = 0;
        var bounded = new AsyncEntryRunner(linked, (binding, _, _) => {
            if (binding.Contract.Name == "host.Left") { leftCalls++; return first.Task; }
            Interlocked.Increment(ref rightCalls); rightEntered.SetResult(); return second.Task;
        }, maxPending: 1);
        var serialAdmission = bounded.RunAsync([1]);
        Check(leftCalls == 1 && Volatile.Read(ref rightCalls) == 0 && !serialAdmission.IsCompleted,
            "maxPending admitted a second held read");
        first.SetResult(6);
        await rightEntered.Task.WaitAsync(Limit);
        Check(Volatile.Read(ref rightCalls) == 1 && !serialAdmission.IsCompleted,
            "pending credit was not released");
        second.SetResult(4);
        Check(await serialAdmission is 10, "bounded admission changed result");

        var held = Reply();
        var limited = new AsyncEntryRunner(linked, (binding, _, _) =>
            binding.Contract.Name == "host.Left" ? held.Task : Task.FromResult((object)4),
            callLimit: 1);
        var quota = limited.RunAsync([1]);
        Check(!quota.IsCompleted, "call quota bypassed admitted provider drain");
        held.SetResult(6);
        await Failure<EntryCallLimitException>(quota);

        var badValue = new AsyncEntryRunner(Link(Plan.Create([Arg(1), Read(2, "Left", 1)], 2),
            [Binding("Left")]), (_, _, _) => Task.FromResult((object)"wrong"));
        await Failure<InvalidDataException>(badValue.RunAsync([1]));
    }
}
