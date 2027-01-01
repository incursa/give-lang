// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class CallbackChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        void Reject(Action action, string code, string label)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception($"Expected {code} for {label}");
        }

        static SourceText Load(string name) =>
            new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "predicates", name)), name);
        var library = Load("Predicates.gv");
        EntryPackage Reload(GivePackage package)
        {
            byte[] wire = package.Model.Write();
            var result = EntryPackage.Read(wire);
            Check(wire.SequenceEqual(result.Write()), "Changed callback model on read");
            return result;
        }

        // Each assertion supplies a visit count independently of the runner.
        // Pass a smaller limit explicitly to check which outcome wins.
        void Expect(EntryPackage model, string entry, object[] inputs, object expected, int visits, int? limit = null)
        {
            var linked = model.Link([entry], [])[entry];
            Check(linked.Bindings.IsEmpty, "Unexpected host requirement " + entry);
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"));
            foreach (bool prepared in new[] { false, true })
            {
                int count = 0;
                var quota = new IterationOptions(limit ?? visits, e => { if (e.Phase == IterationPhase.Visit) count++; });
                object actual;
                try { actual = prepared ? runner.Run(inputs, default, quota) : runner.RunChecked(inputs, default, quota); }
                catch (IterationLimitException e) when (e.Limit == quota.MaxIterations) { actual = typeof(IterationLimitException); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                Check(actual.Equals(expected) && count == visits,
                    $"{entry}({string.Join(",", inputs)}) prepared={prepared}, " +
                    $"expected {expected} in {visits} visits, got {actual} in {count}");
            }
        }

        // The three nonempty visits happen at build time. The empty constant
        // and published Built entry must spend no visits.
        var rates = Load("RateChecks.gv");
        GivePackage Shipping(int budget) =>
            new([library, rates], budget: new() { Constants = new(Iterations: budget) });
        Reject(() => Shipping(2), "GV2080", "constant quota");
        var shipping = Reload(Shipping(3));
        Expect(shipping, "Shipping.Built", [], true, 0);
        Expect(shipping, "Shipping.Vacuous", [0], true, 0);
        Expect(shipping, "Shipping.ValidRow", [-1], false, 0);
        Expect(shipping, "Shipping.ValidRow", [2], true, 0);
        Expect(shipping, "Shipping.ValidRow", [3], false, 0);
        Expect(shipping, "Shipping.Matches", [6], true, 4);
        Expect(shipping, "Shipping.Matches", [5], false, 4);
        Expect(shipping, "Shipping.Matches", [5], typeof(IterationLimitException), 3, 3);
        Expect(shipping, "Shipping.UntilMiss", [0,0], false, 1);
        Expect(shipping, "Shipping.UntilMiss", [1,0], ScalarFailure.DivisionByZero, 1);
        Expect(shipping, "Shipping.UntilMiss", [1,0], typeof(IterationLimitException), 0, 0);

        const string head = "namespace Test; import Give.Predicates;\n";
        const string main = "public bool main(int n){var xs=Append(Append(int[](),0),1);";
        EntryPackage App(string body, string pre = "")
        {
            var file = new SourceText(head + pre + "\n" + main + body + "}", "Test.gv");
            var model = Reload(new GivePackage([file, library]));
            Check(model.Exports is ["Test.main"], "Published a helper or callable");
            return model;
        }
        void Run(EntryPackage model, int n, object expected, int visits, int? limit = null) =>
            Expect(model, "Test.main", [n], expected, visits, limit);

        // Both the lifted local and the inline closure mention limit. They
        // must receive different producer slots even though the name agrees.
        var snapshot = App("""
            var limit=n;
            var old=(int k)=>k==limit;
            limit=limit+1;
            return ForAll<int>(xs,(int i)=>old(i) || i==limit);
            """);
        Run(snapshot, 0, true, 2);
        Run(snapshot, 1, false, 1);
        Run(snapshot, -1, false, 2);
        var arrays = App("""
            var original=xs;
            var old=(int k)=>xs[k]==k;
            xs=ReplaceAt(xs,1,n);
            return ForAll<int>(xs,(int i)=>old(i) && (i==0 || xs[i]==original[i]+1));
            """);
        Run(arrays, 1, false, 2);
        Run(arrays, 2, true, 2);

        // Importer names collide with every formal, the loop index, the
        // type parameter and a possible synthetic private body name.
        var renamed = App("return ForAll<int>(xs,(int i)=>predicate(i)||i==n);", """
            private bool predicate(int i){return i==0;}
            private int j(int x){return x;}
            private int values(int y){return y;}
            private int T(int x){return x;}
            private int Lambda0(int x){return x;}
            """);
        Run(renamed, 1, true, 2);
        Run(renamed, 0, false, 2);
        var local = App("var predicate=n; var values=n; var j=n; return ForAll<int>(xs,(int i)=>i<values+predicate+j);");
        Run(local, 1, true, 2);
        Run(local, 0, false, 1);

        var nested = App("""
            var bound=(int k)=>k<n;
            return ForAll<int>(xs,(int i)=>ForAll<int>(xs,(int j)=>bound(i+j)));
            """);
        Run(nested, 3, true, 6);
        Run(nested, 1, false, 3);
        Run(nested, 1, typeof(IterationLimitException), 2, 2);
        var mixed = App("""
            var flags=Append(Append(bool[](),true),false);
            return ForAll<int>(xs,(int i)=>ForAll<bool>(flags,(int k)=>flags[k]||xs[i]==n));
            """);
        Run(mixed, 0, false, 6);
        Run(mixed, 1, false, 3);
        var shorter = App("var flags=Append(bool[](),n>0);return ForAll<int>(xs,(int i)=>flags[i]);");
        Run(shorter, 0, false, 1);
        Run(shorter, 1, ScalarFailure.Bounds, 2);
        var sharing = App("""
            var count=0;
            for(var k=0;k<2;k++){count=count+1;}
            return ForAll<int>(xs,(int i)=>i<count);
            """);
        Run(sharing, 0, true, 4);
        Run(sharing, 0, typeof(IterationLimitException), 3, 3);

        var guarded = App("return ForAll<int>(xs,(int i)=>i!=n && 1/(1-i)>0);");
        Run(guarded, 0, false, 1);
        Run(guarded, 1, false, 2);
        Run(guarded, 2, ScalarFailure.DivisionByZero, 2);
        Run(guarded, 2, typeof(IterationLimitException), 1, 1);
        Run(App("var bad=1/0;return ForAll<int>(int[](),(int i)=>i<bad);"), 0, true, 0);
        const string rate = """
            private record Rate {int amount; requires Good;}
            private bool Good(int amount){return amount>0;}
            """;
        var captured = App("var r=Rate(n);return ForAll<int>(xs,(int i)=>i==0 || r.amount>1);", rate);
        Run(captured, 0, ScalarFailure.Contract, 2);
        Run(captured, 0, typeof(IterationLimitException), 1, 1);
        Run(captured, 1, false, 2);
        Run(captured, 3, true, 2);
        var stored = App("var rs=Append(Rate[](),Rate(n));return ForAll<Rate>(rs,(int i)=>rs[i].amount==n);", rate);
        Run(stored, 0, ScalarFailure.Contract, 0);
        Run(stored, 1, true, 1);

        // Callback position and demand are determined by the helper itself.
        const string at = "private bool At<U>(bool(int) p,U[] a,int i){return p(i);}";
        Run(App("return At<int>((int k)=>k==n,xs,n);", at), 2, true, 0);
        Run(App("return Skip<int>(xs,(int k)=>k<1/0);",
            "private bool Skip<U>(U[] a,bool(int) p){return true;}"), 1, true, 0);

        foreach (string invalid in new[]
        {
            "return ForAll<int>(xs,(int n)=>true);",
            "var j=n;return ForAll<int>(xs,(int j)=>true);",
            "return ForAll<int>(xs,(int i)=>ForAll<int>(xs,(int i)=>true));",
            "return ForAll<int>(xs,(long i)=>true);",
            "return ForAll<int>(xs,()=>true);",
            "return ForAll<int>(xs,(int i)=>{return true;});",
            "return ForAll<int>(xs,(int i)=>i);",
            "return ForAll<int>(xs,(int i)=>xs);",
            "return ForAll<int>(xs,true);",
            "return ForAll<int>(xs);",
            "return ForAll<int>((int i)=>true,xs);",
            "return ForAll<int>((int i)=>true,(int j)=>true);",
            "var f=(int i)=>i<n;return ForAll<int>(xs,f);",
            "return InBounds<int>(xs,(int i)=>i>0);",
            "return if(false){ForAll<int>(xs,(int i)=>i)}else{true};"
        }) Reject(() => App(invalid), "GV2036", invalid);
        Reject(() => App("return ForAll<bool>(xs,(int i)=>true);"), "MS3058", "wrong element type");
        Reject(() => App("return ForAll<int>(xs,(int i)=>true) && i==0;"), "MS5105", "index escaped");
        Reject(() => App("return ForAll<int>(xs,(int i)=>true) && Lambda0(0);"), "MS5106", "synthetic name escaped");
        Reject(() => App("var b=Byte(5);var v=b[..];return ForAll<int>(xs,(int i)=>false && v[i]==0);"),
            "GV2038", "borrowed capture in dormant arm");

        // Count both ordinary parameters as well as the lexical inputs.
        // Both lifted functions must preserve the same captured values.
        static string Wide(int count)
        {
            string[] names = [.. Enumerable.Range(0, count).Select(i => "v" + i)];
            return string.Concat(names.Select(v => $"var {v}=n;")) +
                $"return At<int>((int i)=>i<{string.Join("+", names)},xs,0);";
        }
        Run(App(Wide(30), at), 1, true, 0);
        foreach (int count in new[] { 31, 33, 257 })
        {
            var widePredicate = App(Wide(count), at);
            Run(widePredicate, 1, true, 0);
            Run(widePredicate, 0, false, 0);
        }

        // Runtime callbacks may use a granted read or ordered operation.
        // A constant must remain independent of providers.
        const string dormant = "return if(false){ForAll<int>(xs,(int i)=>Report(i))}else{true};";
        const string lifted = "var f=(int k)=>Report(k);return ForAll<int>(xs,(int i)=>f(i));";
        const string entry = "Test.main";
        GivePackage Callback(string body, string pre = "", string effect = "ordered log")
        {
            var host = new SourceText("namespace Other; " + effect +
                " int Say(int n); public bool Report(int n){return Say(n)>0;}", "Other.gv");
            var app = new SourceText(head + "import Other;\n" + pre + main + body + "}", "Test.gv");
            return new GivePackage([app, library, host], entries: [entry]);
        }
        foreach (string effect in new[] { "ordered log", "read" })
            Reject(() => Callback("return Pre;",
                "private const bool Pre=ForAll<int>(Append(int[](),2),(int j)=>Report(j));", effect),
                "GV2015", effect + " constant");
        Reject(() => Callback("return Recover(true,ForAll<int>(xs,(int i)=>Report(i)));"),
            "GV4003", "private traversal");
        Reject(() => Callback("var f=(int k)=>Report(k);return ForAll<int>(xs,(int i)=>Recover(true,f(i)));"),
            "GV4003", "private lifted callback");

        // A verified predicate and an ordered runtime use may coexist, but
        // the runtime call is outside the theorem expression language.
        const string law = """
            public theorem OrdinalRead(int[] c,int i) proves c[i]==i {
                requires ForAll<int>(c,(int j)=>c[j]==j);
                requires InBounds<int>(c,i);
                rewrite forward;
            }
            """;
        var ordinary = Callback(lifted);
        var proved = Callback(lifted, law);
        Check(proved.HasTheorems && proved.Model.Write().SequenceEqual(ordinary.Model.Write()),
            "Proof changed runtime traversal");
        Reject(() => Callback(lifted, law.Replace("c[j]==j", "Report(j)", StringComparison.Ordinal)),
            "GV2111", "host call in a theorem");

        var say = new HostBinding(new("host.Other.Say", ["int"], "int", Effect.Ordered, "log"), "audit");
        var read = new HostBinding(new(say.Contract.Name, ["int"], "int", Effect.Read));
        void CheckCallbacks(HostBinding grant, string effect, GivePackage traversal)
        {
            LinkedEntry LinkCallback(GivePackage build)
            {
                var model = Reload(build);
                Check(model.Exports is [entry], "Published a callback helper");
                Reject(() => model.Link([entry], []), grant.Contract.Name, "missing callback grant");
                if (grant == say)
                {
                    var wrong = say with { Contract = say.Contract with { Resource = "different" } };
                    Reject(() => model.Link([entry], [wrong]), say.Contract.Name, "wrong callback resource");
                }
                Reject(() => model.Link([entry], [grant == say ? read : say]), grant.Contract.Name, "wrong callback effect");
                return model.Link([entry], [grant])[entry];
            }

            // Count visits independently of dispatch. The empty and guarded
            // traversals still require the grant but must never exercise it.
            var skipped = LinkCallback(Callback(dormant, effect: effect));
            var empty = LinkCallback(Callback("return ForAll<int>(int[](),(int i)=>Report(i));", effect: effect));
            var active = LinkCallback(traversal);
            foreach (bool prepared in new[] { false, true })
            {
                var failure = new IOException("Say failed");
                void Visit(LinkedEntry target, object expected, int[] indices, Func<int, CancellationTokenSource, int>? reply = null)
                {
                    using var stop = new CancellationTokenSource();
                    var seen = new List<int>();
                    var runner = new EntryRunner(target, (binding, args) =>
                    {
                        if (binding != grant) throw new Exception("Wrong callback grant");
                        int i = (int)args.Single();
                        seen.Add(i);
                        return reply?.Invoke(i, stop) ?? 1;
                    });
                    int visits = 0;
                    var quota = new IterationOptions(2, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                    object result;
                    try
                    {
                        result = prepared ? runner.Run([0], stop.Token, quota) : runner.RunChecked([0], stop.Token, quota);
                    }
                    catch (IOException error) when (ReferenceEquals(error, failure)) { result = error; }
                    catch (OperationCanceledException error) when (stop.IsCancellationRequested && error.CancellationToken == stop.Token)
                    { result = typeof(OperationCanceledException); }
                    Check(result.Equals(expected) && visits == indices.Length && seen.SequenceEqual(indices),
                        $"{effect} callback prepared={prepared}, result={result}, visits={visits}, calls=[{string.Join(",", seen)}]");
                }
                Visit(skipped, true, []);
                Visit(empty, true, []);
                Visit(active, true, [0,1]);
                Visit(active, false, [0], (_, _) => 0);
                Visit(active, false, [0,1], (i, _) => 1 - i);
                Visit(active, failure, [0], (_, _) => throw failure);
                Visit(active, typeof(OperationCanceledException), [0], (_, stop) => { stop.Cancel(); return 1; });
            }
        }
        CheckCallbacks(say, "ordered log", ordinary);
        CheckCallbacks(read, "read", Callback(lifted, effect: "read"));

        // An ordinary effectful caller may invoke a pure imported callback.
        // A fault during that call must not dispatch the second notification.
        var observer = new SourceText("""
            namespace Audit;
            import Shipping;
            ordered log int Note(int n);
            public bool Observe(int n){
                var before=Note(n);
                var answer=UntilMiss(1,n);
                var after=Note(if(answer){1}else{0});
                return answer;
            }
            """, "Audit.gv");
        const string route = "Audit.Observe";
        var audited = Reload(new GivePackage([observer, rates, library], entries: [route]));
        Reject(() => audited.Link([route], []), "host.Audit.Note", "missing host");
        var provider = new HostBinding(new("host.Audit.Note", ["int"], "int", Effect.Ordered, "log"), "audit");
        var linked = audited.Link([route], [provider])[route];
        foreach (bool prepared in new[] { false, true })
        {
            var calls = new List<int>();
            var runner = new EntryRunner(linked, (binding, args) =>
            {
                if (binding != provider) throw new Exception("Unexpected host");
                calls.Add((int)args[0]);
                return 0;
            });
            object Observe(int n) => prepared ? runner.Run([n]) : runner.RunChecked([n]);
            Check(Observe(1).Equals(false) && calls.SequenceEqual([1,0]), "Ordered callback result");
            calls.Clear();
            try { Observe(0); throw new Exception("Lost callback failure"); }
            catch (DivideByZeroException) { Check(calls.SequenceEqual([0]), "Sent after failed callback"); }
        }
        return checks;
    }
}
