// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CallbackControls
{
    internal static void Test()
    {
        static void Check(bool ok) { if (!ok) throw new Exception("Callback demand"); }
        const string source = """
            namespace Cases;
            private int Pick(bool take,int v){return if(take){v}else{7};}
            public int Shared(bool take,int divisor){
                var captured=6/divisor;
                var f=(int x)=>captured+x;
                return Pick(take,f(1)+f(2));
            }
            public int Early(int visits){
                var f=(int i)=>6/(i-1);
                var n=0;
                for(var i=0;i<visits;i++){
                    if(i==1){break;}
                    n=n+f(i);
                }
                return n;
            }
            """;
        var pkg = new GivePackage([new(source,"Cases.gv")]).Model;
        SafetyRange all = new(int.MinValue,int.MaxValue);
        var shared = GiveCallSafety.Analyze(pkg,"Cases.Shared",[new(0,1),new(-3,3)]);
        Check(shared.Verdict == SafetyVerdict.Witness);
        foreach (var leaf in shared.Cover)
        {
            var frame = shared.Cases[leaf.RootCase];
            int divisions = frame.Checks.Count(c => c.Operation == "Div");
            Check(divisions == leaf.Box[0].Low && leaf.Box[0].Low == leaf.Box[0].High);
        }
        static EntryRunner Runner(EntryPackage package,string entry) =>
            new(package.Link([entry],[])[entry],(_,_) => throw new Exception());
        var checkedRun = Runner(pkg,"Cases.Shared");
        Check((int)checkedRun.RunChecked([false,0]) == 7 && (int)checkedRun.RunChecked([true,2]) == 9);
        bool failed = false;
        try { checkedRun.RunChecked([true,0]); }
        catch (DivideByZeroException) { failed = true; }
        Check(failed);

        foreach (bool stop in new[] { true, false })
        {
            var model = stop ? pkg : new GivePackage([new(source.Replace("i==1","i==2"),"Edit.gv")]).Model;
            var early = Runner(model,"Cases.Early");
            foreach (int fuel in new[] { 0,50000 })
            {
                Check(GiveCallSafety.Analyze(model,"Cases.Early",[all],fuel).Verdict == SafetyVerdict.Unknown);
                int visits = 0;
                var observation = new IterationOptions(observe: e => { if (e.Phase == IterationPhase.Visit) visits++; });
                bool zero = false;
                try { Check((int)early.RunChecked([3],default,observation) == -6); }
                catch (DivideByZeroException) { zero = true; }
                Check(zero != stop && visits == 2);
            }
        }

        var path = Path.Combine(AppContext.BaseDirectory,"../../../../TotalityCases/Visits.gv");
        var calendar = new GivePackage([new(File.ReadAllText(path),"Visits.gv")]).Model;
        Check(GiveCallSafety.Analyze(calendar,"Calendar.Api.Book",[new(0,1),all]) is
            { Verdict: SafetyVerdict.Unknown, Cases.IsEmpty: true, Cover.IsEmpty: true });
        Console.WriteLine("PASS shared callback capture, dormant producer, early break, adjacent failure and opaque provider");
    }
}
