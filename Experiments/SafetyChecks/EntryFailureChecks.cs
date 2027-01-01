// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class EntryFailureChecks
{
    private const string Main = "Replay.Main";
    private const ScalarFailure Zero = ScalarFailure.DivisionByZero;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static EntryRunner Runner(EntryPackage package, int? callLimit = null) =>
        new(package.Link([Main], [])[Main], (_, _) => throw new Exception(), null, 0, callLimit);

    private static CheckedWorkMeter Meter(int slots = 50000) => new(new(slots, 0, 0));

    private static Activity Param(int slot) => new(slot, Form.Argument, "Parameter", "int", [], [], [], Literal: slot-1);
    private static Activity Op(int slot, string name, params int[] inputs) =>
        new(slot, Form.Apply, name, "int", [.. inputs], [], []);

    // Use two names for the same Plan instance. Neither plan identity nor
    // first or last lexical occurrence can identify the selected origin.
    private static EntryPackage Siblings(bool after, bool reverse, bool guarded, bool sameTarget)
    {
        var leaf = Plan.Create([Param(1), Op(2, "Div", 1, 1)], 2);
        ImmutableArray<int> order = reverse ? [3, 2] : [2, 3];
        var result = after ? Op(4, "Copy", 1) with { After = order } : Op(4, "Add") with { Inputs = order };
        var root = Plan.Create([Param(1),
            Op(2, "call.Leaf.A", 1) with { Guards = guarded ? [1] : [] },
            Op(3, sameTarget ? "call.Leaf.A" : "call.Leaf.B", 1), result], 4);
        return new([new(Main, root), new("Leaf.A", leaf), new("Leaf.B", leaf)], [Main]);
    }

    private static void Expect(EntryPackage package, int input, ScalarFailure kind, params EntryFaultSite[] path)
    {
        var runner = Runner(package);
        var evidence = runner.CheckFailure([input], Meter());
        Check(evidence?.Failure == kind && evidence.Path.SequenceEqual(path), "wrong checked path");
        var report = GiveCallSafety.Analyze(package, Main, [new(input, input)]);
        Check(report.Verdict == SafetyVerdict.Witness && report.Cover.Single().Witness?.Failure == kind,
            report.UnknownReason ?? "wrong verdict");
        int id = report.Cover.Single().RootCase;
        foreach (var edge in path[..^1])
        {
            var owner = report.Cases[id];
            Check(owner.Method == edge.Method, "wrong caller");
            id = owner.Calls.Single(c => c.Slot == edge.Slot).Case;
        }
        var predicted = report.Cases[report.Cover.Single().RootCase].Fault;
        Check(report.Cases[id].Method == path[^1].Method && predicted == new CallFault(id, path[^1].Slot, kind),
            "wrong root origin");
    }

    internal static void Test()
    {
        foreach (bool after in new[] { false, true })
        foreach (bool reverse in new[] { false, true })
        foreach (bool same in new[] { false, true })
        {
            var p = Siblings(after, reverse, false, same);
            int slot = reverse ? 3 : 2;
            Expect(p, 0, Zero, new(Main, slot), new(same || !reverse ? "Leaf.A" : "Leaf.B", 2));
            var runner = Runner(p);
            var meter = Meter(8);
            Check(runner.CheckFailure([0], meter)?.Failure == Zero && meter.Used.Slots == 8,
                "both siblings must settle");
            // The second call can still refuse work. An earlier value failure
            // never turns that refusal into witness evidence.
            Throws<CheckedWorkLimitException>(() => runner.CheckFailure([0], Meter(7)));
            Throws<EntryCallLimitException>(() => Runner(p, 1).CheckFailure([0], Meter()));
            Throws<DivideByZeroException>(() => runner.RunChecked([0]));
            Throws<DivideByZeroException>(() => runner.Run([0]));
            Check(runner.CheckFailure([1], Meter()) == null, "stale replay");
        }
        Expect(Siblings(true, false, true, false), 0, Zero, new(Main, 3), new("Leaf.B", 2));

        const string lazy = """
            namespace Replay;
            private int Divide(int x){return 1/x;}
            private int Wrap(int x){return Divide(x);}
            private int Consumer(int y,int x){return if(x<1){y}else{7};}
            public int Main(int x){return Consumer(Wrap(x),x);}
            """;
        static GivePackage Build(string text, GivePackage? old = null) => new([new(text, "Replay.gv")], old);
        static int Slot(EntryPackage p, string body, string op) =>
            p.Definitions.Single(d => d.Name == body).Plan.Steps.Single(s => s.Activity.Name == op).Activity.Id;
        var old = Build(lazy);
        var pkg = old.Model;
        EntryFaultSite[] path = [new(Main, Slot(pkg, Main, "call.Replay.Wrap")),
            new("Replay.Wrap", Slot(pkg, "Replay.Wrap", "call.Replay.Divide")),
            new("Replay.Divide", Slot(pkg, "Replay.Divide", "Div"))];
        Expect(pkg, 0, Zero, path);
        var moved = Build(lazy.Replace("1/x", "(2-1)/x"), old);
        int movedSlot = Slot(moved.Model, "Replay.Divide", "Div");
        Check(movedSlot != path[^1].Slot, "edit did not move site");
        Expect(moved.Model, 0, Zero, path[0], path[1], new("Replay.Divide", movedSlot));
        var changed = Build(lazy.Replace("1/x", "1/1"), moved);
        Check(GiveCallSafety.Analyze(changed.Model, Main, [new(0,0)]).Verdict == SafetyVerdict.Proved,
            "stale transitive case");
        Expect(pkg, 0, Zero, path);
        var shared = Runner(pkg);
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var observed = shared.CheckFailure([i % 2], Meter());
            Check(i % 2 == 0 ? observed != null && observed.Path.SequenceEqual(path) : observed == null,
                "cross-request evidence");
        });
        Throws<OperationCanceledException>(() => shared.CheckFailure([0], Meter(), new(true)));
        Throws<InvalidDataException>(() => shared.CheckFailure([false], Meter()));
        Throws<NotSupportedException>(() => Runner(Build(lazy.Replace("1/x", "x*x")).Model).CheckFailure([1], Meter()));

        var closed = Build("namespace Replay; read int Get(); public int Main(int x){return if(x==1){Get()}else{1/x};}").Model;
        var linked = closed.Link([Main], [new HostBinding(closed.Analyze(Main).Requirements.Single())])[Main];
        int calls = 0;
        var withProvider = new EntryRunner(linked, (_, _) => ++calls);
        Throws<NotSupportedException>(() => withProvider.CheckFailure([1], Meter()));
        Throws<NotSupportedException>(() => withProvider.CheckFailure([0], Meter()));
        Check(calls == 0, "evidence reached a provider");
        Console.WriteLine("PASS checked entry origins, shared plans, reversed strict and After joins, lazy ownership, edits and quotas");
    }
}
