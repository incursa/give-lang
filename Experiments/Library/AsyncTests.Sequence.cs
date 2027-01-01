// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace Monad.Library;

internal static partial class AsyncTests
{
    private delegate Task<int> Dispatch(int key, Provider grant, Provider read, Provider store, CancellationToken token);

    private static async Task Sequences()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int Dispatch(int key) {
                var ok = Grant(key);
                if (ok) {
                    var x = Read(key);
                    var cost = 80/x;
                    var answer = Store(cost+x);
                    return answer+ok;
                } else { return key-1; }
            }
            int Save(int key) { var a = Store(key); var b = Store(a); return a; }
            int Both(int key) { var a = Read(key); var b = Read(key); return a+b; }
            int Late(int key) { var a = Read(key); if (key) { return a; } else { return 0; } }
            int Mixed(int key) { return CheckValue(Read(key)); }
            int Chain(int key) { return Combine(Read(key),key); }
            int Risk(int key) { return Read(key) + 1/key; }
            """), ["Dispatch", "Save", "Both", "Late", "Mixed", "Chain", "Risk"],
            [new("Grant", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "permits" },
             new("Read", TextKind.Int, TextKind.Int, ClrEffect.Read),
             new("Store", TextKind.Int, TextKind.Int, ClrEffect.Ordered) { Resource = "ledger" },
             new("CheckValue", TextKind.Int, TextKind.Int, ClrEffect.Pure),
             new("Combine", TextKind.Int, TextKind.Int, ClrEffect.Read, TextKind.Int)]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));

        var functions = analysis.Functions;
        var choices = functions.Select(f => Cil.DescribeBody(LibraryPlanning.Create(f))).ToArray();
        Check(choices.Select(d => d.Reason).SequenceEqual(["sequential-int32", "sequential-int32",
            "independent-int-pair", "conditional-demand", "mixed-pure-callback", "sequential-int32",
            "independent-admissions"]));
        Check(choices[2] is { Strategy: Cil.Body.AsyncIndependent, Async.CallbackSites: 2,
            Async.ObjectArrayLength: 0, Async.SlotArrayLength: 0 });
        Check(choices[0].Async is { CallbackSites: 3, ProviderFields: 3, ResumeSites: 3 });
        SequenceBounds(functions[1]);
        var api = Assembly.Load(Cil.Emit("Sequences", "Sequences.Api", functions)).GetType("Sequences.Api", true)!;
        CilTests.CheckBodies(api, functions);
        var call = api.GetMethod("Dispatch")!.CreateDelegate<Dispatch>();
        // Keep the entire observable graph, including slot numbers, unchanged.
        // A dormant non-integer operation forces the general scheduler.
        var original = functions[0];
        var graph = original.Graph;
        var reference = original with { Graph = new([.. graph.Nodes,
            new(graph.Nodes.Length + 1, "FormatInt", TextKind.Text, [1], default)], graph.Result) };
        Check(Cil.ChooseBody(LibraryPlanning.Create(reference)).Reason == "async-non-integer");
        var general = Assembly.Load(Cil.Emit("General", "General.Api", [reference])).GetType("General.Api", true)!
            .GetMethod("Dispatch")!.CreateDelegate<Dispatch>();

        // Compare the whole trace including single demand of the divisor,
        // before and after each possible suspension, and with both guard arms.
        foreach (int key in new[] { 0, 1, -1, 4, int.MinValue, int.MaxValue })
            for (int held = 0; held <= 3; held++)
                Check(Enumerable.SequenceEqual(await Observe(call, key, held), await Observe(general, key, held)));
        await Task.WhenAll(Enumerable.Range(1, 32).Select(key => Observe(call, key, key % 3 + 1)));
        foreach (var invoke in new[] { call, general }) await Interrupt(invoke);

        // The result precedes the last ordered root. Its value must remain
        // available and its publication must wait for that root.
        var save = api.GetMethod("Save")!.CreateDelegate<Func<int, Provider, CancellationToken, Task<int>>>();
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<int>();
        var job = save(5, (i, _) =>
        {
            seen.Add(i);
            return i == 5 ? Task.FromResult(7) : release.Task;
        }, default);
        Check(!job.IsCompleted && seen.SequenceEqual([5, 7]));
        release.SetResult(42);
        Check(await job == 7);

        var chain = api.GetMethod("Chain")!.CreateDelegate<Func<int, Provider,
            Func<int, int, CancellationToken, Task<int>>, CancellationToken, Task<int>>>();
        Check(await chain(5, (x, _) => Task.FromResult(x + 3), (x, y, _) => Task.FromResult(x - y), default) == 3);
    }

    private static void SequenceBounds(LibraryFunction save)
    {
        // All are valid plans, including the over-budget ones. Limits on
        // the lowering proof may only move them to the joining scheduler.
        var parameter = save.Graph.Nodes[0];
        var store = save.Graph.Nodes[1];
        Cil.BodyDecision Choose(int distinct, int sites, int length)
        {
            var nodes = new List<DataNode> { parameter };
            for (int i = 2; i <= distinct; i++)
                nodes.Add(new(i, "Copy", TextKind.Int, [1], default));
            for (int i = 0; i < sites; i++)
                nodes.Add(store with { Id = nodes.Count + 1, Inputs = [1],
                    Guards = [.. Enumerable.Range(0, length).Select(n => 1 + n % distinct)] });
            return Cil.ChooseBody(LibraryPlanning.Create(save with { Graph = new([.. nodes], 1) }));
        }
        Check(Choose(1, 8, 128).Strategy == Cil.Body.AsyncSequence);
        Check(Choose(1, 9, 128).Reason == "async-guard-budget");
        Check(Choose(16, 1, 16).Reason == "async-analysis-budget");
        Check(Choose(1, 255, 0).Strategy == Cil.Body.AsyncSequence);
    }

    private static async Task<CallbackEvent[]> Observe(Dispatch invoke, int key, int held)
    {
        using var trace = CallbackTrace.Begin();
        var ambient = new AsyncLocal<int> { Value = 5 };
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, answer = 0;
        Task<int> Reply(int n)
        {
            Check(ambient.Value == 5);
            ambient.Value = 99;
            answer = n;
            return ++calls == held ? release.Task : Task.FromResult(n);
        }
        var work = invoke(key, (n, _) => Reply(n), (n, _) => Reply(4), (n, _) => Reply(n * 2), default);
        if (held > 0 && (key != 0 || held == 1))
        {
            Check(!work.IsCompleted && calls == held);
            release.SetResult(answer);
        }
        Check(await work.WaitAsync(TimeSpan.FromSeconds(10)) == (key == 0 ? -1 : unchecked(48 + key)));
        Check(ambient.Value == 5 && calls == (key == 0 ? 1 : 3));
        var events = trace.Snapshot();
        Check(events.Length == calls * 2 && events.All(e => e.Export == "Dispatch"));
        Check(events.Select(e => e.Phase).SequenceEqual(Enumerable.Range(0, calls).SelectMany(_ => new[] { "start", "ok" })));
        return events;
    }

    private static async Task Interrupt(Dispatch invoke)
    {
        static Task<int> One(int _, CancellationToken token) => Task.FromResult(1);
        static Task<int> Unexpected(int _, CancellationToken token) => throw new Exception("Unexpected provider.");
        using var prior = new CancellationTokenSource();
        prior.Cancel();
        try { _ = invoke(1, Unexpected, Unexpected, null!, prior.Token); throw new Exception("Missing binding check."); }
        catch (ArgumentNullException e) when (e.ParamName == "Store") { }
        var stopped = invoke(1, Unexpected, Unexpected, Unexpected, prior.Token);
        Check(stopped.IsCanceled);
        var fault = new IOException("provider");
        foreach (Provider fail in new Provider[] { (_, _) => throw fault, (_, _) => Task.FromException<int>(fault) })
        {
            try { await invoke(1, One, fail, Unexpected, default); throw new Exception("Lost provider fault."); }
            catch (IOException e) when (ReferenceEquals(e, fault)) { }
        }
        try { await invoke(1, One, (_, _) => null!, Unexpected, default); throw new Exception("Null task."); }
        catch (InvalidDataException e) when (e.Message.Contains("null task")) { }
        try { await invoke(1, One, (_, _) => Task.FromResult(0), Unexpected, default); throw new Exception("Division."); }
        catch (InvalidDataException e) when (e.Message == "division by zero") { }
        try { await invoke(1, One, (_, _) => Task.FromCanceled<int>(prior.Token), Unexpected, default); throw new Exception("Foreign cancellation."); }
        catch (InvalidDataException e) when (e.InnerException is OperationCanceledException) { }

        foreach (string phase in new[] { "ok", "canceled", "failed" })
        {
            using var trace = CallbackTrace.Begin();
            using var cancel = new CancellationTokenSource();
            var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = invoke(1, One, (_, t) => { Check(t == cancel.Token); return held.Task; }, Unexpected, cancel.Token);
            cancel.Cancel();
            Check(!pending.IsCompleted && trace.Snapshot().Last().Phase == "start");
            if (phase == "ok") held.SetResult(0);
            else if (phase == "canceled") held.SetCanceled(cancel.Token);
            else held.SetException(fault);
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); throw new Exception("Lost cancellation or fault."); }
            catch (OperationCanceledException e) when (phase != "failed" && e.CancellationToken == cancel.Token) { }
            catch (IOException e) when (phase == "failed" && ReferenceEquals(e, fault)) { }
            Check(trace.Snapshot() is [_, _, _, { Import: "Read" } last] && last.Phase == phase);
        }
    }
}
