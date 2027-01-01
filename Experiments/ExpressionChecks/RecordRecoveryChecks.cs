// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RecordRecoveryChecks
{
    private const string Main = "Client.main";
    private const string Pair = "private record Pair{int a;int b;}";
    private const string Get = Pair + "private Pair Get(int n){return Pair(7,8/n);}";
    private const string Handlers = "private int Good(Pair p){return p.a+p.b;}private int Bad(int e){return -10-e;}";

    public static void Run()
    {
        // Inputs 0 and 2 distinguish a failed second field from a successful
        // record. Plain projection stays lazy. Recovery chooses a whole row.
        Expect("return Get(n).a;", 7, 7);
        const string step = Pair + "private Pair Step(Pair p,int i){return p;}";
        Expect("return Fold(n,Pair(1,2),Step).a;", 1, 1, step);
        Expect("return Attempt(Fold(n,Pair(1,8/n),Step)).error;", 2, 0, step);
        Expect("return Recover(Get(n),Pair(42,2/(n-2))).a;", 42, 7);
        Expect("return Recover(Get(n),Pair(42,1/0)).a;", ScalarFailure.DivisionByZero, 7);
        Expect("var r=Attempt(Get(n));return 10*r.ok+r.error;", 2, 10);
        Expect("return Attempt(Get(n)).value.a;", ScalarFailure.Contract, 7);
        Expect("return Recover(Attempt(Get(n)).value,Pair(8,9)).a;", 8, 7);
        Expect("var r=Attempt(Get(n));return if(n==0){7}else{r.value.a};", 7, 7, serial: true);
        Expect("return Resolve(Attempt(Get(n)),Good,Bad);", -12, 11, Get + Handlers);
        Expect("return Inspect(Try(n));", -2, 7, Get +
            "private PairResult Try(int n){return Attempt(Get(n));}" +
            "private int Inspect(PairResult r){return if(r.ok){r.value.a}else{0-r.error};}");

        // Matching field names and offsets alone never create a result gate.
        Expect("return Third(0,9,Get(n)).value.a;", 7, 7, Get +
            "private record Third{int ok;int error;Pair value;}");

        // First failure follows declaration order, and a handled occurrence
        // cannot change what another use of the original expression sees.
        Expect("return Attempt(Pair(2147483647+n,1/0)).error;", 2, 1);
        Expect("return Attempt(Pair(1/0,2147483647+n)).error;", 2, 2);
        Expect("return Attempt(Recover(Get(n),Pair(4,2147483647+1))).error;", 1, 0);
        Expect("var x=Get(n);var p=Recover(x,Pair(5,6));return p.a+x.b;", ScalarFailure.DivisionByZero, 11);
        Expect("var t=1/n;return Attempt(Get(n)).error;", ScalarFailure.DivisionByZero, 0, serial: true);
        Expect("var t=1/n;return Recover(Get(n),Pair(8,9)).a;", ScalarFailure.DivisionByZero, 7, serial: true);
        Expect("var r=Attempt(Get(n));return r.error;", 2, 0, serial: true);

        const string box = Get + "private record Box{Pair inner;int extra;}";
        Expect("var t=Attempt(Box(Get(n),7));return if(t.ok){t.value.inner.b}else{t.error};", 2, 4, box);
        Expect("var r=Attempt(Get(n));return Attempt(Box(r.value,9)).error;", 4, 0, box);
        Expect("return Recover(Box(Get(n),1),Box(Pair(0,0),17)).extra;", 17, 1, box);
        const string price = "private record Price{int x;requires Valid;}private bool Valid(int x){return x>0;}";
        Expect("return Attempt(Price(n)).error;", 4, 0, price);
        Expect("return Recover(Price(n),Price(9)).x;", 9, 2, price);
        Expect("var p=Attempt(Box(Price(n),7));return if(p.ok){p.value.x}else{p.error};", 4, 7,
            price + "private record Box{Price inner;int x;}");
        Expect("var r=Attempt(Blob(Byte(n),CodePoint(90/n)));" +
            "return if(r.ok){ByteAt(r.value.buf,0)+Length(r.value.title)}else{r.error};", 2, 3,
            "private record Blob{bytes buf;text title;}");
        Expect("var r=Attempt(Mix(true,100L,Byte(n),SplitLines(\"a\"),CodePoint(90/n)));" +
            "return if(r.ok){Count(r.value.l)}else{r.error};", 2, 1,
            "private record Mix{bool flag;long v;bytes b;lines l;text s;}");

        Expect("var r=Attempt(Get(n));var f=(int i)=>if(r.ok){r.value.a+i}else{r.error};return f(1);", 2, 8);
        Expect("var r=Attempt(Get(n));var sum=0;for(int i=0;i<2;i++){sum+=if(r.ok){r.value.a}else{r.error};}return sum;", 4, 14);
        Expect("var r=Attempt(Get(n));var value=r.value;var sum=0;for(int i=0;i<2;i++){sum+=value.a;}return sum;",
            ScalarFailure.Contract, 14);
        Expect("var r=Attempt(Get(n));var s=0;for(int i=0;i<n;i++){s+=r.value.a;}return s;", 0, 14);
        Expect("var s=0;for(int i=0;i<2;i++){s+=Recover(Get(i+n),Pair(3,9)).a;}return s;", 10, 14);
        Publication();
        Rejections();
        FieldDemand();
        HostBoundary();
    }

    private static void Expect(string body, object zero, object two, string declarations = Get, bool serial = false)
    {
        string Source(string owner, string name) => $"namespace {owner};{declarations}public " +
            (serial ? "serial " : "") + $"int {name}(int n){{{body}}}";
        SourceText local = new(Source("Client", "main"), "Client.gv");
        SourceText lib = new(Source("Lib", "Run"), "Lib.gv");
        SourceText app = new("namespace Client;import Lib;public int main(int n){return Run(n);}", "Client.gv");
        var wire = GiveModule.Create("Lib", [lib]).Write();
        var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        Scalar("local scalar", DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)));
        Scalar("linked scalar", pin.Link(SyntaxTree.ParseGiveText(app)));

        var source = new GivePackage([app, lib], entries: [Main]).Model.Write();
        var linked = new GivePackage([app], modules: [pin], entries: [Main]).Model.Write();
        if (!source.SequenceEqual(linked)) throw new Exception("Source and pinned plans disagree for " + body);
        Retained("imported", linked);
        Retained("local", new GivePackage([local], entries: [Main]).Model.Write());

        void Scalar(string path, GiveBinding binding)
        {
            var plan = Replay(binding);
            Check(path, (n, guided) => guided ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n));
        }

        void Retained(string path, byte[] bytes)
        {
            var runner = Runner(bytes);
            Check(path, (n, guided) => guided ? runner.Run([n]) : runner.RunChecked([n]));
        }

        void Check(string path, Func<int, bool, object> run)
        {
            foreach (bool guided in new[] { false, true })
            foreach (var (n, expected) in new[] { (0, zero), (2, two) })
            {
                object actual;
                try { actual = run(n, guided); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { actual = fault; }
                if (!expected.Equals(actual))
                    throw new Exception($"{path} guided={guided} at {n} expected {expected}, got {actual} for {local.Text}");
            }
        }
    }

    private static ScalarPlan Replay(GiveBinding binding)
    {
        var analysis = binding.Plan();
        if (analysis.Scalar == null) throw new Exception(string.Join("\n", analysis.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
    }

    private static EntryRunner Runner(byte[] bytes) =>
        new(EntryPackage.Read(bytes).Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));

    private static void Publication()
    {
        SourceText file = new("namespace Client;public record Reply{bytes first;bytes second;text label;}" +
            "public Reply main(int n){var b=Byte(n);return Recover(Reply(b,b,CodePoint(90/n))," +
            "Reply(Byte(3),Byte(4),\"fallback\"));}", "Client.gv");
        var plan = Replay(DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)));
        var runner = Runner(new GivePackage([file], recordEntries: [Main]).Model.Write());
        foreach (bool guided in new[] { false, true })
        foreach (int n in new[] { 0, 2 })
        {
            Verify(guided ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n), n);
            Verify(guided ? runner.Run([n]) : runner.RunChecked([n]), n);
        }

        static void Verify(object result, int n)
        {
            var fields = ((PublishedRecord)result).Fields;
            var first = (byte[])fields["first"];
            var second = (byte[])fields["second"];
            if (first.Length != 1 || first[0] != (n == 0 ? 3 : 2) ||
                !fields["label"].Equals(n == 0 ? "fallback" : "-")) throw new Exception("Partial record publication");
            first[0] = 99;
            if (second.Length != 1 || second[0] != (n == 0 ? 4 : 2)) throw new Exception("Aliased byte fields");
        }
    }

    private static void Rejections()
    {
        void Invalid(string expression, string extra = "", string code = "MS5108")
        {
            var file = Client(Get + extra + "public int main(int n){return " + expression + ";}");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (analysis.Scalar != null || !analysis.Diagnostics.Any(d => d.Code == code))
                throw new Exception("Unexpected scalar diagnostic for " + expression);
            Reject(file, code);
        }
        Invalid("Optional(false,Get(n)).hasValue");
        Invalid("Recover(Get(n),Copy(0,1)).a", "private record Copy{int a;int b;}");
        Invalid("Attempt(Get(n)).error", "private record PairResult{int a;}");
        Invalid("Attempt(Attempt(Get(n))).error");
        Invalid("Attempt(Utf8(\"abc\")[..]).error");
        Invalid("Resolve(Attempt(Get(n)),Bad,Bad)", Handlers, "GV2013");

        // Scalar publication can expose the implicit result. Retained wires
        // require a declared public record, even with a public payload type.
        var result = Client("public record Item{int a;int b;}public ItemResult main(int n){return Attempt(Item(7,8/n));}");
        var plan = Replay(DataCompiler.BindGive(SyntaxTree.ParseGiveText(result)));
        if (ScalarRunner.Run(plan, 0) is not PublishedResult { Error: 2, Value: null } ||
            ScalarRunner.RunChecked(plan, 2) is not PublishedResult { Error: 0, Value: PublishedRecord })
            throw new Exception("Broken scalar record result");
        Reject(result, "GV4011");
        Reject(result, "GV4011", record: true);

        const string host = "ordered log int Put(int n);" + Pair + "private int Save(int n){return Put(n);}";
        foreach (string body in new[] {
            "return Attempt(Pair(7,Put(n))).error;",
            "return Recover(Pair(7,Save(n)),Pair(0,0)).a;",
            "var f=(int x)=>Save(x);return Recover(Pair(7,8),Pair(0,f(n))).a;"
        })
            Reject(Client(host + "public int main(int n){" + body + "}"), "GV4003");
    }

    private static SourceText Client(string source) => new("namespace Client;" + source, "Client.gv");

    private static void Reject(SourceText file, string code, bool record = false)
    {
        try
        {
            _ = record ? new GivePackage([file], recordEntries: [Main]) : new GivePackage([file], entries: [Main]);
        }
        catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected {code} for {file.Text}");
    }

    // A product observes fields in declaration order. A visit budget of zero
    // distinguishes skipping an unneeded suffix from hiding its failure.
    private static void FieldDemand()
    {
        const string walk = "private record Box{int x;Pair value;}" +
            "private int Walk(int k){var sum=0;for(int i=0;i<k;i++){sum+=i;}return sum;}";
        foreach (var (expression, zero, two, visitsAtZero) in new[] {
            ("Attempt(Pair(8/n,Walk(3))).error", 2, 0, 0),
            ("Attempt(Box(8/n,Pair(Walk(3),1))).error", 2, 0, 0),
            ("Recover(Pair(8/n,Walk(3)),Pair(9,0)).a", 9, 4, 0),
            ("Attempt(Recover(Pair(1/0,0),Pair(8/n,Walk(3)))).error", 2, 0, 0),
            ("Attempt(Pair(Walk(3),8/n)).error", 2, 0, 3)
        })
        {
            var file = Client(Pair + walk + "public int main(int n){return " + expression + ";}");
            var scalar = Replay(DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)));
            var runner = Runner(new GivePackage([file], entries: [Main]).Model.Write());
            foreach (bool guided in new[] { false, true })
            {
                Check("scalar", (n, q) => guided
                    ? ScalarRunner.Run(scalar, n, default, q) : ScalarRunner.RunChecked(scalar, n, default, q));
                Check("retained", (n, q) => guided ? runner.Run([n], default, q) : runner.RunChecked([n], default, q));
            }

            void Check(string path, Func<int, IterationOptions, object> run)
            {
                foreach (var (n, value, visits) in new[] { (0, zero, visitsAtZero), (2, two, 3) })
                foreach (int limit in new[] { 0, 3 })
                {
                    int seen = 0;
                    var quota = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                    object actual;
                    try { actual = run(n, quota); }
                    catch (IterationLimitException e) when (e.Limit == limit && visits > limit && seen == limit) { continue; }
                    if (visits > limit || seen != visits || !actual.Equals(value))
                        throw new Exception($"{path} {expression} at {n}, limit {limit} returned {actual} after {seen} visits");
                }
            }
        }
    }

    private static void HostBoundary()
    {
        // A later lazy field can lose demand. An ordered obligation remains,
        // as does a host failure inside an already demanded field.
        var read = new HostBinding(new("host.Client.Load", [], "int", Effect.Read));
        var ordered = new HostBinding(new("host.Client.Load", [], "int", Effect.Ordered, "log"), "log");
        foreach (var (binding, expression, zero, two, callsAtZero, callsAtTwo) in new[] {
            (read, "Attempt(Pair(8/n,rate)).error", 2, 0, 0, 1),
            (ordered, "Attempt(Pair(8/n,rate)).error", 2, 0, 1, 1),
            (read, "Recover(Pair(8/n+rate,7),Pair(0,0)).a", 0, 45, 1, 1),
            (read, "Recover(Pair(7,8/n),Pair(4,rate)).a", 4, 7, 1, 0),
            (read, "Attempt(Pair(rate,rate)).value.a", 41, 41, 1, 1)
        })
        {
            string mode = binding == ordered ? "ordered log" : "read";
            var file = Client(mode + " int Load();" + Pair + "public int main(int n){var rate=Load();return " + expression + ";}");
            var bytes = new GivePackage([file], entries: [Main]).Model.Write();
            var route = EntryPackage.Read(bytes).Link([Main], [binding])[Main];
            foreach (bool guided in new[] { false, true })
            foreach (var (n, expected, demand) in new[] { (0, zero, callsAtZero), (2, two, callsAtTwo) })
            {
                object Run(EntryRunner runner) => guided ? runner.Run([n]) : runner.RunChecked([n]);
                int calls = 0;
                var success = new EntryRunner(route, (_, _) => { calls++; return 41; });
                if (!Run(success).Equals(expected) || calls != demand)
                    throw new Exception($"Incorrect {mode} demand for {expression} at {n}");

                foreach (var refusal in new Exception[] {
                    new OverflowException(), new InvalidDataException(), new OperationCanceledException()
                })
                {
                    calls = 0;
                    var runner = new EntryRunner(route, (_, _) => { calls++; throw refusal; });
                    try
                    {
                        if (Run(runner).Equals(expected) && calls == 0 && demand == 0) continue;
                    }
                    catch (Exception e) when (ReferenceEquals(e, refusal) && calls == 1 && demand == 1) { continue; }
                    throw new Exception($"Incorrect {mode} failure handling for {expression} at {n}");
                }
            }
        }
    }
}
