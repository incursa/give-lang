// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LambdaChecks
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception("Local functions: " + reason);
    }

    static void Reject(Action operation, string reason, string? code = null)
    {
        try { operation(); }
        catch (InvalidDataException e) when (code == null || e.Message.Contains(code)) { return; }
        throw new Exception("Accepted " + reason);
    }

    public static void Run()
    {
        HostCalls();
        Captures();
        Import();
        InvalidCases();
        Robustness();
        Console.WriteLine("PASS lexical lambdas, fresh calls, captures, guards, order, loop bindings and type diagnostics");
    }

    private static void HostCalls()
    {
        var source = new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LocalFees.gv")), "LocalFees.gv");
        var built = new GivePackage([source]);
        var package = EntryPackage.Read(built.Model.Write());
        string[] entries = ["Local.Shared", "Local.Fresh", "Local.Explicit", "Local.Own", "Local.PerOrder", "Local.PerItem",
            "Local.Recorded", "Local.Posted", "Local.Versions", "Local.Required"];
        HostBinding read = new(new("host.Local.Fee", [], "int", Effect.Read));
        HostBinding write = new(new("host.Local.Write", ["int"], "int", Effect.Ordered, "audit"), "audit");
        Reject(() => package.Link([.. entries], [read]), "missing write authority");
        Reject(() => package.Link([.. entries], [write]), "missing read authority");
        Require(package.Exports.Order().SequenceEqual(entries.Order()), "a private function became a route");
        var linked = package.Link([.. entries], [read, write]);
        foreach (bool guided in new[] { false, true })
        {
            int reads = 0;
            var log = new List<int>();
            bool fail = false;
            object Hook(HostBinding binding, object[] args)
            {
                if (binding.Contract.Name == "host.Local.Fee")
                {
                    Require(args.Length == 0, "invalid read");
                    reads++;
                    if (fail) throw new IOException("read");
                    return reads;
                }
                Require(binding.Contract.Name == "host.Local.Write", "invalid write");
                int value = (int)args.Single();
                log.Add(value);
                if (fail && value > 0) throw new IOException("write");
                return value;
            }
            var runners = entries.ToDictionary(key => key[6..], key => new EntryRunner(linked[key], Hook));
            object Run(string name, int n, CancellationToken token = default) => guided
                ? runners[name].Run([n], token) : runners[name].RunChecked([n], token);
            void Check(string name, int n, int expected, int calls, params int[] values)
            {
                reads = 0;
                log.Clear();
                var result = Run(name, n);
                Require(result.Equals(expected) && reads == calls && log.SequenceEqual(values),
                    $"{name}({n}) gave {result}, {reads} reads and [{string.Join(", ", log)}]");
            }
            fail = true;
            foreach (string name in runners.Keys.Where(name => name != "Recorded")) Check(name, 0, 0, 0);
            Check("PerOrder", 1, 0, 0);
            try { Run("Shared", 1); throw new Exception("lost failing read"); }
            catch (IOException e) when (e.Message == "read" && reads == 1) { }
            try { Run("Recorded", 4); throw new Exception("lost failing write"); }
            catch (IOException e) when (e.Message == "write" && log.SequenceEqual([-1, 4])) { }
            fail = false;
            Check("Shared", 10, 22, 1);
            Require(Run("Shared", 10).Equals(24) && reads == 2, "reused previous request");
            Check("Fresh", 10, 23, 2);
            Check("Explicit", 10, 23, 2);
            Check("Own", 10, 46, 2);
            Check("PerOrder", 3, 2, 1);
            Check("PerItem", 1_000_000, 6, 2);
            Check("Posted", -1, 0, 0);
            Check("Posted", 3, 8, 1, 3, 3);
            Check("Versions", 5, 4, 2);
            Check("Required", 9, 9, 1);
            Check("Recorded", -1, -1, 0, -1, -2);
            Check("Recorded", 0, 0, 0, -1, 1, -2);
            Check("Recorded", 8, 8, 0, -1, 8, 9, -2);
            log.Clear();
            try { Run("Recorded", 1, new CancellationToken(true)); throw new Exception("ignored cancellation"); }
            catch (OperationCanceledException) when (log.Count == 0) { }
            try { Run("Recorded", int.MaxValue); throw new Exception("lost fault"); }
            catch (OverflowException) when (log.SequenceEqual([-1, int.MaxValue])) { }
        }
        int concurrent = 0;
        var shared = new EntryRunner(linked["Local.Shared"], (_, _) => { Interlocked.Increment(ref concurrent); return 1; });
        Parallel.For(0, 128, n => Require((n % 2 == 0 ? shared.Run([n]) : shared.RunChecked([n]))
            .Equals(n == 0 ? 0 : 2 * n + 2), "invocation frames overlap"));
        Require(concurrent == 127, "cross-invocation producer sharing");
    }

    private static void Captures()
    {
        void Test(string body, int n, object expected, string prefix = "", string result = "int")
        {
            string source = $"{prefix} {result} main(int n){{{body}}}";
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Local.gv")));
            if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception(source + "\n" + string.Join(" ", analysis.Diagnostics));
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            var package = EntryPackage.Read(new GivePackage([new SourceText($"namespace Pure; {prefix} public {result} main(int n){{{body}}}", "Pure.gv")]).Model.Write());
            var runner = new EntryRunner(package.Link(["Pure.main"], [])["Pure.main"], (_, _) => throw new Exception("host"));
            foreach (bool guided in new[] { false, true })
            {
                var one = guided ? ScalarRunner.Run(scalar, n) : ScalarRunner.RunChecked(scalar, n);
                var two = guided ? runner.Run([n]) : runner.RunChecked([n]);
                Require(one.Equals(expected) && two.Equals(expected), $"{source}: {one} / {two} vs {expected}");
            }
        }
        Test("var f=()=>n;return f();", 7, 7);
        Test("var b=Utf8(\"é\");var copy=Retain(b[..]);var f=()=>ByteCount(copy);return f();", 0, 2);
        Test("var x=2;var first=()=>x;x=n;var both=()=>first()*10+x;return both();", 9, 29);
        Test("var x=3;var bump=()=>{var y=x;y=y+1;return y;};return bump()+bump()+x;", 0, 11);
        Test("var f=()=>{var ignored=1/n;return 5;};return f();", 0, 5);
        Test("var v=Cell(n,1/0);var f=()=>v.live;return f();", 4, 4, "record Cell {int live;int unused;}");
        Test("var v=Cell(n,1/0);var f=(Cell x)=>x.live;return f(v);", 4, 4, "record Cell {int live;int unused;}");
        Test("var x=2;var snapshot=()=>x;x=n;return snapshot()*10+x;", 9, 29);
        Test("var x=2;var snapshot=()=>x;{var x2=snapshot();x=x2+n;}return snapshot()*10+x;", 9, 31);
        Test("var f=(int x)=>{if(x==0){return 10;}return 24/x;}; return f(n)+1;", 0, 11);
        Test("var f=()=>{if(n>0){return Widen(n);}return 4;};return f();", 2, 2L, result:"long");
        Test("var f=()=>{if(n==0){return 1;}return Widen(n);};return f();", 0, 1L, result:"long");
        Test("var f=()=>{var k=1;{k=n+k;}return k;};return f();", 5, 6);
        Test("var f=(int x)=>{var g=(int y)=>{return x+y+n;};return g(2);};return f(3);", 5, 10);
        Test("""
            var saved=5;
            var fee=()=>{return saved;};
            saved=8;
            var total=0;
            for(var i=0;i<n;i++){
                var charge=(int price)=>{if(i==1){return fee();}return price+i;};
                {total=total+charge(saved);}
                if(i==3){break;}
            }
            return total;
            """, 3, 23);
        Test("""
            var search=(int limit)=>{
                var total=0;
                for(var i=0;i<limit;i++){
                    for(var j=0;j<i;j++){
                        if (j==1) {return Widen(total);}
                        total=total+n;
                    }
                }
                return 0;
            };
            return search(4)+1;
            """, 3, 7L, result:"long");
        Test("""
            var answer=0;
            if(n>0){var f=()=>{return n+2;};answer=f();}
            else{var f=()=>{return n-2;};answer=f();}
            return answer;
            """, -4, -6);
        Test("var f=(int x)=>x;return f(n);", 7, 7);
        Test("""
            var letters=Utf8("abcd");
            var value=0;
            var index=0;
            foreach(var b in letters[1..]){
                var weigh=(int x)=>x*(index+1);
                var accumulate=()=>value+weigh(b);
                value=accumulate();
                index=index+1;
                if(index==n){break;}
            }
            return value;
            """, 2, 296);
        Test("""
            var x=n;
            var original=()=>x;
            {var before=x;x=before+2;}
            var total=0;
            for(var i=0;i<2;i++){
                var combine=()=>original()+x+total+i;
                total=combine();
            }
            return total;
            """, 4, 21);
        Test("""
            var format=(int x)=>$"{x+1}!";
            return $"#{format(n)}";
            """, 4, "#5!", result:"string");
        Test("""
            var data=Utf8("abc");
            var endpoint=(int shift)=>n+shift;
            return data[0..endpoint(1)][^1];
            """, 1, 98);
        Test("var f=(int x)=>n+x;var g=(int y)=>f(y)+n;return g(1);", 7, 15);
        Test("var f=(int value)=>n;return f(1/n);", 0, 0);
        Test("var f=()=>1/n;return if(n==0){8}else{f()};", 0, 8);
        Test("var f=(bool flag)=>flag && 3/n>0;return f(n!=0);", 0, false, result: "bool");
        Test("var f=(long x)=>x-Widen(n);return f(Widen(10));", 3, 7L, result: "long");
        Test("var f=(string s)=>s+FormatInt(n);return f(\"a\");", 2, "a2", result: "string");
        Test("var f=(int x)=>Cell(x);var g=(Cell c)=>c.v;return g(f(n));", 4, 4, "record Cell {int v;}");
        Test("var f=()=>Lambda0(n);return f();", 4, 5, "int Lambda0(int value){return value+1;}");
        Test("var total=5;var old=()=>total;for(var i=0;i<n;i++){total=total+old();}return total;", 3, 20);
        Test("var total=0;for(var i=0;i<n;i++){var next=()=>i;total=total+next();}return total;", 3, 3);
        Test("if(n>0){var f=()=>n;return f();}else{var g=()=>0;return g();}", 6, 6);
        Test("return Cell(n).Read();", 9, 9, """
            record Cell {int v; private operation int Get(){return self.v;}
                operation int Read(){var get=()=>self.Get();return get();}}
            """);
    }

    private static void Import()
    {
        static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new SourceText(source, "Link.gv"));
        foreach (bool scoped in new[] {false, true})
        {
            string code = (scoped ? "namespace Rates; public " : "") +
                "int Charge(int n){var baseFee=Unit();var add=(int x)=>x+baseFee;return add(n);}" +
                (scoped ? "private " : "") + "int Unit(){return 5;}";
            byte[] packed = GiveModule.Create("Rates", Parse(code)).Write();
            string pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(packed));
            GiveModule module = GiveModule.Read(packed, pin);
            Require(module.Write().SequenceEqual(packed), "module bytes changed");
            byte[] updated = GiveModule.Create("Rates", Parse(code.Replace("x+baseFee","x-baseFee"))).Write();
            Reject(() => GiveModule.Read(updated, pin), "stale local body pin");
            string client = (scoped ? "namespace Walk; import Rates; public " : "") +
                "int main(int n){var add=(int x)=>x+1;return add(Charge(n));}" +
                (scoped ? "int Unit(){return 88;} int Lambda0(){return 44;}" : "");
            var tree = Parse(client);
            var linked = module.Link(tree).Plan();
            var plan = linked.Scalar ?? throw new Exception(string.Join("\n", linked.Diagnostics));
            Require(ScalarRunner.Run(plan, 2).Equals(8) && ScalarRunner.RunChecked(plan, 2).Equals(8), "module scope");
            if (!scoped) continue;
            var package = new GivePackage([tree.SourceText], modules: [module]).Model;
            Require(package.Exports.SequenceEqual(["Walk.main"]), "import granted a local route");
            var runner = new EntryRunner(package.Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception());
            Require(runner.Run([2]).Equals(8) && runner.RunChecked([2]).Equals(8), "scoped module capture");
            Reject(() => new GivePackage([new SourceText(client.Replace("Charge(n)", "Rates.Lambda0(n)"), "Hidden.gv")],
                modules: [module]), "import of synthetic body");
        }
        Console.WriteLine("PASS pinned local function bodies, stale pin and private scope on both import paths");
    }

    private static void Robustness()
    {
        string code = """
            int main(int n) {
                var fee=2;
                var cost=(int count, bool sale)=>{
                    var adjust=(int amount)=>if(sale){amount-fee}else{amount};
                    {if(count<=0){return 0;}}
                    return adjust(n*count);
                };
                return cost(n, true);
            }
            int Sibling(int p){return p;}
            """;
        int edits = 0;
        for (int i=0;i<code.Length;i++)
        foreach (var edit in new[]{code[..i],code.Remove(i,1),code.Insert(i,"=>")})
        {
            var tree = SyntaxTree.ParseGiveText(new SourceText(edit,"Editing.gv"));
            Require(tree.ToFullString()==edit && tree.Root.DescendantNodes().All(n=>
                n.Span.Start>=0 && n.Span.End<=edit.Length), "Lost source at " + i);
            _=EditorModel.Create(tree);
            _=DataCompiler.BindGive(tree);
            edits++;
        }

        // An arrow can lead back into the block grammar at every level.
        string large = "int main(int n){" + string.Concat(Enumerable.Repeat("var f=()=>{",16384)) +
            "return n;" + string.Concat(Enumerable.Repeat("};return f();",16384)) +
            "} int Sibling(int n){return n;}";
        var nested = SyntaxTree.ParseGiveText(new SourceText(large,"Deep.gv"));
        Require(nested.Diagnostics.IsEmpty && nested.Root.Functions.Last().Name.Text=="Sibling" &&
            nested.Root.DescendantNodes().OfType<LambdaSyntax>().Count()==16384, "lost lambda or sibling");
        string Linear(int count) => "namespace Local;public int main(int n){" +
            string.Concat(Enumerable.Range(0,count).Select(i=>$"var x{i}=n+{i};"))+
            "var add=()=>{var sum=0;" +string.Concat(Enumerable.Range(0,count).Select(i=>$"sum=sum+x{i};"))+
            "return sum;};return add();}";
        var limit = new GivePackage([new SourceText(Linear(32),"Limit.gv")]).Model;
        var route = new EntryRunner(limit.Link(["Local.main"],[])["Local.main"],(_,_)=>throw new Exception());
        Require(route.Run([1]).Equals(528),"32 lexical inputs");
        var wider = new GivePackage([new SourceText(Linear(33),"Limit.gv")]).Model;
        var reopened = EntryPackage.Read(wider.Write());
        var lifted = new EntryRunner(reopened.Link(["Local.main"],[])["Local.main"],(_,_)=>throw new Exception());
        Require(lifted.RunChecked([1]).Equals(561),"33 lexical inputs");
        var cascade = "namespace Local; read int Fee();public int main(int n){var f0=()=>Fee();" +
            string.Concat(Enumerable.Range(1,36).Select(i=>$"var f{i}=()=>f{i-1}()+f{i-1}();")) +
            "return f36();}";
        Reject(()=>new GivePackage([new SourceText(cascade,"Deep.gv")]).Model.Write(),"overlarge host expansion","GV2039");
        Console.WriteLine($"PASS {edits} lambda edits, deep recovery, capture arity, bounded repeated host calls");
    }

    private static void InvalidCases()
    {
        foreach (var (body, code) in new (string, string?)[] {
            ("var f=()=>n;return f;", "GV2037"),
            ("var x=1;var f=()=>{x=x+1;return x;};return n;", "GV2043"),
            ("var x=1;var f=()=>{x=3;return x;};return n;", "GV2043"),
            ("var f=()=>{if(n>0){return n;}};return n;", "GV2040"),
            ("var f=()=>{if(n>0){return false;}return n;};return n;", "MS5109"),
            ("{var f=()=>n;}return f();", "MS5106"),
            ("for(var i=0;i<n;i++){var f=()=>{break;return 1;};}return n;", "GV2042"),
            ("for(var i=0;i<n;i++){var f=()=>{continue;return 1;};}return n;", "GV2042"),
            ("var f=(int n)=>n;return f(1);", "GV2036"),
            ("var v=3;var f=()=>{var v=1;return 2;};return f();", "MS5104"),
            ("var f=()=>{var g=(int n)=>n;return 0;};return n;", "GV2036"),
            ("var f=()=>{var f=1;return f;};return n;", "MS5104"),
            ("var f=(int x,int x)=>x;return n;", "MS5104"),
            ("var f=(view x)=>0;return n;", "GV2038"),
            ("var b=Utf8(\"a\");var v=b[..];var f=()=>ByteCount(v);return n;", "GV2038"),
            ("var b=Utf8(\"a\");var f=()=>b[..];return n;", "GV2038"),
            ("var b=Utf8(\"a\");var f=()=>{return b[..];};return n;", "GV2038"),
            ("var f=(x)=>x;return n;", "GV2036"),
            ("var f=(int x)= >x;return n;", "GV2036"),
            ("var f=()=>missing;return n;", "MS5105"),
            ("var f=(int x)=>f(x);return n;", null),
            ("var f=()=>g();var g=()=>n;return f();", null),
            ("var f=()=>n;return f(1);", null),
            ("var f=(bool ok)=>ok;return f(n);", null),
            ("var f=()=>n;return Lambda0();", null),
            ("var f=(int x)=>x;return x;", "MS5105"),
            ("var f=()=>n;var f=()=>3;return n;", "MS5104"),
            ("if(n>0){var f=()=>n;return f();}else{return f();}", null)
        })
            Reject(() => new GivePackage([new SourceText($"namespace Local; public int main(int n){{{body}}}", "Invalid.gv")]), body, code);
    }
}
