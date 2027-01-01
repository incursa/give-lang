// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Give.Compiler;
using Give.Computation;
using Give.MapExecution;

public static class Adversaries
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        const string main = "Caller.main";
        static SourceText File(string body) => new("namespace Caller;\n" + body + "\n", "Caller.gv");
        EntryPackage Compile(string label, string body)
        {
            var bytes = new GivePackage([File(body)]).Model.Write();
            var model = EntryPackage.Read(bytes);
            Check(model.Exports is [main] && model.Write().SequenceEqual(bytes), label + " public surface or replay");
            return model;
        }

        void Expect(string label, string body, params (int Input, object Expected)[] cases)
        {
            var model = Compile(label, body);
            var runner = new EntryRunner(model.Link([main], [])[main], (_, _) => throw new Exception("Unexpected host"));
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(File(body)));
            if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception(label + " scalar " + string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            foreach (var (n, expected) in cases)
            foreach (bool prepared in new[] { false, true })
            foreach (bool scalar in new[] { false, true })
            {
                object value;
                try
                {
                    value = scalar
                        ? prepared ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n)
                        : prepared ? runner.Run([n]) : runner.RunChecked([n]);
                }
                catch (Exception e) when (ScalarRunner.Classify(e) != null) { value = e.GetType(); }
                Check(value.Equals(expected), $"{label}({n}) scalar={scalar} prepared={prepared} expected {expected}, got {value}");
            }
        }

        // Pin the packages for older source syntax. Both apparent keywords are
        // ordinary type names in Build, including in its parameter list.
        void Legacy(string body, string digest, int expected)
        {
            var model = Compile("legacy", body);
            Check(Convert.ToHexStringLower(SHA256.HashData(model.Write())) == digest, body);
            var runner = new EntryRunner(model.Link([main], [])[main], (_, _) => throw new Exception("Unexpected host"));
            Check(runner.RunChecked([4]).Equals(expected) && runner.Run([4]).Equals(expected), body);
        }
        Legacy("""
            private record mut {int x;} private record void {int y;}
            private void Build(mut arg){return void(arg.x+1);}
            public int main(int n){return Build(mut(n)).y;}
            """, "c8d9c726047f292a7c88c8e4c4d440b523080431322bcf66eead024de3268cd0", 5);
        Legacy("""
            private int mut(int x){return x+1;}
            private int void(int n){return mut(n)+1;}
            public int main(int n){return void(mut(n));}
            """, "df78d8536865a9607ece5f1968715740a0fd18b4bb43986112fab0508f96429e", 7);
        Legacy("""
            private record Box {int mut; operation int void(int n){return self.mut+n;}}
            public int main(int void){var mut=Box(void); return mut.void(3);}
            """, "66f5282916bc2466bde91cf116634167db6ed93e4bbbbc11b41c23fcd0785287", 7);
        Legacy("""
            private record void {int mut;}
            private void Pick(void mut){return mut;}
            public int main(int n){var copy=Pick(void(n)); return copy.mut+4;}
            """, "23f2b66530e23cf9ccf97f75fe4c39f26fda86d4f07800ad02fdde442fa36cf9", 8);

        const string counters = """
            private record Counter {
                int x;
                mut operation void Bump(int n) { self=Counter(self.x+n); }
                operation void CopyTo(mut Counter dst) {
                    dst=Counter(dst.x+1);
                    dst=Counter(10*self.x+dst.x);
                }
                operation int Read() { return self.x; }
            }
            private void Add(mut Counter c, int n) { c=Counter(c.x+n); }
            private void Relay(int n, mut Counter c) { Add(mut c,n); }

            """;
        // Repeating the target as both ordinary arguments must preserve
        // two snapshots of the initial value across the first assignment.
        Expect("repeated actual", counters + """
            private void Blend(Counter left, mut Counter dst, Counter right) {
                dst=Counter(dst.x+1);
                dst=Counter(left.x+10*dst.x+100*right.x);
            }
            public int main(int n) {
                var c=Counter(n);
                var original=c;
                var captured=()=>c.x;
                Blend(c,mut c,c);
                var middle=c;
                mut c.Bump(original.x);
                return 1000000*original.x+100000*captured()+100*middle.x+c.x;
            }
            """, (1,1112222), (2,2223434));

        Expect("receiver snapshots", counters + """
            public int main(int n) {
                var a=Counter(n);
                var b=a;
                a.CopyTo(mut a);
                a.CopyTo(mut b);
                Relay(n,mut a);
                return 1000*a.x+b.x;
            }
            """, (1,13122), (2,25233));

        const string frozen = counters + """
            private const Counter Seed=Counter(6);
            private Counter Build() { var x=Seed; Relay(1,mut x); return x; }
            private const Counter Saved=Build();

            """;
        Expect("constant copies", frozen + """
            public int main(int n) {
                var c=Saved;
                mut c.Bump(n);
                return 100*Seed.x+10*Saved.x+c.x;
            }
            """, (2,679), (-7,670));

        const string ints = "private void Inc(mut int x){x=x+1;}\n";
        Expect("contextual names", ints + """
            public int main(int n) {
                var mut=n;
                var void=mut;
                Inc(mut mut);
                if (n>0) { Inc(mut void); }
                return 10*mut+void;
            }
            """, (2,33), (-1,-1));

        // Each lambda can replace a local copy. Neither copy aliases the
        // outer slot, which is changed after the closure was made.
        Expect("lambda local", counters + """
            public int main(int n) {
                var c=Counter(n);
                var f=()=>{
                    var inner=c;
                    mut inner.Bump(c.x);
                    return inner.x*10+c.x;
                };
                mut c.Bump(1);
                return f()*10+c.x;
            }
            """, (4,845), (-2,-421));
        Expect("nested lambda local", ints + """
            public int main(int n) {
                var f=(int x)=>{
                    var y=x;
                    var g=()=>{var z=y; Inc(mut z); return z;};
                    return g()+y;
                };
                return f(n);
            }
            """, (4,9), (-1,-1));

        Expect("primitive and array", ints + """
            private void Grow(mut int[] xs, int[] old) {
                xs=Append(xs,Count(old));
                xs=ReplaceAt(xs,0,old[0]+Count(old));
            }
            public int main(int n) {
                var x=n;
                Inc(mut x);
                var xs=Append(int[](),x);
                var old=xs;
                Grow(mut xs,xs);
                return 100*old[0]+10*xs[0]+xs[1];
            }
            """, (1,231), (4,561), (int.MaxValue,typeof(OverflowException)));

        const string savedArray = """
            private const int[] Codes=Append(int[](),7);
            private void Change(mut int[] xs, int n) { xs=ReplaceAt(xs,0,n); }

            """;
        Expect("frozen array copy", savedArray + """
            public int main(int n) {
                var xs=Codes;
                var old=xs;
                Change(mut xs,n);
                return 100*Codes[0]+10*old[0]+xs[0];
            }
            """, (4,774), (-1,769));

        const string reset = "private void Reset(mut bytes b){b=Byte(5);}\n";
        Expect("retained slice", reset + """
            public int main(int n) {
                var raw=Byte(n);
                var piece=raw[0..1];
                var owned=Retain(piece);
                Reset(mut owned);
                return 10*piece[0]+owned[0];
            }
            """, (2,25), (8,85));

        const string rates = """
            private record Rate { int x; requires Positive; }
            private bool Positive(int x) { return x>0; }
            private void Set(mut Rate rate, int n) { rate=Rate(n); }

            """;
        Expect("validator", rates + """
            public int main(int n) {
                var r=Rate(7);
                var old=r;
                Set(mut r,n);
                return if (n==0) {old.x} else {r.x};
            }
            """, (0,7), (-1,typeof(ContractException)), (5,5));

        Expect("overwritten invalid snapshot", rates + """
            public int main(int n) {
                var r=Rate(1);
                Set(mut r,-1);
                var old=r;
                Set(mut r,2);
                return if (n==0) {r.x} else {old.x};
            }
            """, (0,2), (1,typeof(ContractException)));

        Expect("delayed update", counters + """
            public int main(int n) {
                var c=Counter(3);
                var old=c;
                Add(mut c,1/0);
                return if (n==0) {old.x} else {c.x};
            }
            """, (0,3), (1,typeof(DivideByZeroException)));

        // Ordered calls must still observe the old and replacement values
        // in order, even when neither acknowledgement supplies the result.
        const string mark = "ordered audit int Mark(int n);\n";
        var logged = Compile("ordered snapshots", mark + ints + """
            public int main(int n) {
                var x=n;
                var before=Mark(x);
                Inc(mut x);
                var after=Mark(x);
                return x;
            }
            """);
        var provider = new HostBinding(new("host.Caller.Mark", ["int"], "int", Effect.Ordered, "audit"), "audit");
        var linked = logged.Link([main], [provider])[main];
        foreach (bool prepared in new[] { false, true })
        {
            var seen = new List<int>();
            var service = new EntryRunner(linked, (_, actual) => { seen.Add((int)actual[0]); return 0; });
            var result = prepared ? service.Run([4]) : service.RunChecked([4]);
            Check(result.Equals(5) && seen.SequenceEqual([4,5]), "Ordered update changed the snapshots");
        }

        void Reject(string label, string body)
        {
            try { _ = new GivePackage([File(body)]).Model; }
            catch (InvalidDataException e) when (e.Message.Contains("error ", StringComparison.Ordinal))
            {
                if (!body.StartsWith(mark, StringComparison.Ordinal))
                    Check(!DataCompiler.BindGive(SyntaxTree.ParseGiveText(File(body))).Diagnostics.IsEmpty,
                        "Scalar binder accepted " + label);
                checks++;
                return;
            }
            throw new Exception("Accepted invalid caller " + label + "\n" + body);
        }

        // All positions have the same type and all actuals are writable
        // locals. Only the marker on the second slot can select the target.
        for (int mask=0; mask<8; mask++)
        {
            string Actual(int bit, string name) => (mask & bit) == 0 ? name : "mut " + name;
            string code = $$"""
                private void Write(int a, mut int b, int c) { b=100*a+10*b+c; }
                public int main(int n) {
                    var left=n; var middle=2; var right=3;
                    Write({{Actual(1,"left")}},{{Actual(2,"middle")}},{{Actual(4,"right")}});
                    return 10000*left+10*middle+right;
                }
                """;
            if (mask == 2) Expect("target position", code, (1,11233), (4,44233));
            else Reject($"marker mask {mask}", code);
        }

        static string Main(string statements) => "public int main(int n){" + statements + "return n;}";
        const string local = "var c=Counter(n);";
        foreach (string bad in new[]
        {
            "Add(c,1);", "var z=n; Add(mut c,mut z);", "Relay(2,c);", "c.Bump(1);", "mut c.Read();",
            "c.CopyTo(c);", "mut c.CopyTo(mut c);", "mut c.CopyTo(c);",
            "Add(mut Counter(0),1);", "mut Counter(n).Bump(1);", "Add(mut c.x,1);",
            "var value=Add(mut c,1);", "var hidden=Add(c,1);", "var hidden=c.Bump(1);",
            "var f=()=>Add(c,1);", "var f=()=>{Add(mut c,1); return c.x;};",
            "var f=(Counter x)=>{Add(mut x,1); return x.x;};",
            "if(false){Add(c,1);}", "if(false){c.Bump(1);}"
        }) Reject(bad, counters + Main(local + bad));

        Reject("nested update in receiver", counters + ints +
            "public int main(int n){var c=Counter(1);var k=n;mut c.Bump(Inc(mut k));return 10*c.x+k;}");
        Reject("unselected nested update", counters + ints +
            "public int main(int n){var c=Counter(1);var k=n;mut c.Bump(if(false){Inc(mut k)}else{1});return 10*c.x+k;}");
        Reject("nested update in helper", counters + ints +
            Main(local + "var k=n; Add(mut c,Inc(mut k));"));
        Reject("captured outer lambda local", ints +
            Main("var f=()=>{var y=n;var g=()=>{Inc(mut y);return y;};return g();};"));
        Reject("local function marker", Main("var x=n;var f=(int y)=>y+1; f(mut x);"));
        Reject("forwarded ordinary parameter", ints +
            "private void Copy(mut int x,int y){Inc(mut y);x=y;}" + Main("var x=n; Copy(mut x,x);"));
        Reject("static marker", "private static class Ops {int Id(int x){return x;}}" +
            Main("var x=n; Ops.Id(mut x);"));
        Reject("two receiver targets", "private record C {int x; mut operation void Set(mut int y){self=C(y);}}" + Main(""));
        Reject("ordinary parameter", ints + Main("Inc(mut n);"));
        Reject("loop variable", ints + Main("for(var i=0;i<3;i++){Inc(mut i);}"));
        Reject("scalar field", counters + ints + Main(local + "Inc(mut c.x);"));
        Reject("same shape, wrong type", counters +
            "private record Alternate {int x;}" + Main("var a=Alternate(n); Add(mut a,1);"));
        Reject("direct assignment from update", ints + Main("var i=n; i=Inc(mut i);"));
        Reject("frozen array", savedArray + Main("Change(mut Codes,n);"));
        Reject("array element", ints + Main("var xs=Append(int[](),n); Inc(mut xs[0]);"));
        Reject("borrowed view", reset + Main("var raw=Byte(n);var v=raw[0..1];Reset(mut v);"));
        Reject("constant argument", frozen + Main("Add(mut Saved,1);"));
        Reject("constant receiver", frozen + Main("mut Seed.Bump(n);"));
        Reject("captured receiver", counters + Main(local + "var f=()=>{mut c.Bump(1);return c.x;};"));
        Reject("unmarked local invocation", counters +
            Main(local + "var f=(Counter x)=>{Add(x,1);return x.x;};var value=f(c);"));
        Reject("read-only self", counters.Replace("return self.x;", "mut self.Bump(1);return self.x;") + Main(""));
        Reject("read-only alias", counters +
            "private int Hidden(Counter x){Add(mut x,1);return x.x;}" + Main(""));
        Reject("two targets", "private void Set(mut int x,mut int y){x=y;}" + Main(""));
        Reject("callback step", """
            private void Step(mut int x, int i){x=x+i;}
            public int main(int n){return Fold(n,0,Step);}
            """);
        Reject("ordinary helper", "private int Id(int x){return x;}" + Main("var x=n; Id(mut x);"));
        Reject("ordinary receiver", counters + Main(local + "var x=n; c.Read(mut x);"));
        Reject("deferred temporary", counters + Main(local + "var read=()=>c; Add(mut read(),1);"));
        Reject("validator as updater", """
            private record C { bool x; requires Valid; }
            private void Valid(mut bool x) { x=true; }
            public int main(int n) { var c=C(true);return if(c.x){n}else{0}; }
            """);
        Reject("ordered constant", mark + ints + """
            private int Init() { var x=1; Inc(mut x); var posted=Mark(x); return x; }
            private const int Saved=Init();
            public int main(int n) { return n+Saved; }
            """);
        Reject("indirect ordered constant", mark + """
            private int Post(int x) { var ack=Mark(x); return x; }
            private void Start(mut int x) { x=Post(x); }
            private int Init() { var x=1; Start(mut x); return x; }
            private const int Saved=Init();
            public int main(int n) { return n+Saved; }
            """);

        // Package files already exclude interfaces. Use a headerless unit
        // to exercise a real dispatch slot with the same lowered signature.
        static GiveBinding Override(string implementation) => DataCompiler.BindGive(SyntaxTree.ParseGiveText(
            new SourceText("""
                interface Amount { operation Self Plus(int n); }
                record C implements Amount { int x; override Plus=Add; }
                int main(int n){var c=C(n);return c.Plus(3).x;}

                """ + implementation, "Dispatch.gv")));
        Check(Override("C Add(C c,int n){return C(c.x+n);}").Diagnostics.IsEmpty, "ordinary dispatch");
        Check(Override("void Add(mut C c,int n){c=C(c.x+n);}").Diagnostics.Any(d => d.Code == "GV2012"),
            "Writable helper became a dispatch implementation");

        // A writable parameter cannot become a retained service input.
        try
        {
            _ = new GivePackage([File("public void Inc(mut int n){n=n+1;}")], entries: ["Caller.Inc"]).Model;
            throw new Exception("Published a writable service parameter");
        }
        catch (InvalidDataException e) when (e.Message.Contains("error ", StringComparison.Ordinal)
            || e.Message.Contains("Caller.Inc", StringComparison.Ordinal))
        {
            checks++;
        }
        return checks;
    }
}
