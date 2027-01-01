// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CallSafetyChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static void Test()
    {
        const string calls = """
            namespace Cases;
            private int RequirePositive(int x) requires (x>0) { return x; }
            private int Pick(bool used,int x) { return if(used){x}else{7}; }
            private int Raw(int x,int y) { return x/y; }
            private int Bound(int x) { return if(x<1){1}else{x}; }
            public int Twice(int x){return Raw(x,2)+Raw(x,2);}
            public int Lazy(bool use,int x){return Pick(use,Raw(1,x))+Pick(false,Raw(2,0));}
            public int Early(int x){return Pick(false,1/0)+Pick(true,1/x);}
            public int Derived(int x){return 1/Bound(x);}
            public int Nested(int x){return Bound(0)/Bound(Bound(x));}
            public int Forward(int x){return 1/RequirePositive(x);}
            public int Guard(int x){return if(x>0){Forward(x)}else{2};}
            public int Both(int x){return Raw(1,x)+RequirePositive(x);}
            public int Producer(int x){return Raw(1/x,0);}
            public int Same(int x){return Raw(x,1)+Raw(1,x);}
            public int TwiceFail(int x){return Raw(1,x)+Raw(2,x);}
            public int Unused(int x){return Pick(false,RequirePositive(x));}
            public int Shared(int x){var d=Raw(2,x);return d+d;}
            public int Alias(bool yes,int x,int y){return if(yes){Test(x,x)}else{Test(x,y)};}
            private int Test(int x,int y){return if(x==y){0}else{1/y};}
            public int Reject(bool yes,int x){return if(yes){x*x}else{0};}
            public serial int Ordered(int x){var a=if(x==0){1}else{1/x};return 2/x;}
            public int FailedActual(int x){return Pick(true,2)+Pick(true,1/x);}
            public int Nullary(){return Raw(1,0);}
            """;
        static SourceText Fixture(string name) => new(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "../../../../TotalityCases", name)), name);
        var source = new GivePackage([Fixture("Division.gv"), Fixture("Analysis/Ratios.gv"), new(calls,"Cases.gv")]);
        var model = EntryPackage.Read(source.Model.Write());
        var bytes = model.Write();
        SafetyRange all = new(int.MinValue, int.MaxValue), bit = new(0, 1), small = new(-3,3);
        int reports = 0, points = 0, unknowns = 0;
        static BigInteger Volume(ImmutableArray<SafetyRange> box) =>
            box.Aggregate(BigInteger.One, (n, r) => n * ((long)r.High - r.Low + 1));
        static bool Has(SafetyRange r, int n) => r.Low <= n && n <= r.High;

        CallSafetyReport Verify(string name, params SafetyRange[] domain)
        {
            var report = GiveCallSafety.Analyze(model, name, [.. domain]);
            Check(report.UnknownReason == null && report.Domain.SequenceEqual(domain), name + " " + report.UnknownReason);
            var root = model.Analyze(name);
            var runner = new EntryRunner(model.Link([name], [])[name], (_, _) => throw new Exception());
            BigInteger volume = 0;
            for (int i = 0; i < report.Cover.Length; i++)
            {
                var p = report.Cover[i];
                volume += Volume(p.Box);
                Check(p.Box.Length == domain.Length && p.Box.Zip(domain).All(t =>
                    t.First.Low <= t.First.High && Has(t.Second,t.First.Low) && Has(t.Second,t.First.High)), "containment");
                Check(report.Cover.Take(i).All(q => q.Box.Zip(p.Box).Any(t =>
                    t.First.High < t.Second.Low || t.Second.High < t.First.Low)), "overlap");
                var method = report.Cases[p.RootCase];
                Check(method.Method == name && (method.Result != null) == (p.Witness == null), "root");
                if (p.Witness is { } w)
                {
                    Check(method.Fault?.Failure == w.Failure && w.Inputs.SequenceEqual(p.Box.Select(r => r.Low)), "witness");
                    var f = method.Fault!;
                    Check(report.Cases[f.Case].Checks.Any(c => c.Slot == f.Slot && c.Failure == w.Failure), "origin");
                    Compare([.. w.Inputs]);
                }
            }
            Check(volume == Volume(report.Domain), "incomplete");
            Check(report.Verdict == (report.Cover.Any(p => p.Witness != null) ?
                SafetyVerdict.Witness : SafetyVerdict.Proved), "verdict");
            Sample(0, new int[domain.Length]);
            reports++;
            return report;

            void Sample(int axis, int[] point)
            {
                if (axis == point.Length) { Compare(point); return; }
                foreach (int n in new[] { int.MinValue, int.MinValue+1, -3,-2,-1,0,1,2,3,int.MaxValue })
                    if (Has(domain[axis],n)) { point[axis] = n; Sample(axis+1, point); }
            }

            void Compare(int[] point)
            {
                var leaf = report.Cover.Single(p => p.Box.Zip(point).All(t => Has(t.First,t.Second)));
                var expected = report.Cases[leaf.RootCase];
                object[] arguments = [.. point.Select((x,i) => root.Inputs[i] == "bool" ? (object)(x==1) : x)];
                foreach (bool reference in new[] { true, false })
                {
                    try
                    {
                        int n = (int)(reference ? runner.RunChecked(arguments) : runner.Run(arguments));
                        Check(expected.Result is { } r && Has(r,n), "result " + name);
                    }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure)
                    {
                        Check(leaf.Witness?.Failure == failure, "failure " + name);
                    }
                }
                points++;
            }
        }

        foreach (string entry in new[] { "Division.Raw","Division.Nonzero","Division.Exact","Division.OrZero",
            "Ratios.Local","Ratios.Almost","Ratios.Forward","Ratios.Ignore","Ratios.Positive" })
            Verify(entry, all, all);
        Verify("Division.Demand", bit, all, all);
        var shifted = Verify("Ratios.Offset", all, all);
        Check(shifted.Cover.Any(p => p.Witness?.Inputs is [_, int.MinValue]) &&
            shifted.Cover.Any(p => p.Witness?.Inputs is [int.MinValue, 0]), "distinct offset failures");
        var twice = Verify("Cases.Twice", all);
        Check(twice.Cases[twice.Cover.Single().RootCase].Calls is [var first, var second] &&
            first.Slot != second.Slot && first.Case == second.Case && twice.Cases.Length == 2, "summary reuse");
        var lazy = Verify("Cases.Lazy", bit, all);
        var off = lazy.Cases[lazy.Cover.Single(p => p.Box[0].High == 0).RootCase];
        Check(off.Calls is [var left, var right] && left.Case == right.Case &&
            lazy.Cases[left.Case].Demands is [{ Index: 0 }], "ignored producer");
        Verify("Cases.Early", all);
        Verify("Cases.Nested", all);
        var derived = Verify("Cases.Derived", all);
        Check(derived.Verdict == SafetyVerdict.Proved &&
            derived.Cases.Where(c => c.Method == "Cases.Bound").All(c => c.Result?.Low >= 1), "postcondition");
        var forward = Verify("Cases.Forward", all);
        Check(forward.Verdict == SafetyVerdict.Witness &&
            forward.Cases.Any(c => c.Method == "Cases.RequirePositive" && c.Fault?.Failure == ScalarFailure.Contract) &&
            forward.Cases.Where(c => c.Method == "Cases.Forward" && c.Fault != null)
                .All(c => c.Checks.All(k => k.Operation != "Div")), "caller obligation");
        Check(Verify("Cases.Guard", all).Verdict == SafetyVerdict.Proved, "caller guard");
        var both = Verify("Cases.Both", new SafetyRange(0,0));
        Check(both.Cases[both.Cover.Single().RootCase].Calls.Length == 2 &&
            both.Cover.Single().Witness?.Failure == ScalarFailure.DivisionByZero &&
            both.Cases.Any(c => c.Fault?.Failure == ScalarFailure.Contract), "strict siblings");
        var producer = Verify("Cases.Producer", all);
        var blocked = producer.Cases[producer.Cover.Single(p => p.Box[0].Low == 0).RootCase];
        Check(producer.Cases[blocked.Fault!.Case].Method == "Cases.Producer" &&
            producer.Cases[blocked.Calls.Single().Case].Checks.IsEmpty, "argument origin");
        Verify("Cases.Same", small);
        Verify("Cases.TwiceFail", all);
        Verify("Cases.Unused", all);
        Verify("Cases.Shared", all);
        Verify("Cases.Nullary");
        Verify("Cases.Ordered", all);
        Check(Verify("Cases.FailedActual", all).Verdict == SafetyVerdict.Witness, "failed actual after cache hit");
        Check(Verify("Cases.Alias", bit, small, small).Verdict == SafetyVerdict.Witness, "formal alias leakage");

        void Unknown(string entry, ImmutableArray<SafetyRange> domain, int fuel = 50000)
        {
            Check(GiveCallSafety.Analyze(model, entry, domain, fuel) is
                { Verdict: SafetyVerdict.Unknown, UnknownReason: not null, Cases.IsEmpty: true, Cover.IsEmpty: true },
                "expected unknown " + entry);
            unknowns++;
        }
        Unknown("Cases.Raw", [all, all]);
        Unknown("Cases.Reject", [new(0,0),all]);
        Unknown("Cases.Lazy", [all,all]);
        Unknown("Cases.Forward", [new(1,0)]);
        Unknown("Cases.Forward", default);
        Unknown("Cases.Forward", []);
        Unknown("Cases.Forward", [all], 0);
        Unknown("Division.Demand", [bit,all,all], 100);
        Unknown("Cases.Lazy", [bit,all], 500001);
        var edited = new GivePackage([new(calls.Replace("if(x<1){1}", "if(x<1){0}"),"Cases.gv")],source);
        Check(GiveCallSafety.Analyze(edited.Model,"Cases.Derived",[all]).Verdict == SafetyVerdict.Witness &&
            GiveCallSafety.Analyze(source.Model,"Cases.Derived",[all]).Verdict == SafetyVerdict.Proved, "callee edit");
        // Reusing one case per level proves the output without expanding a
        // binary tree. A failing parent would have to replay that entire tree.
        const int levels = 18;
        var dag = new GivePackage([new("namespace Diamond; private int F0(int x){return x;}" +
            string.Concat(Enumerable.Range(1, levels).Select(i =>
                $"private int F{i}(int x){{return F{i-1}(x)+F{i-1}(x);}}")) +
            $"public int Good(int x){{return F{levels}(x);}} public int Bad(int x){{return F{levels}(x)/0;}}")]).Model;
        var proof = GiveCallSafety.Analyze(dag, "Diamond.Good", [new(0,1)], 2000);
        Check(proof.Verdict == SafetyVerdict.Proved && proof.Cases.Length == levels + 2 &&
            proof.Cases[proof.Cover.Single().RootCase].Result == new SafetyRange(0, 1 << levels), "bounded DAG");
        Check(GiveCallSafety.Analyze(dag, "Diamond.Bad", [new(0,1)], 500000) is
            { Verdict: SafetyVerdict.Unknown, Cover.IsEmpty: true, Cases.IsEmpty: true }, "expanded replay budget");
        unknowns++;
        var checkedRunner = new EntryRunner(model.Link(["Division.Demand"], [])["Division.Demand"],
            (_, _) => throw new Exception());
        foreach (int fuel in new[] { 0, 50, 100, 250, 500, 1000, 50000 })
        {
            var r = GiveCallSafety.Analyze(model, "Division.Demand", [bit, all, all], fuel);
            Check(r is { Verdict: SafetyVerdict.Unknown, Cover.IsEmpty: true, Cases.IsEmpty: true } or
                { Verdict: SafetyVerdict.Witness }, "partial result");
            Check((int)checkedRunner.RunChecked([false, int.MinValue, -1]) == 7, "dormant after analysis");
            bool overflow = false;
            try { checkedRunner.RunChecked([true, int.MinValue, -1]); }
            catch (OverflowException) { overflow = true; }
            Check(overflow, "lost runtime failure");
        }
        Check(model.Write().SequenceEqual(bytes), "changed package");
        Console.WriteLine($"PASS {reports} call reports, {points} checked and prepared inputs, {unknowns} unknown controls");
    }
}
