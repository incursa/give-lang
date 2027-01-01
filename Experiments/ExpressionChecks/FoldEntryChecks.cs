// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FoldEntryChecks
{
    private const string Main = "Client.main";
    private const string Step = "private int Step(int s,int i){return s*10+i;}";
    private const string Pair = "private record Pair{int a;int b;}";
    private const string Swap = Pair + "private Pair Step(Pair p,int i){return Pair(p.b,p.a+i);}";
    private const ScalarFailure Bounds = ScalarFailure.Bounds;
    private const ScalarFailure Divide = ScalarFailure.DivisionByZero;

    public static void Run()
    {
        // The second argument of a step is the zero-based index or unsigned
        // octet. Noncommutative steps expose reordering and argument reversal.
        Expect(Step, "return Fold(n,3,Step);", (0, 3), (1, 30), (3, 3012));
        Expect("private int Step(int s,int i){return s*257+i;}", "return FoldBytes(n,0,Step);",
            (Array.Empty<byte>(), 0), (new byte[] { 255, 0 }, 65535), (new byte[] { 0, 255, 1 }, 65536));
        Expect(Step, "var data=Byte(n);var old=data;data=ReplaceByte(data,0,2);" +
            "return FoldBytes(old,0,Step)*10+FoldBytes(data,0,Step);", (0, 2), (255, 2552));
        Expect(Step, "return Fold(n,1,Step)+FoldBytes(Byte(n),2,Step);", (0, 21), (3, 1035));
        Expect(Step, "return Fold(2,Fold(n,3,Step),Step);", (0, 301), (3, 301201));
        Expect("private int Next(int s){return s+1;}private int Step(int s,int i){return Next(s)+i;}",
            "var count=n;var old=count;count+=1;return Fold(old,1,Step);", (0, 1), (3, 7));
        Expect("private bool Step(bool b,int i){return !b;}",
            "return if(Fold(n,false,Step)){1}else{0};", (0, 0), (1, 1), (2, 0));
        Expect("private long Step(long s,int i){return s+i;}",
            "return Narrow(Fold(n,2147483648L,Step)-2147483648L);", (0, 0), (4, 6));

        // A valid count forces the seed even with no steps. Invalid counts
        // take precedence over a failing seed. Keep this boundary cheap by
        // failing the first valid visit immediately at the inclusive maximum.
        const string fail = "private int Step(int s,int i){return 1/i;}";
        Expect(fail, "return Fold(n,9,Step);", (-1, Bounds), (0, 9), (65536, Divide), (65537, Bounds));
        Expect(fail, "return Fold(n,1/0,Step);", (-1, Bounds), (0, Divide), (65537, Bounds));
        Expect("private int Step(int s,int i){return 1/0;}", "return FoldBytes(n,4,Step);",
            (Array.Empty<byte>(), 4), (new byte[65536], Divide), (new byte[65537], Bounds));
        Expect(Step, "return FoldBytes(n,1/0,Step);", (Array.Empty<byte>(), Divide), (new byte[65537], Bounds));
        Expect(fail, "return if(n==0){Fold(1,2,Step)}else{7};", (0, Divide), (1, 7));
        Expect("private int Step(int s,int i){return s+1;}",
            "return Fold(n,2147483647,Step);", (0, int.MaxValue), (1, ScalarFailure.Overflow));
        Expect("private int Step(int s,int i){return 1/(1-i);}",
            "return Attempt(Fold(n,2,Step)).error;", (-1, 3), (1, 0), (2, 2));
        Expect("private serial int Step(int s,int i){var check=1/i;return s+1;}",
            "return Fold(n,9,Step);", (0, 9), (1, Divide));
        Records();
        StateCapacity();
        OuterLoop();
        Imports();
        RejectInvalidSteps();
        EditedStep();
        OrderedHelperLocation();
    }

    private static void Records()
    {
        Expect(Swap, "var seed=Pair(1,2);var p=seed;p=Fold(n,p,Step);return seed.a*100+p.a*10+p.b;",
            (0, 112), (1, 121), (2, 113), (3, 133));
        Expect(Pair + "private Pair Step(Pair p,int i){return Pair(p.a+1,p.b+i);}",
            "var p=FoldBytes(n,Pair(0,0),Step);return p.b*10+p.a;",
            (Array.Empty<byte>(), 0), (new byte[] { 255, 2 }, 2572));
        // A flat state may own lines even though lines alone is not a state.
        Expect("private record Pages{int total;lines rows;}" +
            "private Pages Step(Pages p,int i){return Pages(p.total+Count(p.rows),SplitLines(\"z\"));}",
            "var p=Fold(n,Pages(0,SplitLines(\"a\\nb\")),Step);return 10*p.total+Count(p.rows);",
            (0, 2), (1, 21), (3, 41));

        // Every field must complete on the seed and on each visit, even if
        // the caller only reads a and a later step would overwrite b.
        Expect(Swap, "return Fold(n,Pair(1,1/0),Step).a;", (-1, Bounds), (0, Divide), (1, Divide));
        Expect(Swap, "return Fold(n,Pair(1/0,2147483647+1),Step).a;", (0, Divide));
        Expect(Pair + "private Pair Step(Pair p,int i){return Pair(p.a+1,if(i==0){1/0}else{9});}",
            "return Fold(n,Pair(1,2),Step).a;", (0, 1), (1, Divide), (2, Divide));
        Expect("private record Row{int value;int left;requires Valid;}private bool Valid(int value,int left){return left>0;}" +
            "private Row Step(Row r,int i){return Row(r.value,r.left-1);}",
            "return Fold(n,Row(1,2),Step).value;", (1, 1), (2, ScalarFailure.Contract));
    }

    private static void StateCapacity()
    {
        // Two inputs and four projected state fields leave room for 249
        // additions and the final Pack. One more addition blocks only Pack.
        foreach (int adds in new[] { 249, 250, 251 })
            Verify(adds, "1,2,3,4", "i", [(-1, Bounds), (0, 1), (1, 1), (2, 1 + adds), (3, 1 + 3 * adds)]);
        Verify(250, "1,1/0,2147483647+1,4", "i", [(-1, Bounds), (0, Divide), (1, Divide)]);
        // Exchange an addition for a faulting sibling. The caller reads
        // only x, but each visit must complete the whole next state.
        Verify(249, "1,2,3,4", "r.b/i", [(0, 1), (1, Divide), (2, Divide)]);
        Verify(250, "1,2,3,4", "i", [(Array.Empty<byte>(), 1), (new byte[] { 2, 3 }, 1251)]);

        static void Verify(int adds, string seed, string second, (object Input, object Expected)[] cases)
        {
            bool bytes = cases[0].Input is byte[];
            string type = bytes ? "bytes" : "int";
            string fold = bytes ? "FoldBytes" : "Fold";
            string sum = "r.x" + string.Concat(Enumerable.Repeat("+i", adds));
            var source = $"record Request{{{type} n;}}record Row{{int x;int b;int c;int d;}}" +
                $"Row Step(Row r,int i){{return Row({sum},{second},i,i);}}" +
                $"int main(Request request){{return {fold}(request.n,Row({seed}),Step).x;}}";
            var tree = SyntaxTree.ParseGiveText(new SourceText(source, "Fold.gv"));
            var binding = DataCompiler.BindGive(tree);
            var legacy = DataCompiler.BindGive(tree, GiveTextMode.Inline, replay: true).Plan();
            (object, object)[] tests = [.. cases.Select(c => ((object)new PublishedRecord("Request",
                new Dictionary<string, object> { ["n"] = c.Input }), c.Expected))];
            if (adds == 249 && second == "i")
            {
                var scalar = Replay(binding, source);
                if (scalar.Functions["Step"].Steps.Length != Plan.MaxActivities || legacy.Scalar?.Write() != scalar.Write())
                    throw new Exception("Fold step at the scalar limit changed on replay.");
                Check(source, tests, (input, guided, options) => guided
                    ? ScalarRunner.Run(scalar, input, default, options)
                    : ScalarRunner.RunChecked(scalar, input, default, options));
                return;
            }

            if (legacy.Scalar != null || legacy.Transform != null || legacy.Diagnostics is not [{ Code: "GV3000" }])
                throw new Exception("Original fold capacity refusal changed.");
            var analysis = binding.Plan();
            var wire = analysis.Transform?.Write() ?? throw new Exception(
                $"Expected retained {fold} with {adds} additions: {string.Join(", ", analysis.Diagnostics)}");
            var plan = TransformPlan.Read(wire);
            if (plan.Version != TransformPlan.RecordSchema || !plan.Write().SequenceEqual(wire))
                throw new Exception("Record fold transform changed on replay.");
            var runner = new EntryRunner(plan.Package.Link([plan.Name], [])[plan.Name],
                (_, _) => throw new Exception("Unexpected host"));
            Check(source, tests, (input, guided, options) =>
            {
                var arguments = TransformArguments.Bind(plan, input);
                return guided ? runner.Run(arguments, default, options) : runner.RunChecked(arguments, default, options);
            });
        }
    }

    // Each case is its own scalar entry and the private implementation of a
    // public imported helper. Reading the pin relocates the hidden step name.
    private static void Expect(string definitions, string body, params (object Input, object Expected)[] tests)
    {
        string input = tests[0].Input is byte[] ? "bytes" : "int";
        SourceText Unit(string owner, string name) =>
            new($"namespace {owner};{definitions}public int {name}({input} n){{{body}}}", owner + ".gv");
        var local = Unit("Client", "main");
        var lib = Unit("Lib", "Run");
        SourceText client = new($"namespace Client;import Lib;public int main({input} n){{return Run(n);}}", "Client.gv");
        Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)), body, tests);
        Retained(new GivePackage([local], entries: [Main]).Model.Write(), body, tests);
        Imported(client, [lib], tests);
    }

    // Ordinary visits still spend the host quota when their body evaluates
    // a historical fold. Fold visits cannot consume the surrounding budget.
    private static void OuterLoop()
    {
        var file = Client(Step + "public int main(int n){var total=0;" +
            "for(int i=0;i<n;i++){total+=Fold(i,3,Step);}return total;}");
        var plan = Replay(DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)), file.Text);
        var runner = Runner(new GivePackage([file], entries: [Main]).Model.Write());
        foreach (bool guided in new[] { false, true })
        {
            Check(q => guided ? ScalarRunner.Run(plan, 3, default, q) : ScalarRunner.RunChecked(plan, 3, default, q));
            Check(q => guided ? runner.Run([3], default, q) : runner.RunChecked([3], default, q));
        }

        static void Check(Func<IterationOptions, object> run)
        {
            foreach (int limit in new[] { 2, 3 })
            {
                int visits = 0;
                var options = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                try
                {
                    if (run(options) is 334 && limit == 3 && visits == 3) continue;
                }
                catch (IterationLimitException e) when (limit == 2 && e.Limit == 2 && visits == 2) { continue; }
                throw new Exception($"Outer visit accounting at limit {limit}, observed {visits}");
            }
        }
    }

    private static void Imports()
    {
        // This v4 artifact was accepted by pack before retained folds. Its
        // private Step used to acquire a dotted name and fail scalar linking.
        const string old = """
            {"schema":"give.module.v4","name":"Lib","sources":["namespace Lib;private int Step(int s,int i){return s*10\u002Bi;}public int Run(int n){return Fold(n,3,Step);}"],"types":[],"exports":[{"name":"Run","result":"int","constant":false,"parameters":[{"name":"n","type":"int"}]}]}
            """;
        var pin = GiveModule.Read(Encoding.UTF8.GetBytes(old), "fbba8731937ef9ec67646d82e9faed56f4ba6331e9717bb10330653b488dddf8");
        var use = Client("import Lib;public int main(int n){return Run(n);}");
        Scalar(pin.Link(SyntaxTree.ParseGiveText(use)), use.Text, [(3, 3012)]);
        Retained(new GivePackage([use], modules: [pin], entries: [Main]).Model.Write(), use.Text, [(3, 3012)]);

        SourceText library = new("namespace Lib;public int Step(int s,int i){return s*10+i;}", "Lib.gv");
        Imported(Client("import Lib;public int main(int n){return Fold(n,3,Step);}"), [library], [(0, 3), (3, 3012)]);
        Imported(Client("import Lib;public int main(int n){return FoldBytes(Byte(n),5,Step);}"),
            [library], [(0, 50), (255, 305)]);

        // Two private imports and a local step share a spelling. The caller
        // also occupies a plausible generated name for a relocated step.
        SourceText left = new("namespace Left;" + Step + "public int L(int n){return Fold(n,3,Step);}", "Left.gv");
        SourceText right = new("namespace Right;private int Step(int s,int i){return s-1;}" +
            "public int R(int n){return Fold(n,8,Step);}", "Right.gv");
        var client = Client("import Left;import Right;private int Step(int s,int i){return s+2;}" +
            "private int FoldStep1(int s,int i){return s+i;}" +
            "public int main(int n){return L(n)+10*R(n)+Fold(n,1,Step)+Fold(n,3,FoldStep1);}");
        Imported(client, [left, right], [(0, 87), (3, 3075)]);
    }

    private static SourceText Client(string text) => new("namespace Client;" + text, "Client.gv");

    private static void Imported(SourceText client, SourceText[] libraries, (object, object)[] tests)
    {
        var pins = libraries.Select(file =>
        {
            var bytes = GiveModule.Create(Path.GetFileNameWithoutExtension(file.Path), [file]).Write();
            return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }).ToImmutableArray();
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), client.Text, tests);
        var direct = new GivePackage([client, .. libraries], entries: [Main]).Model.Write();
        var linked = new GivePackage([client], modules: pins, entries: [Main]).Model.Write();
        if (!direct.SequenceEqual(linked)) throw new Exception("Pinned fold plan changed for " + client.Text);
        Retained(linked, client.Text, tests);
    }

    private static ScalarPlan Replay(GiveBinding binding, string source)
    {
        var analysis = binding.Plan();
        if (analysis.Scalar == null) throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics));
        var wire = analysis.Scalar.Write();
        var copy = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
        if (copy.Write() != wire) throw new Exception("Scalar fold replay changed for " + source);
        return copy;
    }

    private static void Scalar(GiveBinding binding, string source, (object, object)[] tests)
    {
        var plan = Replay(binding, source);
        Check(source, tests, (input, guided, options) => guided
            ? ScalarRunner.Run(plan, input, default, options)
            : ScalarRunner.RunChecked(plan, input, default, options));
    }

    private static EntryRunner Runner(byte[] bytes)
    {
        var package = EntryPackage.Read(bytes);
        if (!package.Write().SequenceEqual(bytes)) throw new Exception("Retained fold replay changed");
        return new EntryRunner(package.Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));
    }

    private static void Retained(byte[] bytes, string source, (object, object)[] tests)
    {
        var runner = Runner(bytes);
        Check(source, tests, (input, guided, options) => guided
            ? runner.Run([input], default, options)
            : runner.RunChecked([input], default, options));
    }

    private static void Check(string source, (object, object)[] tests, Func<object, bool, IterationOptions, object> run)
    {
        // Historical folds have a separate count limit and do not debit
        // ordinary for/foreach visits or publish ordinary iteration events.
        var quota = new IterationOptions(0, _ => throw new Exception("Fold leaked an iteration event"));
        foreach (bool guided in new[] { false, true })
        foreach (var (input, expected) in tests)
        {
            object actual;
            try { actual = run(input, guided, quota); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
            if (!expected.Equals(actual))
                throw new Exception($"{source} guided={guided} input={input} expected {expected}, got {actual}");
        }
    }

    // An unchanged signature can hide a newly ineligible step two calls away.
    private static void EditedStep()
    {
        var app = Client("import Mid;public int main(int n){return Fold(n,3,Step);}");
        SourceText mid = new("namespace Mid;import Lib;public int Step(int s,int i){return Next(s,i);}", "Mid.gv");
        SourceText Lib(string body) => new("namespace Lib;" + body, "Lib.gv");
        var good = Lib("public int Next(int s,int i){return s*10+i;}");
        var original = new GivePackage([app, mid, good], entries: [Main]);
        var changed = Lib("public int Next(int s,int i){return s+i;}");
        var edited = new GivePackage([app, mid, changed], original, entries: [Main]);
        Retained(edited.Model.Write(), changed.Text, [(3, 6)]);

        foreach (var bad in new[] {
            Lib("ordered log int Put(int i);public int Next(int s,int i){return Put(i);}"),
            Lib("private int Inc(int s,int i){return s+1;}" +
                "public int Next(int s,int i){return if(i==8){Fold(i,s,Inc)}else{s};}")
        })
        {
            try { _ = new GivePackage([app, mid, bad], original, entries: [Main]); }
            catch (InvalidDataException e) when (e.Message.Contains("GV4003", StringComparison.Ordinal)) { continue; }
            throw new Exception("Reused an invalid imported fold step for " + bad.Text);
        }
        Retained(original.Model.Write(), good.Text, [(3, 3012)]);
    }

    // An ordered wrapper can disappear during expansion. A fold inside it
    // must still be checked against the current step at its original site.
    private static void OrderedHelperLocation()
    {
        var app = Client("import Lib;public int main(int n){return Submit(n);}");
        const string call = "Fold(n,3,Step)";
        var lib = new SourceText("namespace Lib;import Engine;ordered log int Put(int x);" +
            "public int Submit(int n){return Put(" + call + ");}", "Lib.gv");
        SourceText Engine(string code) => new("namespace Engine;public int Step(int s,int i){" + code + "}", "Engine.gv");
        var old = new GivePackage([app, lib, Engine("return s+i;")], entries:[Main]);
        var changed = Engine("var x=s;for(int j=0;j<i;j++){x+=2;}return x;");
        foreach (var prior in new GivePackage?[] { null, old })
        {
            try { _ = new GivePackage([app, lib, changed], prior, entries:[Main]); }
            catch (InvalidDataException ex) when (ex.InnerException is GiveSourceError source &&
                source.File.Path == lib.Path && source.Issue.Code == "GV4003" &&
                source.Issue.Span == new TextSpan(lib.Text.IndexOf(call, StringComparison.Ordinal), call.Length))
            {
                continue;
            }
            throw new Exception("Lost the original fold location in the expanded helper.");
        }
    }

    private static void RejectInvalidSteps()
    {
        Reject(Step, "FoldBytes(n,1,Step)", "MS5108");
        Reject(Step, "Fold(n,1,Step(1,2))", "GV2002");
        Reject("private int Step(int s,long i){return s;}", "Fold(n,1,Step)", "GV2002");
        Reject("private lines Step(lines s,int i){return s;}", "Count(Fold(n,SplitLines(\"x\"),Step))", "GV2002");
        Reject("private bytes Step(bytes s,int i){return s;}", "ByteCount(Fold(n,Byte(0)[..],Step))", "MS5108");
        Reject(Swap + "private record Other{int a;int b;}", "Fold(n,Other(1,2),Step).a", "MS5108");
        Reject(Pair + "private record Box{Pair inner;}private Box Step(Box s,int i){return s;}",
            "Fold(n,Box(Pair(1,2)),Step).inner.a", "GV2002");
        Reject("private int Inc(int s,int i){return s+1;}private int Step(int s,int i){return Fold(i,s,Inc);}",
            "Fold(n,0,Step)", "GV3000");
        Reject("read int Load();private int Step(int s,int i){return s+Load();}", "Fold(n,0,Step)", "GV4012");
        Reject("ordered log int Put(int n);private int Step(int s,int i){return Put(i);}", "Fold(0,0,Step)", "GV4012");
        Reject("ordered log int Put(int n);private int Save(int x){return Put(x);}" +
            "private int Step(int s,int i){return s+Save(i);}", "FoldBytes(Byte(n),0,Step)", "GV4012");

        static void Reject(string declarations, string expression, string code)
        {
            var file = Client(declarations + "public int main(int n){return " + expression + ";}");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (analysis.Scalar != null || !analysis.Diagnostics.Any(d => d.Code == code))
                throw new Exception($"Expected {code} for {file.Text}");
            try { _ = new GivePackage([file], entries: [Main]); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal) ||
                code is "GV3000" or "GV4012" && e.Message.Contains("GV4003", StringComparison.Ordinal)) { return; }
            throw new Exception("Retained invalid fold " + file.Text);
        }
    }
}
