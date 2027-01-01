// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Library;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace SequenceTraceChecks;

internal static partial class Program
{
    private delegate Task<int> Guarded(int input, Provider gate, Provider write, CancellationToken token);
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static Type GuardPrograms()
    {
        static DataNode Node(int id, string op, ImmutableArray<int> inputs, params int[] guards) =>
            new(id, op, TextKind.Int, inputs, default) { Guards = [.. guards] };
        static DataNode Write(int id, int input, params int[] guards) =>
            Node(id, "ClrCall", [input], guards) with { Resource = "Write" };
        static LibraryFunction Export(string name, int result, params DataNode[] body) =>
            new(name, ["n"], [TextKind.Int], TextKind.Int,
                new([Node(1, "Parameter", []) with { Literal = 0 },
                    Node(2, "ClrCall", [1]) with { Resource = "Gate" }, .. body], result))
            {
                ClrImports = [new("Gate", TextKind.Int, TextKind.Int, ClrEffect.Read),
                    new("Write", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "ledger" }]
            };

        var bytes = Cil.Emit("Guards", "Checks.Service", [
            // The leading literal belongs to the other arm of a negative guard.
            Export("Reverse", 6, Node(3, "Const", [], 2) with { Literal = 71 },
                Write(4, 1, -2), Write(5, 4, -2), Node(6, "Select", [2, 3, 5])),
            // The gate itself is data after a provider suspends.
            Export("Witness", 5, Write(3, 1, 2), Node(4, "Add", [3, 2], 2), Node(5, "Select", [2, 4, 1])),
            // An intervening operation must end the run, even under the same Select condition.
            Export("Gap", 6, Write(3, 1, 2), Node(4, "Copy", [1]),
                Node(5, "Select", [2, 3, 4]), Node(6, "Add", [4, 5])),
            // The adjacent Select uses a different cell. The write is an independent completion root.
            Export("Other", 4, Write(3, 1, 2), Node(4, "Select", [1, 2, 1])),
            // Slot 3 supplies either a provider input or the skipped value.
            // Slot 5, in contrast, must survive a subsequent suspension.
            Export("Across", 7, Node(3, "Add", [1, 2]), Write(4, 3, 2), Node(5, "Select", [2, 4, 3]),
                Write(6, 5), Node(7, "Add", [5, 6])),
            // The inner guard is unavailable until the outer one passes.
            Export("Nested", 1, Write(3, 1, 2), Write(4, 3, 2, 3), Write(5, 4, 2, 3),
                Write(6, 1, 2, -3), Write(7, 1, -2))
        ]);
        return Assembly.Load(bytes).GetType("Checks.Service", true)!;
    }

    private static Type Frame(Type api, string name) =>
        api.GetNestedType($"<{name}>Sequence", BindingFlags.NonPublic) ??
            throw new InvalidDataException($"Expected sequence for {name}");

    private static void Structure(Type api, string name, int tests, params string[] saved)
    {
        var frame = Frame(api, name);
        Require(frame.GetFields(PrivateInstance).Select(f => f.Name).Where(n => n.StartsWith("Value",
            StringComparison.Ordinal)).Order().SequenceEqual(saved), $"{name} saved slots");
        foreach (string method in new[] { nameof(IAsyncSequence.Advance), nameof(IUntracedSequence.AdvanceUntraced) })
        {
            var code = Decode(frame.GetMethod(method)!).ToArray();
            int branches = code.Count(i => i.Code.FlowControl == FlowControl.Cond_Branch && i.Code != OpCodes.Switch);
            int providers = code.Count(i => i.Call?.Name == "get_IsCompletedSuccessfully");
            Require(branches == providers + tests, $"{name} guard or select count");
            Console.WriteLine($"{name}.{method} ops={code.Length} field reads={code.Count(i => i.Code == OpCodes.Ldfld)} " +
                $"tests={branches - providers} completion checks={providers}");
        }
    }

