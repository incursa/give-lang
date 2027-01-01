// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Focused parity controls for the prepared strict-fold invocation reuse.
internal static class FoldReuseChecks
{
    private const string Route = "Reuse.Run";

    private static EntryRunner Runner(string source, int? calls = null)
    {
        var file = new SourceText("namespace Reuse;\n" + source, "Reuse.gv");
        var package = EntryPackage.Read(new GivePackage([file], entries: [Route]).Model.Write());
        if (!package.UsesRetainedFolds) throw new Exception("Fold did not retain its step.");
        return new EntryRunner(package.Link([Route], [])[Route],
            (_, _) => throw new Exception("Unexpected host call."), null, 65536, calls);
    }

    internal static int Run()
    {
        int checks = 0;
        var count = Runner("""
            private int Step(int state,int item){return state+1;}
            public int Run(int count){return Fold(count,0,Step);}
            """);
        foreach (int n in new[] { 0, 1, 2, 128, 65536, 3, 0 })
        {
            if ((int)count.Run([n]) != n || (int)count.RunChecked([n]) != n)
                throw new Exception("Prepared fold state leaked between visits or invocations.");
            checks++;
        }
        var log = new ApplicationLog();
        if ((int)count.RunObserved([3], log) != 3 ||
            log.Events.Count(e => e is { Method: "Reuse.Step", Operation: "Add", Phase: "settled" }) != 3)
            throw new Exception("Fold visit recording changed.");
        checks++;

        var rows = Runner("""
            private record Row { int count; bytes original; }
            private Row Join(Row left,Row right,int item) {
                return Row(left.count+item,right.original);
            }
            private Row Step(Row prior,int item) { return Join(prior,prior,item); }
            public int Run(bytes data) {
                var result=FoldBytes(data,Row(0,data),Step);
                return result.count+ByteAt(result.original,0);
            }
            """);
        byte[] input = [3, 5, 7];
        foreach (bool checkedMode in new[] { false, true })
        {
            int result = (int)(checkedMode ? rows.RunChecked([input]) : rows.Run([input]));
            if (result != 18 || !input.SequenceEqual(new byte[] { 3, 5, 7 }))
                throw new Exception("FoldBytes record carry or input snapshot changed.");
            checks++;
        }

        var selected = Runner("""
            private record Pair { int first; int prior; }
            private Pair Step(Pair p,int i) {
                if (i%2==0) { return p; }
                return Pair(p.first+1,p.first+10);
            }
            public int Run(int n) {
                var row=Fold(n,Pair(0,100),Step);
                return row.first*100+row.prior;
            }
            """);
        foreach (var (n, expected) in new[] { (0, 100), (1, 100), (2, 110), (3, 110),
            (4, 211), (5, 211), (6, 312), (9, 413) })
        {
            if ((int)selected.Run([n]) != expected || (int)selected.RunChecked([n]) != expected)
                throw new Exception("Selected prior record or stale leaf changed.");
            checks++;
        }
        var firstTrace = new ApplicationLog();
        var secondTrace = new ApplicationLog();
        if ((int)selected.RunObserved([6], firstTrace) != 312 ||
            (int)selected.RunObserved([6], secondTrace) != 312 ||
            !firstTrace.Events.SequenceEqual(secondTrace.Events))
            throw new Exception("Prepared selected-fold recording was not stable.");
        checks++;

        var failing = Runner("""
            private record Pair { int first; int second; }
            private Pair Step(Pair p,int i) { return Pair(p.first+1,100/(3-i)); }
            public int Run(int n) { return Fold(n,Pair(0,0),Step).first; }
            """);
        foreach (bool checkedMode in new[] { false, true })
        {
            try
            {
                _ = checkedMode ? failing.RunChecked([4]) : failing.Run([4]);
                throw new Exception("A failing record leaf was published.");
            }
            catch (DivideByZeroException) { checks++; }
        }

        var quota = Runner("""
            private int Step(int state,int item){return state+item;}
            public int Run(int n){return Fold(n,0,Step);}
            """, calls: 2);
        if ((int)quota.Run([2]) != 1 || (int)quota.RunChecked([2]) != 1)
            throw new Exception("Exact fold call budget changed.");
        try { quota.Run([3]); throw new Exception("Call budget was bypassed."); }
        catch (EntryCallLimitException) { checks++; }
        try { quota.RunChecked([3]); throw new Exception("Reference call budget was bypassed."); }
        catch (EntryCallLimitException) { checks++; }

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { count.Run([2], canceled.Token); throw new Exception("Canceled fold ran."); }
        catch (OperationCanceledException) { checks++; }
        return checks;
    }
}
