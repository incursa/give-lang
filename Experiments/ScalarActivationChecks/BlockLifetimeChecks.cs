// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Compare each consumer of the same recurrence with a calculation that
// does not use Give's block analysis. Recording deliberately stays literal.
internal static partial class BlockLifetimeChecks
{
    private const string Counters = "var p=0;var sum=0;while(p<n && sum<n){p++;sum++;}return p+sum;";
    private const string Delayed = "var p=0;var sum=0;while(p<n){p++;sum+=3;}return p+sum;";
    private const string Discarded = "var p=0;var bad=0;while(p<n){p++;bad+=1/(p-p);}return p;";
    private delegate object Execute(int input, CancellationToken token, IterationOptions options);
    private static int checks;

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("Loop state: " + description);
        checks++;
    }

    private sealed class Subject
    {
        public readonly ScalarPlan Plan;
        public readonly EntryRunner Runner;
        public readonly List<(string Mode, Execute Run)> Runs = [];

        public Subject(string body, bool serial = false)
        {
            string code = (serial ? "serial " : "") + "int main(int n){" + body + "}";
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(code, "Updates.gv")));
            if (result.Scalar == null) throw new Exception(code + "\n" + string.Join("\n", result.Diagnostics));
            Plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
            Runs.Add(("scalar checked", (n, t, o) => ScalarRunner.RunChecked(Plan, n, t, o)));
            Runs.Add(("scalar prepared", (n, t, o) => ScalarRunner.Run(Plan, n, t, o)));
            var app = new GivePackage([new("namespace Updates; public " + code, "Updates.gv")]).Model;
            var model = EntryPackage.Read(app.Write());
            var linked = model.Link(["Updates.main"], [])["Updates.main"];
            Runner = new(linked, (_, _) => throw new Exception("unexpected host"));
            var pending = new AsyncEntryRunner(linked, (_, _, _) => throw new Exception("unexpected host"));
            var compiled = CompiledColumns.Compile(model);
            Runs.Add(("entry checked", (n, t, o) => Runner.RunChecked([n], t, o)));
            Runs.Add(("entry prepared", (n, t, o) => Runner.Run([n], t, o)));
            Runs.Add(("async checked", (n, t, o) => pending.RunCheckedAsync([n], t, o).GetAwaiter().GetResult()));
            Runs.Add(("async prepared", (n, t, o) => pending.RunAsync([n], t, o).GetAwaiter().GetResult()));
            Runs.Add(("compiled columns", (n, t, o) => compiled.Run([n], t, o)));
        }

        public Activity Loop => Plan.Body.Steps.Select(s => s.Activity).Single(a => Iteration.StepName(a.Name) != null);

        public void Fields(params int[] expected)
        {
            var got = Plan.RequiredLoopFields(Plan.Body, Loop.Id);
            Check(got.SequenceEqual(expected), $"expected fields {string.Join(',',expected)}, saw {string.Join(',',got)}");
        }

        public void Compare(Func<int, int> expected, params int[] inputs) =>
            Compare(expected, n => Math.Max(0, n), inputs);

        public void Compare(Func<int, int> expected, Func<int, int> visits, params int[] inputs)
        {
            foreach (int n in inputs)
            {
                object answer = Outcome(() => expected(n));
                foreach (var (mode, run) in Runs)
                {
                    var events = new List<IterationEvent>();
                    var actual = Outcome(() => (int)run(n, default, new(1000, events.Add)));
                    Check(actual.Equals(answer), $"{mode}, n={n}, wanted {answer}, got {actual}");
                    Check(visits(n) < 0 ? events.Count == 0 :
                        events is [{ Phase: IterationPhase.Open }, .., { Phase: IterationPhase.Close }] &&
                        events[^1].ExactVisits == visits(n), $"{mode} visit count at {n}");
                }
            }
        }
    }

    private static object Outcome(Func<int> run)
    {
        try { return run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { return failure; }
    }

    internal static void Run()
    {
        int[] sample = [-3, 0, 1, 2, 3, 4, 7, 11, 32, 257];
        var live = new Subject(Counters);
        live.Fields(0, 1);
        live.Compare(n => 2 * Math.Max(0,n), sample);
        var delayed = new Subject(Delayed);
        delayed.Fields(0, 1);
        delayed.Compare(n => 4 * Math.Max(0,n), sample);
        var unused = new Subject(Discarded);
        unused.Fields(0);
        unused.Compare(n => Math.Max(0,n), sample);
        var whole = new Subject(Delayed, serial: true);
        whole.Fields(0, 1);
        whole.Compare(n => 4 * Math.Max(0,n), sample);

        // The old total feeds the next price. A projection of price alone
        // still needs both fields. A third field is an unused self-cycle.
        var cross = new Subject("""
            var p=0;var price=0;var total=1;var unused=0;
            while(p<n){p++;price=total+2;total+=3;unused+=1/(p-p);}
            return price;
            """);
        cross.Fields(0, 1, 2);
        cross.Compare(n => Math.Max(0,n)*3, sample);

        // Never use the visit ordinal as the program's signed counter.
        new Subject("""
            var p=-3;var total=10;
            while(p<n){p+=2;total=3+total;}
            return total;
            """).Compare(n => 10+3*((n+4)/2), n => (n+4)/2, sample);
        // A runtime seed and a conditionally replaced field need the
        // original delayed values. A failed update may be discarded.
        new Subject("""
            var p=0;var s=n;var k=0;
            while(p<n){p++;s-=3;k++;if(p==3){k=s;}}
            return s+k;
            """).Compare(n => (n-3*Math.Max(n,0))+(n>=3 ? 2*n-12 : Math.Max(n,0)), sample);
        new Subject("""
            var p=0;var x=2147483645;var y=2;
            while(p<n){p++;x+=1;y-=2;}
            if(n==7){return y;}
            return x;
            """).Compare(n => n==7 ? -12 : checked(2147483645+Math.Max(n,0)), sample);
        new Subject("""
            var p=0;var x=0;
            while(p<n){p++;x-=1073741824;}
            return x;
            """).Compare(n => checked((int)(-1073741824L*Math.Max(n,0))), sample);
        new Subject("""
            var p=0;var x=0;var y=0;
            while(p<n){p++;x+=1073741824;y+=1/(p-p);}
            if(n==3){return y+x;}
            return x+y;
            """).Compare(n =>
            {
                if (n <= 0) return 0;
                if (n != 3) _ = checked(1073741824 * n);
                throw new DivideByZeroException();
            }, sample);
        new Subject("""
            var p=0;var x=0;var y=7;
            while(p<n){p++;var save=x;x=y;y=save;}
            return x;
            """).Compare(n => n>0 && (n&1)==1 ? 7 : 0, sample);
        // The update fails on odd visits. The overwrite discards
        // every prior failure when the last visit is even.
        new Subject("""
            var p=0;var x=0;
            while(p<n){p++;if(p%2==1){x=1/(n-n);}else{x=p;}}
            return x;
            """).Compare(n => n<=0 ? 0 : n%2==0 ? n : throw new DivideByZeroException(), sample);
        VariableUpdates();
        NestedLoops();
        LoopExamples();
        CheckObservation(delayed, unused);
        CheckLimits(delayed);
        Console.WriteLine($"PASS {checks} loop field, delayed demand, failure order and quota checks");
    }

    private static void CheckObservation(Subject delayed, Subject unused)
    {
        var trace = ScalarRunner.TraceChecked(delayed.Plan, 13);
        var adds = trace.Events.Where(e => e.Function != "main" && e.Operation == "Add").ToArray();
        Check(!trace.Truncated && adds.Length == 26 && adds.GroupBy(a => a.Iteration).All(g => g.Count() == 2),
            "the trace still executes both original updates per visit");
        var app = new ApplicationLog(true);
        Check(delayed.Runner.RunObserved([13], app).Equals(52) && !app.Truncated &&
              app.Events.Count(e => e.Operation == "Add" && e.Method != "Updates.main") == 26 &&
              app.Activations.Count(a => a.Iteration.HasValue) == 13, "retained trace");
        var noDivide = ScalarRunner.Trace(unused.Plan, 13);
        Check(noDivide.Events.All(e => e.Operation != "Div") && noDivide.Failure == null, "discarded field");
        var log = new ApplicationLog(true);
        Check(unused.Runner.RunObserved([13], log).Equals(13) && log.Events.All(e => e.Operation != "Div"),
            "unselected fields stay dormant with a recording");
        var meter = new CheckedWorkMeter(new(100000, 13, 64));
        Check(delayed.Runner.RunChecked([13], default, null, meter).Equals(52) &&
            meter.Used.Iterations == 13 && meter.Used.Slots > 13, "original frame charges");
        var shortMeter = new CheckedWorkMeter(meter.Used with { Slots = meter.Used.Slots - 1 });
        try { delayed.Runner.RunChecked([13], default, null, shortMeter); }
        catch (CheckedWorkLimitException) { checks++; return; }
        throw new Exception("Omitted a frame charge");
    }

    private static void CheckLimits(Subject subject)
    {
        foreach (var (mode, run) in subject.Runs)
        {
            Check(run(5, default, new(5)).Equals(20), mode+" exact quota");
            bool stopped = false;
            try { run(5, default, new(4)); }
            catch (IterationLimitException e) { stopped = e.Limit == 4; }
            Check(stopped, mode+" short quota");
            using var stop = new CancellationTokenSource();
            bool canceled = false;
            try
            {
                run(5, stop.Token, new(observe: e =>
                {
                    if (e is { Phase: IterationPhase.Visit, Visits: 4 }) stop.Cancel();
                }));
            }
            catch (OperationCanceledException e) { canceled = e.CancellationToken == stop.Token; }
            Check(canceled && run(5, default, new(5)).Equals(20), mode+" cancellation and next invocation");
        }
    }

    // Sample live data during the last visit, before a deferred result is
    // demanded. This measures reachability rather than total allocation.
    internal static void Measure()
    {
        const int visits = 8192;
        long maximum = 0;
        foreach (var (code, factor) in new[] { (Counters, 2), (Delayed, 4), (Discarded, 1) })
        {
            var subject = new Subject(code);
            foreach (var (mode, run) in subject.Runs)
            {
                long sample = 0;
                var options = new IterationOptions(visits, e =>
                {
                    if (e is { Phase: IterationPhase.Visit, Visits: visits }) sample = GC.GetTotalMemory(true);
                });
                run(27, default, options);
                long baseline = GC.GetTotalMemory(true);
                Check(run(visits, default, options).Equals(factor*visits), mode+" result");
                Check(sample > 0 && sample - baseline < 4*1024*1024, $"{mode} retained {sample-baseline} bytes");
                maximum = Math.Max(maximum, sample-baseline);
            }
        }
        PageTotals();
        Console.WriteLine($"PASS 21 live-set samples at {visits} visits, max growth {maximum} bytes");
    }
}