    // Drive a single boxed frame directly. A sequence of completed providers
    // must not touch Resume, and every new suspension must replace its target.
    private static async Task ResumeChecks(Type api, bool traced, int held)
    {
        var frame = Frame(api, "Directory");
        var state = Activator.CreateInstance(frame)!;
        var resume = frame.GetField("Resume", PrivateInstance)!;
        frame.GetField("Value1", PrivateInstance)!.SetValue(state, 10);
        int calls = 0, value = 0;
        var replies = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource<int>()).ToArray();
        for (int i = 0; i < 3; i++)
        {
            int index = i;
            Provider read = (n, _) =>
            {
                Require(calls++ == index && n == 10 + index, "provider replay or wrong resumed input");
                return (held & (1 << index)) == 0 ? Task.FromResult(n + 1) : replies[index].Task;
            };
            frame.GetField($"Provider{i}", PrivateInstance)!.SetValue(state, read);
        }
        bool Advance(out ValueTask<int> pending) => traced
            ? ((IAsyncSequence)state).Advance(default, ref value, out pending)
            : ((IUntracedSequence)state).AdvanceUntraced(default, ref value, out pending);
        int last = 0;
        for (int i = 0; i < 3; i++)
        {
            if ((held & (1 << i)) == 0) continue;
            last = i + 1;
            Require(Advance(out var pending) && !pending.IsCompleted && calls == last &&
                (int)resume.GetValue(state)! == last, "wrong suspension target");
            replies[i].SetResult(10 + last);
            value = await pending;
        }
        Require(!Advance(out _) && value == 13 && calls == 3 && (int)resume.GetValue(state)! == last,
            "completed reads wrote Resume or lost the result");
    }

    private enum FailurePath { Denied, Zero, LateFault }

    private static async Task FaultingArm(Chain quote, bool tracing, FailurePath mode)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var caller = new CancellationTokenSource();
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new IOException("lookup failed");
        int reads = 0, writes = 0;
        var work = quote(13, (_, _) => gate.Task, (_, _) => { reads++; admitted.SetResult(); return read.Task; },
            (_, _) => { writes++; return Task.FromResult(0); }, caller.Token);
        Require(!work.IsCompleted && reads == 0 && writes == 0, "eager guard");
        // Denial must suppress a would-be division by zero. Once admitted,
        // the read must settle even if the caller cancels.
        if (mode == FailurePath.Denied)
        {
            read.SetResult(0);
            gate.SetResult(0);
            Require(await work == -1 && reads == 0 && writes == 0, "denied division");
            if (trace != null) Require(trace.Snapshot() is [{ Slot: 2 }, { Slot: 2 }], "denied trace");
            return;
        }
        gate.SetResult(-1);
        Require(await Task.WhenAny(work, admitted.Task) == admitted.Task && !work.IsCompleted, "missing read");
        if (mode == FailurePath.Zero) read.SetResult(0);
        else
        {
            caller.Cancel();
            Require(!work.IsCompleted, "abandoned read");
            read.SetException(fault);
        }
        try { await work; throw new InvalidDataException("lost fault"); }
        catch (IOException error) when (mode == FailurePath.LateFault && ReferenceEquals(error, fault)) { }
        catch (InvalidDataException error) when (mode == FailurePath.Zero && error.Message == "division by zero") { }
        Require(reads == 1 && writes == 0, "wrong prefix after fault");
        if (trace != null)
            Require(trace.Snapshot() is [_, _, { Slot: 3, Phase: "start" }, { Slot: 3 } last] &&
                last.Phase == (mode == FailurePath.Zero ? "ok" : "failed"), "fault trace");
    }

    private static async Task GuardChecks(Type api)
    {
        Structure(api, "Quote", 1, "Value1");
        var guarded = GuardPrograms();
        Structure(guarded, "Reverse", 1, "Value1");
        Structure(guarded, "Witness", 1, "Value1", "Value2");
        Structure(guarded, "Gap", 2, "Value1", "Value2");
        Structure(guarded, "Other", 2, "Value1", "Value2");
        Structure(guarded, "Across", 1, "Value1", "Value5");
        Structure(guarded, "Nested", 6, "Value1", "Value2", "Value3");

        var quote = api.GetMethod("Quote")!.CreateDelegate<Chain>();
        foreach (bool tracing in new[] { false, true })
        {
            foreach (var mode in Enum.GetValues<FailurePath>()) await FaultingArm(quote, tracing, mode);
            for (int mask = 0; mask < 8; mask++) await ResumeChecks(api, tracing, mask);
            foreach (int gate in new[] { 0, -4 })
            {
                await Check("Reverse", gate == 0 ? 29 : 71, gate == 0 ? [9, 19] : []);
                await Check("Witness", gate == 0 ? 9 : 15, gate == 0 ? [] : [9]);
                await Check("Gap", gate == 0 ? 18 : 28, gate == 0 ? [] : [9]);
                await Check("Other", gate, gate == 0 ? [] : [9]);
                await Check("Across", gate == 0 ? 28 : 40, gate == 0 ? [9] : [5, 15]);
                await Check("Nested", 9, gate == 0 ? [9] : [9, 19, 29]);
                if (gate != 0) await Check("Nested", 9, [9, 9], innerZero: true);

                async Task Check(string name, int expected, int[] inputs, bool innerZero = false)
                {
                    using var trace = tracing ? CallbackTrace.Begin() : null;
                    var call = guarded.GetMethod(name)!.CreateDelegate<Guarded>();
                    var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var seen = new List<int>();
                    Task<int> Write(int x, CancellationToken _)
                    {
                        Require(seen.Count < inputs.Length, $"{name} extra write");
                        seen.Add(x);
                        return seen.Count == 1 ? hold.Task : Task.FromResult(x + 10);
                    }
                    var work = call(9, (_, _) => Task.FromResult(gate), Write, default);
                    if (inputs.Length != 0)
                    {
                        Require(!work.IsCompleted && seen.SequenceEqual(inputs.Take(1)), $"{name} suspended");
                        hold.SetResult(innerZero ? 0 : inputs[0] + 10);
                    }
                    Require(await work == expected && seen.SequenceEqual(inputs), $"{name} gate {gate}");
                    if (trace != null)
                    {
                        var events = trace.Snapshot();
                        Require(events.Length == 2 * (1 + inputs.Length) &&
                            events.Select(e => e.Phase).SequenceEqual(Enumerable.Repeat(new[] { "start", "ok" },
                                1 + inputs.Length).SelectMany(p => p)), $"{name} trace");
                    }
                }
            }
        }
    }
}
