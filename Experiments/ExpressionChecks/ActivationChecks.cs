// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ActivationChecks
{
    private static EntryRunner Compile(string source)
    {
        var text = new SourceText("namespace Demo;" + source, "Demo.gv");
        var model = EntryPackage.Read(new GivePackage([text], entries: ["Demo.Main"]).Model.Write());
        return new(model.Link(["Demo.Main"], [])["Demo.Main"], (_, _) => throw new Exception("Unexpected host"));
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Activation: " + reason);
    }

    internal static int Run()
    {
        int checks = 0;
        var nested = Compile("""
            public int Main(int n) {
                var sum=0;
                for(var i=0;i<n;i++) {
                    for(var j=0;j<2;j++) { sum=sum+1; }
                }
                return sum;
            }
            """);
        var legacy = new ApplicationLog();
        var traced = new ApplicationLog(trackInvocations: true);
        Check((int)nested.RunObserved([2], legacy) == 4 &&
            (int)nested.RunObserved([2], traced) == 4 &&
            legacy.Events.SequenceEqual(traced.Events), "opt-in changed legacy event sequence");
        Check(traced.Activations[0] is { Id: 1, Method: "Demo.Main", Parent: null, Slot: null, Iteration: null },
            "root identity");
        Check(traced.Activations.Count >= 7 && traced.Activations.Any(a =>
            a.Parent is int parent && traced.Activations[parent - 1].Parent != null),
            "nested parent identity");
        Check(!traced.Truncated && !traced.ActivationTruncated &&
            traced.EventActivations.Count == traced.Events.Count &&
            traced.EventActivations.All(id => id >= 1 && id <= traced.Activations.Count) &&
            traced.Activations.Select(a => a.Id).SequenceEqual(Enumerable.Range(1, traced.Activations.Count)),
            "event owner alignment");
        checks++;
        foreach (var group in traced.Activations.Skip(1).GroupBy(a => (a.Parent, a.Slot)))
            Check(group.Select(a => a.Iteration).SequenceEqual(Enumerable.Range(0, group.Count()).Select(i => (int?)i)),
                "reused frame did not receive fresh iteration identities");
        checks++;
        Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var isolated = new ApplicationLog(trackInvocations: true);
            if ((int)nested.RunObserved([2], isolated) != 4 ||
                !isolated.Activations.SequenceEqual(traced.Activations) ||
                !isolated.EventActivations.SequenceEqual(traced.EventActivations))
                throw new Exception("Concurrent requests shared activation state.");
        }))).GetAwaiter().GetResult();
        checks++;
        var reentered = new ApplicationLog(trackInvocations: true);
        bool entered = false;
        Check((int)nested.RunObserved([2], reentered, new IterationOptions(observe: e =>
        {
            if (entered || e.Phase != IterationPhase.Visit) return;
            entered = true;
            var inner = new ApplicationLog(trackInvocations: true);
            if ((int)nested.RunObserved([1], inner) != 2 || inner.Activations.Count < 2)
                throw new Exception("Nested request lost its own activation identity.");
        })) == 4 && entered && reentered.Activations.SequenceEqual(traced.Activations),
            "reentrant observer shared invocation identities");
        checks++;
        var replay = new ApplicationLog(trackInvocations: true);
        Check((int)nested.RunObserved([2], replay) == 4 &&
            traced.Activations.SequenceEqual(replay.Activations) &&
            traced.EventActivations.SequenceEqual(replay.EventActivations), "request state leaked between runs");
        checks++;
        var empty = new ApplicationLog(trackInvocations: true);
        Check((int)nested.RunObserved([0], empty) == 0 && empty.Activations.Count == 1 &&
            empty.EventActivations.All(id => id == 1), "unselected loop admitted a visit");
        checks++;
        var calls = Compile("""
            private int Helper(int x) { return x+1; }
            public int Main(int n) { return Helper(n)+Helper(n); }
            """);
        var callLog = new ApplicationLog(trackInvocations: true);
        Check((int)calls.RunObserved([3], callLog) == 8 &&
            callLog.Activations.Count == 3 &&
            callLog.Activations.Skip(1).All(a => a is { Method: "Demo.Helper", Parent: 1, Iteration: null }) &&
            callLog.Activations[1].Slot != callLog.Activations[2].Slot,
            "distinct ordinary call occurrences lost identity");
        checks++;
        var alias = Compile("""
            private int Alias(int x) { return x; }
            public int Main(int n) { return Alias(n); }
            """);
        var aliasLog = new ApplicationLog(trackInvocations: true);
        Check((int)alias.RunObserved([5], aliasLog) == 5 && !aliasLog.Truncated &&
            aliasLog.Activations.Count == 2 &&
            !aliasLog.EventActivations.Contains(2), "zero-event alias was marked truncated");
        checks++;
        var invalidInput = new ApplicationLog(trackInvocations: true);
        try { nested.RunObserved(["bad"], invalidInput); throw new Exception("Expected invalid input."); }
        catch (InvalidDataException) { }
        Check(invalidInput.Activations.Count == 0 && invalidInput.Events.Count == 0,
            "input validation admitted a frame");
        checks++;
        var fold = Compile("""
            private int Step(int s,int i) { return s+i; }
            public int Main(int n) { return Fold(n,0,Step); }
            """);
        var foldLog = new ApplicationLog(trackInvocations: true);
        Check((int)fold.RunObserved([3], foldLog) == 3 &&
            foldLog.Activations.Count == 4 &&
            foldLog.Activations.Skip(1).Select(a => a.Iteration).SequenceEqual(new int?[] { 0, 1, 2 }) &&
            foldLog.Activations.Skip(1).All(a => a.Parent == 1), "fold visit identity");
        checks++;
        var broken = Compile("""
            private int Step(int s,int i) { return s+10/(1-i); }
            public int Main(int n) { return Fold(n,0,Step); }
            """);
        var failed = new ApplicationLog(trackInvocations: true);
        try { broken.RunObserved([3], failed); throw new Exception("Expected step failure."); }
        catch (DivideByZeroException) { }
        Check(failed.Activations.Count == 3 && !failed.Truncated &&
            failed.Events.Any(e => e.Phase == "fault") &&
            failed.EventActivations.All(id => id <= 3), "failure admitted a later visit or lost its owner");
        checks++;
        var capped = new ApplicationLog(trackInvocations: true);
        Check((int)fold.RunObserved([5000], capped) == 12497500 && capped.Truncated &&
            capped.Activations.Count <= 4096 && capped.Events.Count <= 4096 &&
            capped.EventActivations.Count == capped.Events.Count &&
            capped.EventActivations.All(id => id <= capped.Activations.Count), "bounded prefix or dangling id");
        checks++;
        var tiny = new ApplicationLog(trackInvocations: true, capacity: 2);
        Check((int)fold.RunObserved([3], tiny) == 3 && tiny.Truncated &&
            tiny.Activations.Count <= 2 && tiny.Events.Count <= 2 &&
            tiny.EventActivations.All(id => id <= tiny.Activations.Count),
            "custom capacity produced dangling IDs");
        checks++;
        try { fold.RunObserved([1], capped); throw new Exception("Reused a completed log."); }
        catch (InvalidOperationException) { checks++; }
        return checks;
    }
}
