// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void VariableUpdates()
    {
        int[] inputs = [-4, 0, 1, 2, 3, 4, 5, 6, 7, 16, 31, 158, 257];
        var changing = new Subject("""
            var p=0; var total=7;
            while(p<n) {
                var v=p%7;
                if(v==0){p++;continue;}
                if(v>3){total+=v;}else{total-=v;}
                p++;
            }
            return total;
            """);
        changing.Compare(n =>
        {
            int value = 7;
            for (int i=0;i<n;i++) value += (i%7>3 ? 1 : -1) * (i%7);
            return value;
        }, inputs);
        // The last branch decision happens before the first arithmetic
        // update. A later test fault can suppress the earlier overflow.
        const string staged = """
            var p=0; var total=2147483647;
            while (p<n) {
                if(10/(4-p)>0) { total+=p+1; }
                p++;
            }
            return total;
            """;
        var competing = new Subject(staged);
        competing.Compare(n => n <= 0 ? int.MaxValue :
            n < 5 ? throw new OverflowException() : throw new DivideByZeroException(), inputs);
        new Subject(staged.Replace("return total;", "return Recover(total,91);"))
            .Compare(n => n > 0 ? 91 : int.MaxValue, inputs);
        new Subject(staged.Replace("return total;", "if(n==6){return 72;}return total;"))
            .Compare(n => n == 6 ? 72 : n <= 0 ? int.MaxValue :
                n < 5 ? throw new OverflowException() : throw new DivideByZeroException(),
                n => n == 6 ? -1 : Math.Max(0,n), inputs);

        // Once the arm is chosen, demand the prior value before its right
        // operand. The first overflow beats a later division by zero.
        new Subject("""
            var p=0;var total=2147483647;
            while(p<n){total+=1/(1-p);p++;}
            return total;
            """).Compare(n => n > 0 ? throw new OverflowException() : int.MaxValue, inputs);
        new Subject("""
            var p=0;var total=2;
            while(p<n){if(p%5!=0){total*=p%3+1;}p++;}
            return total;
            """).Compare(n =>
        {
            int value=2;
            for (int i=0;i<n;i++) if (i%5!=0) value=checked(value*(i%3+1));
            return value;
        }, inputs);
        // An expression shared by a decision and an update, and the same
        // bytecode after a different final branch. A replacement is allowed
        // to discard a prior error entirely.
        new Subject("""
            var p=0;var total=8;
            while(p<n){var part=18/(p+1);if(part>2){total+=part;}p++;}
            return total;
            """).Compare(n => 8+Enumerable.Range(1, Math.Max(0,n)).Select(i=>18/i).Where(x=>x>2).Sum(),inputs);
        new Subject("""
            var p=0;var total=8;
            while(p<n){if(p==4){total=22;}else{total+=6/(3-p);}p++;}
            return total;
            """).Compare(n =>
        {
            int value = n>=5 ? 22 : 8;
            for (int i=n>=5 ? 5 : 0;i<n;i++) value+=6/(3-i);
            return value;
        }, inputs);

        var late = ScalarRunner.TraceChecked(competing.Plan, 6);
        Check(late.Failure == ScalarFailure.DivisionByZero && !late.Truncated &&
            late.Events.All(e => e.Operation != "Add" || e.Phase != "fault"), "later decision first");
        var seen = new ApplicationLog(true);
        Check(Outcome(() => (int)competing.Runner.RunObserved([6],seen)).Equals(ScalarFailure.DivisionByZero)
            && !seen.Truncated && seen.Events.Any(e=>e.Operation=="Div"), "recorded late failure");
        foreach (var (mode, run) in competing.Runs)
        {
            bool limited = false;
            try { run(11, default, new(8)); }
            catch (IterationLimitException error) { limited = error.Limit == 8; }
            Check(limited, mode + " quota precedes delayed failure");
        }
    }

    private static void PageTotals()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "text", "Pages.gv"));
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(text,"Pages.gv")));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar!.Write()));
        var package = new GivePackage([new(text,"Pages.gv")]).Model;
        var linked = EntryPackage.Read(package.Write()).Link(["Pages.main"], [])["Pages.main"];
        var entry = new EntryRunner(linked, (_,_) => throw new Exception("unexpected call"));
        var pending = new AsyncEntryRunner(linked, (_,_,_) => throw new Exception("unexpected call"));
        (string Mode, Func<byte[], IterationOptions,object> Run)[] paths = [
            ("scalar checked", (x,o) => ScalarRunner.RunChecked(plan,x, default,o)),
            ("scalar prepared", (x,o) => ScalarRunner.Run(plan,x,default,o)),
            ("entry checked", (x,o) => entry.RunChecked([x],default,o)),
            ("entry prepared", (x,o) => entry.Run([x],default,o)),
            ("async checked", (x,o) => pending.RunCheckedAsync([x],default,o).GetAwaiter().GetResult()),
            ("async prepared", (x,o) => pending.RunAsync([x],default,o).GetAwaiter().GetResult())
        ];
        const int visits = 8192;
        var bytes = new List<byte>();
        int expected = 0;
        for (int i=0;i<visits;i++)
        {
            int length = i%5;
            int tag = (i*23 >> 3) & 1;
            bytes.Add((byte)(length+2));
            bytes.Add((byte)tag);
            for (int j=0;j<length;j++) bytes.Add(unchecked((byte)(j*i)));
            if (tag==1) expected+=length;
        }
        byte[] data = bytes.ToArray();
        long maximum = 0;
        foreach (var (mode,run) in paths)
        {
            long sample=0;
            var options = new IterationOptions(visits, e =>
            {
                if (e is { Phase: IterationPhase.Visit, Visits: visits }) sample=GC.GetTotalMemory(true);
            });
            run([2,1], options);
            long before = GC.GetTotalMemory(true);
            Check(run(data, options).Equals(expected), mode+" result");
            Check(sample > 0 && sample-before<2*1024*1024, mode+" retained "+(sample-before));
            maximum=Math.Max(maximum,sample-before);
            Check(run([..data,0,255], new(visits+1)).Equals(expected), mode+" terminator");
            Check(Outcome(()=>(int)run([..data,255],new(visits+1))).Equals(ScalarFailure.Contract),
                mode+" late invalid width");
        }
        Console.WriteLine($"PASS {paths.Length} delayed page totals at {visits} visits, max growth {maximum} bytes");
    }
}
