// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RecoveryChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Retained observation: " + message);
    }

    private static EntryPackage Package(string code)
    {
        var app = new GivePackage([new("namespace Decode;\n" + code, "Decode.gv")]).Model;
        var rebuilt = EntryPackage.Read(app.Write());
        Check(app.Version == EntryPackage.RecoverySchema && app.Write().SequenceEqual(rebuilt.Write()), "unstable package");
        return rebuilt;
    }

    internal static void Run()
    {
        int[] values = [-1,0,1,2,int.MaxValue];
        BlockChecks.Compare("return Attempt(n+1).error;", values, n => n == int.MaxValue ? 1 : 0);
        BlockChecks.Compare("return Attempt(24/n).error;", values, n => n == 0 ? 2 : 0);
        BlockChecks.Compare("return Attempt((int)1[n]).error;", values, n => n is < 0 or > 31 ? 3 : 0);
        BlockChecks.Compare("return Attempt(Require(n>0,n)).error;", values, n => n <= 0 ? 4 : 0);
        BlockChecks.Compare("return Attempt((char)n).error;", [-1,0,0xd800,0xe000,0x110000],
            n => n is >= 0 and <= 0x10ffff and not (>= 0xd800 and <= 0xdfff) ? 0 : 5);
        BlockChecks.Compare("var attempt=Attempt(24/n);return attempt.error*100 + attempt.value;", values,
            n => n == 0 ? 200 : 24/n);
        BlockChecks.Compare("return Recover(80/n, 14/(n-1));", values, n => n == 0 ? -14 : 80/n);
        BlockChecks.Compare("return Recover(Recover(90/n,n+1),-1);", values, n => n == 0 ? 1 : 90/n);
        BlockChecks.Compare("return Optional(n!=0,60/n).value;", values, n => n == 0 ? 0 : 60/n);
        BlockChecks.Compare("var saved=10/n;var value=Recover(saved,12);return value+saved;", values,
            n => n == 0 ? typeof(DivideByZeroException) : 20/n);
        BlockChecks.Compare("var test=Attempt(Require(n!=0,n));return test.error + 5/n;", values,
            n => n == 0 ? typeof(DivideByZeroException) : 5/n);
        BlockChecks.Compare("return UnwrapValue(Attempt(6/n));", values, n => n==0 ? -2 : 6/n,
            definitions:"int UnwrapValue(IntResult x){return if(x.ok!=0){x.value}else{0-x.error};}");
        BlockChecks.Compare("""
            var t=0;
            foreach(var c in "AB"){
                var read=(int x)=> Recover((int)c/x,3);
                t=t+read(n);
            }
            return t;
            """, values, n => n == 0 ? 6 : 65/n + 66/n);
        BlockChecks.Compare("""
            var pair=Item(8/n,1/0);
            return Recover(pair.amount,9);
            """, values, n => n == 0 ? 9 : 8/n,
            definitions:"record Item { int amount; int other; }");
        BlockChecks.Compare("""
            var f=Price(n);
            return Attempt(f.value).error;
            """, values, n => n <= 0 ? 4 : 0,
            definitions:"record Price { int value; requires Positive; } bool Positive(int value){return value>0;}");
        Boundaries();
        Linked();
        Quotas();
        Console.WriteLine("PASS retained and linked scalar recovery, optional demand, five failure kinds, aliases, host isolation and quotas");
    }

    private static void Boundaries()
    {
        const string prefix = "read int Load(); ordered log int Write(int n); ";
        const string body = """
            public int main(int n) {
                var rate = Load();
                var before = Write(1);
                var result = Attempt(60 / rate);
                var picked = Recover(60 / rate, -3);
                var after = Write(result.error);
                return picked + result.value;
            }
            """;
        var load = new HostBinding(new("host.Decode.Load", [], "int", Effect.Read));
        var write = new HostBinding(new("host.Decode.Write", ["int"], "int", Effect.Ordered, "log"), "log");
        var linked = Package(prefix+body).Link(["Decode.main"],[load,write])["Decode.main"];
        foreach (bool proof in new[] { false,true })
        foreach (int value in new[] {0,2})
        {
            int calls = 0;
            var writes = new List<int>();
            var runner = new EntryRunner(linked,(hook,args) => {
                if (hook.Contract.Name.EndsWith(".Load",StringComparison.Ordinal)) {calls++; return value;}
                int n = (int)args[0]; writes.Add(n); return n;
            });
            object actual = proof ? runner.Run([0]) : runner.RunChecked([0]);
            Check(actual.Equals(value==0 ? -3 : 60) && calls==1 && writes.SequenceEqual([1,value==0 ? 2 : 0]),
                $"observed read or ordered prefix {actual}/{calls}/{string.Join(',',writes)}");
        }
        foreach (var expression in new[] {
            "Recover(rate,8)", "Attempt(rate).error", "Attempt(rate).value", "Recover(1/0 + rate,8)",
            "Recover(rate + 1/0,8)", "Recover(Recover(rate,9),10)", "Read(rate)", "Optional(true,rate).value"
        })
        {
            string text = "read int Load(); public int main(){var rate=Load();return " + expression +
                ";} int Read(int n){return Recover(n,9);}";
            var route = Package(text).Link(["Decode.main"],[load])["Decode.main"];
            foreach (bool proof in new[] { false,true })
            foreach (var refusal in new Exception[] {new OverflowException("host"), new InvalidDataException("host"),
                new OperationCanceledException(), new IOException("host"),
                new CompositionException("Read","Decode",0,new InvalidDataException("host"))})
            {
                int calls = 0;
                var runner = new EntryRunner(route,(_,_)=> {calls++;throw refusal;});
                try { _ = proof ? runner.Run([]) : runner.RunChecked([]); }
                catch (Exception actual) when (ReferenceEquals(actual,refusal) && calls==1) { continue; }
                throw new Exception("Caught a host failure as data: " + expression);
            }
        }
        foreach (string expression in new[] { "Recover(5,rate)", "Optional(false,rate).value" })
        {
            var route = Package("read int Load(); public int main(){var rate=Load();return " + expression + ";}")
                .Link(["Decode.main"],[load])["Decode.main"];
            var runner = new EntryRunner(route,(_,_)=>throw new Exception("Eager dormant read"),null,0,0);
            int expected = expression.StartsWith("Recover",StringComparison.Ordinal) ? 5 : 0;
            Check(runner.Run([]).Equals(expected) && runner.RunChecked([]).Equals(expected), "unused fallback");
        }
    }

    // A composition adds stage metadata to a scalar fault. Preserve it for an
    // escaping error and still classify the underlying checked operation.
    private static void Linked()
    {
        var parse = new ScalarPlan(Plan.Create([
            new(1,Form.Argument,"Parameter","text",[],[],[],Literal:0),
            new(2,Form.Apply,"Unhex","bytes",[1],[],[])
        ],2));
        var count = new ScalarPlan(Plan.Create([
            new(1,Form.Argument,"Parameter","bytes",[],[],[],Literal:0),
            new(2,Form.Apply,"ByteCount","int",[1],[],[])
        ],2));
        var walk = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
            "int main(string s){var n=0;foreach(var c in s){n=n+1;}return n;}", "Count.gv"))).Scalar!;
        var parts = ScalarComposition.Create([new("Decode",parse),new("Length",count),new("Walk",walk)],
            [new("Read",["Decode","Length"]),new("Count",["Walk"])]);
        var input = new Activity(1,Form.Argument,"Parameter","text",[],[],[],Literal:0);
        var read = new Activity(2,Form.Apply,"scalar.Read","int",[1],[],[]);
        var original = Plan.Create([input,read],2);
        var status = Plan.Create([input,read,new(3,Form.Apply,"FailureCode","int",[2],[],[])],3);
        var handled = Plan.Create([input,read,new(3,Form.Constant,"Const","int",[],[],[],Literal:-1),
            new(4,Form.Apply,"Recover","int",[2,3],[],[])],4);
        var observed = Plan.Create([input,read with { Name="scalar.Count" },
            new(3,Form.Apply,"FailureCode","int",[2],[],[])],3);
        var app = new EntryPackage([new("Hex.Original",original),new("Hex.Status",status),
            new("Hex.Handled",handled),new("Hex.Observed",observed)],
            ["Hex.Original","Hex.Status","Hex.Handled","Hex.Observed"],library:parts);
        var routes = EntryPackage.Read(app.Write()).Link(app.Exports,[]);
        foreach (bool proof in new[] { false,true })
        {
            object Run(string route,string input)
            {
                var runner = new EntryRunner(routes["Hex."+route],(_,_)=>throw new Exception("unexpected host"));
                return proof ? runner.Run([input]) : runner.RunChecked([input]);
            }
            Check(Run("Status","00ee").Equals(0) && Run("Handled","00ee").Equals(2),"linked success");
            Check(Run("Status","0g").Equals(5) && Run("Handled","0g").Equals(-1),"linked failure");
            var linked = new EntryRunner(routes["Hex.Observed"],(_,_)=>throw new Exception("unexpected host"));
            var host = new InvalidDataException("observer");
            var options = new IterationOptions(observe:e=> { if (e.Phase==IterationPhase.Visit) throw host; });
            try
            {
                _ = proof ? linked.Run(["a"],default,options) : linked.RunChecked(["a"],default,options);
                throw new Exception("Linked observer was handled as data");
            }
            catch (CompositionException e) when (ReferenceEquals(e.InnerException,host)) { }
            try { Run("Original","0g"); throw new Exception("lost unhandled composition failure"); }
            catch (CompositionException e) when (e.Entry=="Read" && e.Part=="Decode" && e.Ordinal==0 &&
                                                   e.InnerException is InvalidDataException) { }
        }
    }

    private static void Quotas()
    {
        const string program = """
            int WalkTotal(int n) {
                var t=0;
                for(var i=0;i<n;i++){t=t+1;}
                return t;
            }
            public int main(int n) { return Recover(WalkTotal(n),-1); }
            """;
        var route = Package(program).Link(["Decode.main"],[])["Decode.main"];
        foreach (bool proof in new[] { false,true })
        {
            object Evaluate(int calls, IterationOptions? options=null, CancellationToken token=default)
            {
                var runner = new EntryRunner(route, (_,_) => throw new Exception("host"), null, 65536, calls);
                return proof ? runner.Run([3],token,options) : runner.RunChecked([3],token,options);
            }
            Check(Evaluate(1,new(3)).Equals(3), "quota at limit");
            try { Evaluate(0); throw new Exception("Recovered call limit"); }
            catch (EntryCallLimitException) { }
            try { Evaluate(1,new(2)); throw new Exception("Recovered iteration limit"); }
            catch (IterationLimitException) { }
            var host = new OverflowException("iteration observer");
            try
            {
                Evaluate(1,new(observe:e=> { if(e.Phase==IterationPhase.Visit) throw host; }));
                throw new Exception("Recovered observer");
            }
            catch (OverflowException error) when (ReferenceEquals(error,host)) { }
            using var stop = new CancellationTokenSource();
            try
            {
                Evaluate(1,new(observe:e=> { if(e.Phase==IterationPhase.Visit) stop.Cancel(); }),stop.Token);
                throw new Exception("Recovered cancellation");
            }
            catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        }
    }
}
