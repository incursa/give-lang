// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ClosedUnionChecks
{
    private const string Pair = "public union Either { Left(int value); Right(int value); }";
    private const string Decide = "private Either Pick(int n){return if(n<0){Either.Right(12)}else{Either.Left(n)};}";
    private const string Test = "public int main(int n){";
    private static int checks;
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception("Closed alternatives: " + why);
        checks++;
    }

    private static void Reject(Action compile, string label, string expected = "")
    {
        try { compile(); }
        catch (InvalidDataException e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { checks++; return; }
        throw new Exception($"Admitted {label}, expected {expected}.");
    }

    private static SourceText Unit(string body) => new("namespace Demo;\n" + body, "Demo.gv");
    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void RejectSource(string body, string diagnostic, string token, string? packageDiagnostic = null)
    {
        var file = Unit(body);
        var tree = SyntaxTree.ParseGiveText(file);
        var errors = tree.Diagnostics.IsEmpty ? DataCompiler.BindGive(tree).Diagnostics : tree.Diagnostics;
        Check(errors.Any(e => e.Code == diagnostic && file.Text.Substring(e.Span.Start, e.Span.Length) == token),
            $"{diagnostic} at {token} in {body}, got " + string.Join(", ", errors.Select(e => $"{e.Code} at " +
                file.Text.Substring(e.Span.Start, e.Span.Length))));
        Reject(() => new GivePackage([file]), body, packageDiagnostic ?? diagnostic);
    }

    private static void Refusals()
    {
        RejectSource("public union Either { None(); None(); }" + Test + "return n;}", "GV2134", "None");
        RejectSource("public union Either { Here(int a,int a); }" + Test + "return n;}", "GV2134", "a");
        RejectSource("public union Either {}" + Test + "return n;}", "GV2134", "Either");
        RejectSource("public record Row {int id;} public record Other {int id;} public union U {Here(Row r);}" +
            Test + "var x=U.Here(Other(n));return n;}", "MS5108", "Other(n)");
        RejectSource("public union U {Here(U r);}" + Test + "return n;}", "GV2004", "U");
        RejectSource("public record Loop {U item;} public union U {Here(Loop r);}" +
            Test + "return n;}", "GV2004", "Loop");
        RejectSource("private union U {Here(Missing xs);}" + Test + "return n;}", "GV2134", "Missing", "GV4004");
        RejectSource("private union U {Here(int[] xs);}" + Test +
            "var x=U.Here(Append(long[](),Widen(n)));return n;}", "MS5108", "Append(long[](),Widen(n))");
        RejectSource(Pair + Test + "var x=Either.Bad();return n;}", "GV2134", "Bad");
        RejectSource(Pair + Test + "var x=Either.Left();return n;}", "GV2134", "Left");
        RejectSource(Pair + Test + "var x=Either(0,n,0);return n;}", "GV2134", "Either");
        RejectSource(Pair + Test + "var x=Either.Left(\"x\");return n;}", "MS5108", "\"x\"");
        RejectSource(Pair + Decide + Test + "return Pick(n).caseIndex;}", "GV2135", "caseIndex");
        RejectSource(Pair + Decide + Test + "var x=Pick(n);return x.item1;}", "GV2135", "item1");
        RejectSource(Pair + "private shape Secret { int caseIndex; }" + Decide + Test +
            "return if(Pick(n) is Secret){1}else{2};}", "GV2011", "Secret");
        const string read = Pair + Decide + Test + "return Pick(n) switch {";
        RejectSource(read + "Left(x)=>x};}", "GV2136", "switch");
        RejectSource(read + "Left(x)=>0, Right(y)=>y, Left(v)=>v};}", "GV2135", "Left");
        RejectSource(read + "Left(x)=>0, Unknown(y)=>y};}", "GV2135", "Unknown");
        RejectSource(read + "Left()=>0, Right(y)=>y};}", "GV2135", "Left");
        RejectSource(read + "Left(n)=>n, Right(y)=>y};}", "MS5104", "n");
        RejectSource(read + "Left(x)=>x, Right(y)=>x};}", "MS5105", "x");
        RejectSource(read + "Left(x)=>x, Right(y)=>\"a\"};}", "MS5108", "\"a\"");
        RejectSource(Test + "return n switch { Left(x)=>x };}", "GV2135", "n");
        foreach (var signature in new[] {
            "public Either main(int n){return Either.Left(n);}",
            "public int main(Either x){return x switch {Left(n)=>n,Right(m)=>m};}",
            "public record Box {Either e;} public Box main(int n){return Box(Either.Left(n));}" })
        {
            var file = Unit(Pair + signature);
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == "GV2137"), "no raw scalar product");
            Reject(() => new GivePackage([file], recordEntries: ["Demo.main"]), "raw package product");
        }
    }

    private static object Observe(Func<object> run)
    {
        try { return run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { return kind; }
    }

    private static void Compare(string body, params (int Argument, object Expected)[] cases)
    {
        var file = Unit(body);
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
        var scalar = result.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        foreach (var (n, expected) in cases)
        {
            Check(Observe(() => ScalarRunner.RunChecked(plan, n)).Equals(expected), body);
            Check(Observe(() => ScalarRunner.Run(plan, n)).Equals(expected), body);
        }
        var package = new GivePackage([file], entries: ["Demo.main"]).Model;
        foreach (var shape in new[] { package, GiveSpecialization.Apply(package) })
        {
            var current = EntryPackage.Read(shape.Write());
            var root = current.Link(["Demo.main"], [])["Demo.main"];
            var runner = new EntryRunner(root, (_, _) => throw new Exception());
            var suspended = new AsyncEntryRunner(root, (_, _, _) => throw new Exception());
            foreach (var (n, expected) in cases)
            {
                Check(Observe(() => runner.RunChecked([n])).Equals(expected), body);
                Check(Observe(() => runner.Run([n])).Equals(expected), body);
                Check(Observe(() => suspended.RunCheckedAsync([n]).GetAwaiter().GetResult()).Equals(expected), body);
                Check(Observe(() => suspended.RunAsync([n]).GetAwaiter().GetResult()).Equals(expected), body);
            }
        }
    }

    private static void Values()
    {
        Compare(Pair + Decide + Test + "return Pick(n) switch {Right(x)=>x*3,Left(x)=>x};}",
            (-1, 36), (0, 0), (7, 7), (int.MaxValue, int.MaxValue));
        Compare(Pair + Test + "return Either.Left(1/n) switch {Left(x)=>7,Right(y)=>1/n};}", (0, 7), (10, 7));
        Compare(Pair + Test + "return Recover(Either.Right(12/n) switch {Left(x)=>0,Right(y)=>y},-1);}",
            (0, -1), (4, 3));
        Compare(Pair + Test.Replace("int main", "serial int main") +
            "var a=Either.Right(1/n);return a switch {Left(x)=>x,Right(y)=>4};}", (0, ScalarFailure.DivisionByZero), (1, 4));
        Compare("public union One {Only(int field);} private One Make(int n) requires(n>=0){return One.Only(1/n);}" +
            Test + "return Make(n) switch {Only(v)=>9};}", (-1, ScalarFailure.Contract), (0, 9), (4, 9));
        Compare(Pair + Decide + "private const Either Fixed=Pick(5);" + Test +
            "return Fixed switch {Left(x)=>Pick(n) switch {Left(y)=>x+y, Right(y)=>y},Right(z)=>z/n};}",
            (0, 5), (-1, 12), (5, 10), (int.MaxValue, ScalarFailure.Overflow));
        Compare(Pair + Decide + Test + "var value=0; for(var i=n;i<4;i++){ " +
            "value=value+(Pick(i) switch {Left(x)=>x,Right(x)=>x*10}); } return value;}",
            (-1, 126), (1, 6), (4, 0));
        Compare(Pair + "private T Id<T>(T x){return x;}" + Test +
            "return Id(Id(Either.Left(Id(n))) switch {Left(x)=>Id(x), Right(y)=>Id(1/n)});}", (0, 0), (3, 3));
        Compare("public union State { No(); Yes(); }" + Test +
            "return State.No() switch { No()=> n,Yes()=>1/n };}", (0, 0), (3, 3));
        // Each case owns its declared types, including nested products.
        // Their fields occupy more than one leaf in the scalar plan.
        const string typed = """
            public record Span { int start; int width; }
            public record Link { int id; requires Live; }
            private bool Live(int id) { return id > 0; }
            public union Step { Halt(); Pair(Span span, Link left, Link right, int tail); Single(Link here); }
            private Step Choose(int n) {
                if (n < 0) { return Step.Halt(); }
                if (n == 0) { return Step.Single(Link(23)); }
                return Step.Pair(Span(n, 3), Link(7), Link(8), 5);
            }
            """;
        Compare(typed + Test + """
            return Choose(n) switch {
                Single(current) => current.id,
                Halt() => 17,
                Pair(s,a,b,t) => s.start + s.width * 10 + a.id * 100 + b.id * 1000 + t * 10000
            };}
            """, (-1, 17), (0, 23), (1, 58731), (12, 58742), (int.MaxValue, ScalarFailure.Overflow));
        Compare(typed + "private T Keep<T>(T item){return item;}" + Test + """
            return Step.Single(Link(n)) switch { Single(a) => Keep(a).id, Halt() => 0, Pair(s,l,r,t) => t };}
            """, (0, ScalarFailure.Contract), (1, 1));
        Compare(typed + Test +
            "return Step.Single(Link(n)) switch { Single(a)=>7, Halt()=>0, Pair(s,l,r,t)=>t };}",
            (0, 7), (1, 7));
        Compare(typed + Test.Replace("int main", "serial int main") +
            "var chosen=Step.Single(Link(n));return chosen switch {Single(a)=>7,Halt()=>0,Pair(s,l,r,t)=>t};}",
            (0, ScalarFailure.Contract), (1, 7));
        Compare(typed + Test.Replace("int main","serial int main") +
            "var chosen=Step.Halt();return chosen switch {Single(a)=>7,Halt()=>0,Pair(s,l,r,t)=>t};}",
            (0, 0), (-1, 0));
        Compare(typed + "private const Step Done=Step.Halt();" + Test +
            "return Done switch {Single(a)=>7,Halt()=>n,Pair(s,l,r,t)=>t};}", (0, 0), (-1, -1));
        Compare(typed + "public union Result { End(); More(Step step, int factor); }" + Test + """
            var state = if(n < -1){Result.End()}else{Result.More(Choose(n),3)};
            return state switch {
                End() => 13,
                More(step, k) => k * (step switch { Halt()=>0, Pair(s,l,r,t)=>s.start, Single(a)=>a.id })
            };}
            """, (-2, 13), (-1, 0), (0, 69), (12, 36));
        const string collection = """
            private record Row { int[] amounts; }
            private union Batch { Hold(); Sold(int[] values); Stored(Row row); }
            private Batch Read(int n) {
                if (n < 0) { return Batch.Hold(); }
                var xs = Append(int[](), n);
                if (n == 0) { return Batch.Stored(Row(xs)); }
                return Batch.Sold(xs);
            }
            """;
        Compare(collection + Test +
            "return Read(n) switch {Hold()=>3,Stored(r)=>r.amounts[0],Sold(xs)=>xs[0]*2};}",
            (-1, 3), (0, 0), (5, 10), (int.MaxValue, ScalarFailure.Overflow));
        Compare(collection + Test +
            "return Batch.Sold(Append(int[](),1/n)) switch {Sold(xs)=>7,Stored(r)=>1/n,Hold()=>0};}",
            (0, 7), (1, 7));
        var labels = Enumerable.Range(0,32).Select(i => "C" + i).ToArray();
        Compare("public union State {" + string.Concat(labels.Select(s => s + "();")) + "}" +
            Test + "return State.C15() switch {" +
            string.Join(',', labels.Reverse().Select(s => s + "()=>" + s[1..])) + "};}", (0, 15));
        Compare("public int union(int x){return x;} public int switch(int x){return union(x);}" + Test +
            "return switch(n);}", (12, 12));
    }

    private static void Pins()
    {
        const string source = "namespace Options; " + Pair +
            " public Either Make(int n) { return Either.Left(n); }";
        SourceText consumer = new("""
            namespace Client;
            import Options;
            public int main(int n) {
                return Make(n) switch {Right(r)=>r+30,Left(l)=>l+2};
            }
            """, "Client.gv");
        var syntax = SyntaxTree.ParseGiveText(new(source, "Options.gv"));
        Check(syntax.Root.Types[0] is { IsUnion: true, Cases.Length: 2, Fields.Length: 0 } &&
            syntax.Root.DescendantNodes().OfType<UnionCaseSyntax>().Count() == 2 &&
            syntax.ToFullString() == source, "source has no synthetic fields");
        var tree = SyntaxTree.ParseGiveText(consumer);
        Check(tree.Root.DescendantNodes().OfType<SwitchArmSyntax>().Count() == 2 &&
            tree.Root.DescendantNodes().OfType<SwitchExpressionSyntax>().Count() == 1, "switch navigation");
        SourceText original = new(source, "Options.gv");
        SourceText moved = new(source.Replace("Left(int value); Right(int value);", "Right(int value); Left(int value);"), "Options.gv");
        SourceText more = new(source.Replace("Right(int value);", "Right(int value); Missing();"), "Options.gv");
        var bytes = GiveModule.Create("Options", [original]).Write();
        var text = Encoding.UTF8.GetString(bytes);
        Check(text.Contains("""["closedUnions"]""") && !text.Contains("caseIndex") && !text.Contains("item1"), "public case shape");
        var doc = JsonElement.Parse(bytes);
        string feature = "\"schema\":\"give.module.v49\",\"profile\":\"" + doc.GetProperty("profile").GetString() + "\"";
        foreach (var altered in new[]
        {
            text.Replace("closedUnions", "countedStart"),
            text.Replace("closedUnions", "other"),
            text.Replace("closedUnions", "closedUnions\",\"closedUnions"),
            text.Replace("\"name\":\"Left\"", "\"name\":\"Shift\""),
            text.Replace(feature + ",\"features\":[\"closedUnions\"]", "\"schema\":\"" + doc.GetProperty("profile").GetString() + "\"")
        })
        {
            Check(altered != text, "mutation");
            var change = Encoding.UTF8.GetBytes(altered);
            Reject(() => GiveModule.Read(change, Pin(change)), "changed signature with a fresh hash");
        }
        GivePackage? previous = null;
        foreach (var module in new[] { original, moved, original })
        {
            var wire = GiveModule.Create("Options", [module]).Write();
            var pin = GiveModule.Read(wire, Pin(wire));
            var fresh = new GivePackage([consumer, module]);
            var warm = new GivePackage([consumer, module], previous);
            var sealedApp = new GivePackage([consumer], previous, modules: [pin]);
            var expected = fresh.Model.Write();
            Check(expected.SequenceEqual(warm.Model.Write()) && expected.SequenceEqual(sealedApp.Model.Write()),
                "reordered equal-typed alternatives must invalidate both caller and owner");
            var root = sealedApp.Model.Link(["Client.main"], [])["Client.main"];
            Check(new EntryRunner(root, (_, _) => throw new Exception()).Run([14]).Equals(16), "changed ordinal");
            Reject(() => new GivePackage([consumer, more], warm), "new option", "GV2136");
            previous = sealedApp;
        }
    }

    private static void Effects()
    {
        SourceText application = new("""
            namespace Desk;
            read int Price(int number);
            ordered log int Send(int number);
            private union Request { Local(int units); Remote(int units); Stop(); }
            public int main(int n) {
                var input=if(n<0){Request.Stop()}else{if(n==0){Request.Local(7)}else{Request.Remote(n)}};
                var cents=input switch {
                    Stop()=>1/(n-n),
                    Remote(quantity)=>Price(quantity),
                    Local(count)=>count
                };
                return Send(cents);
            }
            """, "Desk.gv");
        var package = new GivePackage([application]).Model;
        foreach (var original in new[] { package, GiveSpecialization.Apply(package) })
        {
            var model = EntryPackage.Read(original.Write());
            var entry = model.Link(["Desk.main"], [
                new HostBinding(new("host.Desk.Price", ["int"], "int", Effect.Read)),
                new HostBinding(new("host.Desk.Send", ["int"], "int", Effect.Ordered, "log"), "log")
            ])["Desk.main"];
            foreach (var (arg, answer, trace) in new (int,object,string)[]
                { (-1, ScalarFailure.DivisionByZero, ""), (0, 7, "Send(7)"), (10, 40, "Price(10),Send(40)") })
            for (int mode = 0; mode < 4; ++mode)
            {
                List<string> calls = [];
                object Provider(HostBinding binding, object[] args)
                {
                    string name = binding.Contract.Name.Split('.')[2];
                    calls.Add($"{name}({args[0]})");
                    return name == "Price" ? 4 * (int)args[0] : args[0];
                }
                var sync = new EntryRunner(entry, Provider);
                var asyncRunner = new AsyncEntryRunner(entry, async (b, args, _) =>
                {
                    await Task.Yield();
                    return Provider(b, args);
                });
                var actual = Observe(() => mode switch
                {
                    0 => sync.RunChecked([arg]),
                    1 => sync.Run([arg]),
                    2 => asyncRunner.RunCheckedAsync([arg]).GetAwaiter().GetResult(),
                    _ => asyncRunner.RunAsync([arg]).GetAwaiter().GetResult()
                });
                Check(actual.Equals(answer) && trace == string.Join(",", calls), $"guarded call order {arg} mode {mode}");
            }
        }
    }

    public static void Run()
    {
        Values();
        Pins();
        Effects();
        Refusals();
        Console.WriteLine($"PASS {checks} closed union, demand, scope and module checks");
    }
}
