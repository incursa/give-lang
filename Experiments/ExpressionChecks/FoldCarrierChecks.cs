// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FoldCarrierChecks
{
    private const string Route = "Carrier.Run", Step = "Carrier.Step";

    private static (EntryRunner Runner, Plan Step) Compile(string source, int? callLimit = null)
    {
        var file = new SourceText("namespace Carrier;\n" + source, "Carrier.gv");
        var package = EntryPackage.Read(new GivePackage([file], entries: [Route]).Model.Write());
        var step = package.Definitions.Single(d => d.Name == Step).Plan;
        return (new(package.Link([Route], [])[Route],
            (_, _) => throw new Exception("Unexpected host callback"), null, 65536, callLimit), step);
    }

    private static bool Eligible(Plan step) => (bool)(typeof(EntryRunner)
        .GetMethod("CanReuseFoldCarrier", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [step]) ?? throw new Exception("Missing fold carrier eligibility result."));

    internal static int Run()
    {
        int checks = 0;
        var direct = Compile("""
            private record Pair { int count; int total; }
            private Pair Step(Pair p,int i) { return Pair(p.count+1,p.total+i); }
            public int Run(int n) {
                var r=Fold(n,Pair(0,0),Step);
                return r.total;
            }
            """);
        if (!Eligible(direct.Step)) throw new Exception("Direct strict record step missed reuse eligibility.");
        foreach (int n in new[] { 0, 1, 2, 32, 65536, 3, 0 })
        {
            int expected = checked((int)((long)n * (n - 1) / 2));
            if ((int)direct.Runner.Run([n]) != expected || (int)direct.Runner.RunChecked([n]) != expected)
                throw new Exception("Reused deferred record changed a carried value.");
            checks++;
        }
        var before = new ApplicationLog();
        var after = new ApplicationLog();
        if ((int)direct.Runner.RunObserved([3], before) != 3 ||
            (int)direct.Runner.RunObserved([3], after) != 3 ||
            !before.Events.SequenceEqual(after.Events))
            throw new Exception("Reused carrier changed prepared recording.");
        checks++;

        var selected = Compile("""
            private record Pair { int n; int old; }
            private Pair Step(Pair p,int i) {
                return if(i%2==0){p}else{Pair(p.n+1,p.n+10)};
            }
            public int Run(int n) { var r=Fold(n,Pair(0,100),Step);return r.n*100+r.old; }
            """);
        if (Eligible(selected.Step) || (int)selected.Runner.Run([6]) != 312 ||
            (int)selected.Runner.RunChecked([6]) != 312)
            throw new Exception("Selected prior record entered carrier reuse.");
        checks++;

        var nested = Compile("""
            private record Pair { int n; int old; }
            private Pair Make(Pair p,int i){return Pair(p.n+1,p.old+i);}
            private Pair Step(Pair p,int i){return Make(p,i);}
            public int Run(int n){var r=Fold(n,Pair(0,4),Step);return r.n*10+r.old;}
            """);
        if (Eligible(nested.Step) || (int)nested.Runner.Run([3]) != 37 ||
            (int)nested.Runner.RunChecked([3]) != 37)
            throw new Exception("Nested call entered carrier reuse.");
        checks++;

        var failure = Compile("""
            private record Pair { int n; int q; }
            private Pair Step(Pair p,int i){return Pair(p.n+1,100/(3-i));}
            public int Run(int n){return Fold(n,Pair(0,0),Step).n;}
            """);
        if (!Eligible(failure.Step)) throw new Exception("Faulting direct step lost eligibility.");
        foreach (bool prepared in new[] { false, true })
        {
            try { _ = prepared ? failure.Runner.Run([4]) : failure.Runner.RunChecked([4]);
                throw new Exception("Failing leaf was published."); }
            catch (DivideByZeroException) { checks++; }
        }

        var bytes = Compile("""
            private record Pair { int n; bytes original; }
            private Pair Step(Pair p,int b){return Pair(p.n+b,p.original);}
            public int Run(bytes data){var r=FoldBytes(data,Pair(0,data),Step);return r.n+ByteAt(r.original,0);}
            """);
        byte[] data = [3, 5, 7];
        if (!Eligible(bytes.Step) || (int)bytes.Runner.Run([data]) != 18 ||
            (int)bytes.Runner.RunChecked([data]) != 18 || !data.SequenceEqual(new byte[] { 3, 5, 7 }))
            throw new Exception("Byte-array leaf or caller snapshot changed.");
        checks++;

        var limited = Compile("""
            private record Pair { int n; int q; }
            private Pair Step(Pair p,int i){return Pair(p.n+1,p.q+i);}
            public int Run(int n){return Fold(n,Pair(0,0),Step).n;}
            """, callLimit: 2);
        if ((int)limited.Runner.Run([2]) != 2 || (int)limited.Runner.RunChecked([2]) != 2)
            throw new Exception("Exact fold budget changed.");
        try { limited.Runner.Run([3]); throw new Exception("Call quota bypassed."); }
        catch (EntryCallLimitException) { checks++; }
        using var stop = new CancellationTokenSource(); stop.Cancel();
        try { direct.Runner.Run([3], stop.Token); throw new Exception("Cancellation bypassed."); }
        catch (OperationCanceledException) { checks++; }
        return checks;
    }
}
