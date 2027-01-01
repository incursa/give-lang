// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Threading.Channels;
using Monad.Computation;
using Monad.MapExecution;

// Source-free held-provider gates for dynamic visits. No scheduler policy is
// inferred from wall-clock timing; admission is synchronized by channels.
internal static class AsyncVisitChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Int(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Read(int id, string name, params int[] inputs) =>
        Op(id, "host." + name, "int", inputs) with { Effect = Effect.Read };
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("Async visit: " + reason);
    }
    private static TaskCompletionSource<object> Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static LinkedEntry Link(Plan main, NamedPlan step, params HostBinding[] bindings) =>
        new EntryRegistry([new("App.Main", main), step]).Link(["App.Main"], [.. bindings])["App.Main"];
    private static HostBinding Rate() => new(new("host.Rate", ["int"], "int", Effect.Read));
    private static async Task<T> Failure<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T error) { return error; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
    private static async Task<int> Next(ChannelReader<int> reader) =>
        await reader.ReadAsync().AsTask().WaitAsync(Limit);

    private static (Plan Main, NamedPlan Step) Counted(bool stopAtOne = false)
    {
        // A read is demanded only for the selected visit. At index one the
        // optional early stop selects the old state and skips the read.
        var step = Plan.Create([Arg(1), Arg(2), Int(3, stopAtOne ? 1 : -1),
            Op(4, "Same", "bool", 2, 3), Op(5, "Flag", "int", 4),
            Read(6, "Rate", 2), Op(7, "Add", "int", 1, 6),
            new Activity(8, Form.Select, "Select", "int", [5, 1, 7], [], []),
            Op(9, "IterationResult", "iteration.int", 4, 8)], 9);
        var main = Plan.Create([Arg(1), Int(2, 0),
            Op(3, "Iterate.App.Step", "int", 1, 2) with { Effect = Effect.Read }], 3);
        return (main, new("App.Step", step));
    }

    internal static async Task Run()
    {
        await HeldCounted().WaitAsync(Limit);
        await EarlyStop().WaitAsync(Limit);
        await FailureAndLimits().WaitAsync(Limit);
        await HeldFoldSource().WaitAsync(Limit);
        await NestedPureHelpers().WaitAsync(Limit);
        await RepeatedStepSlots().WaitAsync(Limit);
    }

    private static async Task HeldCounted()
    {
        var (main, step) = Counted();
        var linked = Link(main, step, Rate());
        foreach (bool checkedMode in new[] { false, true })
        {
            var syncEvents = new List<IterationEvent>();
            var sync = new EntryRunner(linked, (_, args) => (int)args[0] + 1);
            int reference = (int)(checkedMode ? sync.RunChecked([3], default, new(3, syncEvents.Add)) :
                sync.Run([3], default, new(3, syncEvents.Add)));
            Check(reference == 6 && syncEvents.Select(e => e.Phase).SequenceEqual([
                IterationPhase.Open, IterationPhase.Visit, IterationPhase.Visit,
                IterationPhase.Visit, IterationPhase.Close]), "sync visit reference");
            var gates = new List<TaskCompletionSource<object>>();
            var calls = Channel.CreateUnbounded<int>();
            var runner = new AsyncEntryRunner(linked, (_, args, _) => {
                var gate = Gate();
                gates.Add(gate);
                calls.Writer.TryWrite((int)args[0]);
                return gate.Task;
            });
            // A warm call must allocate its own visits and read occurrences.
            for (int invocation = 0; invocation < 2; invocation++)
            {
                gates.Clear();
                var events = new List<IterationEvent>();
                var log = new AsyncEntryLog();
                var options = new IterationOptions(3, events.Add);
                var work = checkedMode ? runner.RunCheckedAsync([3], iterations: options, log: log) :
                    runner.RunAsync([3], iterations: options, log: log);
                for (int i = 0; i < 3; i++)
                {
                    Check(await Next(calls.Reader) == i && gates.Count == i + 1 && !work.IsCompleted,
                        "read admission crossed a visit boundary");
                    gates[i].SetResult(i + 1);
                }
                Check((int)await work.WaitAsync(Limit) == reference &&
                    events.SequenceEqual(syncEvents), "async visit result or observer order");
                var admitted = log.Read().Events.Where(e => e.Phase == "admitted").ToArray();
                Check(admitted.Select(e => e.Occurrence).SequenceEqual([1, 2, 3]) &&
                    admitted.All(e => e.Provider == "host.Rate" && e.Slot == 6),
                    "reused visit slots lost occurrence identity");
            }
        }
    }

    private static async Task EarlyStop()
    {
        var (main, step) = Counted(stopAtOne: true);
        var linked = Link(main, step, Rate());
        foreach (bool checkedMode in new[] { false, true })
        {
            var sync = new EntryRunner(linked, (_, args) => (int)args[0] + 1);
            Check((int)(checkedMode ? sync.RunChecked([4]) : sync.Run([4])) == 1,
                "sync stop reference");
            int calls = 0;
            var events = new List<IterationEvent>();
            var runner = new AsyncEntryRunner(linked, (_, args, _) => {
                calls++;
                Check((int)args[0] == 0, "read admitted for skipped iteration");
                return Task.FromResult((object)1);
            });
            var work = checkedMode ? runner.RunCheckedAsync([4], iterations: new(2, events.Add)) :
                runner.RunAsync([4], iterations: new(2, events.Add));
            Check((int)await work.WaitAsync(Limit) == 1 && calls == 1 &&
                events.Count == 4 && events[^1] is { Phase: IterationPhase.Close, Visits: 2 },
                "stopped visit forced a provider or suffix");
        }
    }

    private static async Task FailureAndLimits()
    {
        var (main, step) = Counted();
        var linked = Link(main, step, Rate());
        foreach (bool checkedMode in new[] { false, true })
        {
            var calls = Channel.CreateUnbounded<int>();
            var gates = new List<TaskCompletionSource<object>>();
            var runner = new AsyncEntryRunner(linked, (_, args, _) => {
                var gate = Gate(); gates.Add(gate);
                calls.Writer.TryWrite((int)args[0]);
                return gate.Task;
            });
            var events = new List<IterationEvent>();
            var work = checkedMode ? runner.RunCheckedAsync([3], iterations: new(3, events.Add)) :
                runner.RunAsync([3], iterations: new(3, events.Add));
            Check(await Next(calls.Reader) == 0, "first failure read");
            gates[0].SetResult(1);
            Check(await Next(calls.Reader) == 1, "second failure read");
            var error = new IOException("visit one");
            gates[1].SetException(error);
            Check(ReferenceEquals(await Failure<IOException>(work.WaitAsync(Limit)), error) &&
                gates.Count == 2 && events[^1] is { Phase: IterationPhase.Close, Visits: 2 },
                "failed visit admitted a suffix or lost fault identity");

            int visits = 0;
            var limitRunner = new AsyncEntryRunner(linked, (_, args, _) => {
                visits++; return Task.FromResult((object)((int)args[0] + 1));
            });
            var quota = checkedMode ? limitRunner.RunCheckedAsync([3], iterations: new(2)) :
                limitRunner.RunAsync([3], iterations: new(2));
            Check((await Failure<IterationLimitException>(quota.WaitAsync(Limit))).Limit == 2 &&
                visits == 2, "iteration quota admitted a forbidden read");

            int callCount = 0;
            var callRunner = new AsyncEntryRunner(linked, (_, args, _) => {
                callCount++; return Task.FromResult((object)((int)args[0] + 1));
            }, callLimit: 2);
            var limited = checkedMode ? callRunner.RunCheckedAsync([3]) : callRunner.RunAsync([3]);
            Check((await Failure<EntryCallLimitException>(limited.WaitAsync(Limit))) != null &&
                callCount == 2, "call quota admitted a forbidden read");

            using var stop = new CancellationTokenSource();
            var held = Gate();
            int canceledCalls = 0;
            var cancelRunner = new AsyncEntryRunner(linked, (_, _, _) => {
                canceledCalls++; return held.Task;
            });
            var canceledEvents = new List<IterationEvent>();
            var canceled = checkedMode ? cancelRunner.RunCheckedAsync([3], stop.Token,
                new IterationOptions(observe: canceledEvents.Add)) :
                cancelRunner.RunAsync([3], stop.Token, new IterationOptions(observe: canceledEvents.Add));
            Check(canceledCalls == 1 && !canceled.IsCompleted, "cancellation setup");
            stop.Cancel();
            Check(!canceled.IsCompleted, "cancellation abandoned a held read");
            held.SetResult(1);
            var canceledError = await Failure<OperationCanceledException>(canceled.WaitAsync(Limit));
            Check(canceled.IsCanceled && canceledError.CancellationToken == stop.Token &&
                canceledCalls == 1 && canceledEvents[^1].Phase == IterationPhase.Close,
                "cancellation failed to drain visit and close cursor");
        }
    }

    private static async Task HeldFoldSource()
    {
        // Fold steps are deliberately pure. A held provider can feed the
        // source count, after which the historical bounded fold runs wholly.
        var step = Plan.Create([Arg(1), Arg(2), Int(3, 1),
            Op(4, "Add", "int", 2, 3), Op(5, "Add", "int", 1, 4)], 5);
        var main = Plan.Create([Arg(1), Read(2, "Count", 1), Int(3, 0),
            Op(4, "Fold.App.FoldStep", "int", 2, 3)], 4);
        var linked = Link(main, new("App.FoldStep", step),
            new HostBinding(new("host.Count", ["int"], "int", Effect.Read)));
        var invalidStep = Plan.Create([Arg(1), Arg(2), Read(3, "Rate", 2),
            Op(4, "Add", "int", 1, 3)], 4);
        try
        {
            _ = Link(main, new("App.FoldStep", invalidStep),
                new HostBinding(new("host.Count", ["int"], "int", Effect.Read)), Rate());
            throw new InvalidDataException("Fold accepted a host read in its private step.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("Invalid operation", StringComparison.Ordinal)) { }
        foreach (bool checkedMode in new[] { false, true })
        {
            var sync = new EntryRunner(linked, (_, _) => 3);
            Check((int)(checkedMode ? sync.RunChecked([0]) : sync.Run([0])) == 6,
                "sync fold reference");
            var gate = Gate();
            var runner = new AsyncEntryRunner(linked, (_, _, _) => gate.Task);
            var work = checkedMode ? runner.RunCheckedAsync([0]) : runner.RunAsync([0]);
            Check(!work.IsCompleted, "fold did not await its source read");
            gate.SetResult(3);
            Check((int)await work.WaitAsync(Limit) == 6, "held fold source result");
        }
    }

    private static async Task NestedPureHelpers()
    {
        // Ordinary nested helpers are pure. A single held read in each visit
        // feeds two aliases through two call levels and must run only once.
        var identity = Plan.Create([Arg(1)], 1);
        var twice = Plan.Create([Arg(1), Op(2, "call.App.Identity", "int", 1),
            Op(3, "Add", "int", 2, 2)], 3);
        var step = Plan.Create([Arg(1), Arg(2), Int(3, -1),
            Op(4, "Same", "bool", 2, 3), Read(5, "Rate", 2),
            Op(6, "call.App.Twice", "int", 5), Op(7, "Add", "int", 1, 6),
            Op(8, "IterationResult", "iteration.int", 4, 7)], 8);
        var main = Plan.Create([Arg(1), Int(2, 0),
            Op(3, "Iterate.App.Step", "int", 1, 2) with { Effect = Effect.Read }], 3);
        var linked = new EntryRegistry([new("App.Main", main), new("App.Step", step),
            new("App.Twice", twice), new("App.Identity", identity)])
            .Link(["App.Main"], [Rate()])["App.Main"];
        foreach (bool checkedMode in new[] { false, true })
        {
            var sync = new EntryRunner(linked, (_, args) => (int)args[0] + 1);
            Check((int)(checkedMode ? sync.RunChecked([3]) : sync.Run([3])) == 12,
                "nested helper synchronous reference");
            var admitted = Channel.CreateUnbounded<int>();
            var gates = new List<TaskCompletionSource<object>>();
            var runner = new AsyncEntryRunner(linked, (_, args, _) => {
                var gate = Gate(); gates.Add(gate);
                admitted.Writer.TryWrite((int)args[0]);
                return gate.Task;
            });
            var work = checkedMode ? runner.RunCheckedAsync([3]) : runner.RunAsync([3]);
            for (int i = 0; i < 3; i++)
            {
                Check(await Next(admitted.Reader) == i && gates.Count == i + 1,
                    "nested helper repeated a read or reused a prior visit");
                gates[i].SetResult(i + 1);
            }
            Check((int)await work.WaitAsync(Limit) == 12 && gates.Count == 3,
                "nested helper aliased result");
        }
    }

    private static async Task RepeatedStepSlots()
    {
        // Two independent loop occurrences share one step definition, but
        // their visit cells and captures must never share request state.
        var step = Plan.Create([Arg(1), Arg(2), Arg(3), Int(4, -1),
            Op(5, "Same", "bool", 2, 4), Read(6, "Rate", 2, 3),
            Op(7, "Add", "int", 1, 6), Op(8, "IterationResult", "iteration.int", 5, 7)], 8);
        var main = Plan.Create([Arg(1), Int(2, 0), Int(3, 1), Int(4, 2),
            Op(5, "Iterate.App.Step", "int", 1, 2, 3) with { Effect = Effect.Read },
            Op(6, "Iterate.App.Step", "int", 1, 2, 4) with { Effect = Effect.Read },
            Op(7, "Add", "int", 5, 6)], 7);
        var binding = new HostBinding(new("host.Rate", ["int", "int"], "int", Effect.Read));
        var linked = Link(main, new("App.Step", step), binding);
        foreach (bool checkedMode in new[] { false, true })
        {
            var sync = new EntryRunner(linked, (_, args) => (int)args[1] * 10 + (int)args[0]);
            Check((int)(checkedMode ? sync.RunChecked([2]) : sync.Run([2])) == 62,
                "two-loop synchronous reference");
            var admitted = Channel.CreateUnbounded<(int Label, int Index)>();
            var gates = new ConcurrentDictionary<(int Label, int Index), TaskCompletionSource<object>>();
            var log = new AsyncEntryLog();
            var runner = new AsyncEntryRunner(linked, (_, args, _) => {
                var key = ((int)args[1], (int)args[0]);
                var gate = Gate();
                Check(gates.TryAdd(key, gate), "repeated logical visit");
                admitted.Writer.TryWrite(key);
                return gate.Task;
            });
            var work = checkedMode ? runner.RunCheckedAsync([2], log: log) : runner.RunAsync([2], log: log);
            var first = await admitted.Reader.ReadAsync().AsTask().WaitAsync(Limit);
            var second = await admitted.Reader.ReadAsync().AsTask().WaitAsync(Limit);
            Check(first.Index == 0 && second.Index == 0 && first.Label != second.Label,
                "independent loop occurrences were serialized or confused");
            // Complete second loop first, then its second visit, while the
            // first loop remains held. This is a logical gate, not a timer.
            gates[second].SetResult(second.Label * 10);
            var advanced = await admitted.Reader.ReadAsync().AsTask().WaitAsync(Limit);
            Check(advanced == (second.Label, 1), "second loop lost its captured label");
            gates[advanced].SetResult(second.Label * 10 + 1);
            Check(!work.IsCompleted, "one loop published the other loop's result");
            gates[first].SetResult(first.Label * 10);
            var final = await admitted.Reader.ReadAsync().AsTask().WaitAsync(Limit);
            Check(final == (first.Label, 1), "first loop lost its captured label");
            gates[final].SetResult(first.Label * 10 + 1);
            Check((int)await work.WaitAsync(Limit) == 62 && gates.Count == 4,
                "shared step slots corrupted result");
            var ids = log.Read().Events.Where(e => e.Phase == "admitted").Select(e => e.Occurrence).ToArray();
            Check(ids.SequenceEqual([1, 2, 3, 4]), "visit occurrences were merged in log");
        }
    }
}
