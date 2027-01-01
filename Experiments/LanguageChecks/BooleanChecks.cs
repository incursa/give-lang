// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BooleanChecks
{
    private static void Assert(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private static ScalarPlan Plan(string code)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(code));
        if (result.Scalar == null) throw new Exception(code + " " + string.Join(" ", result.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
    }

    private static void Expect(string code, object? input, object expected)
    {
        var plan = Plan(code);
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.RunChecked, ScalarRunner.Run })
        {
            object actual;
            try { actual = run(plan, input); }
            catch (Exception e) when (e.GetType().Equals(expected)) { continue; }
            Assert(actual.Equals(expected), $"{code} expected {expected}, got {actual}");
        }
    }

    public static void Test()
    {
        Expect("bool main(bool x){return !x || false && 1/0 == 1;}", false, true);
        Expect("bool main(bool x){return x && (1/0 != 2);}", false, false);
        Expect("bool main(bool x){return x && (1/0 != 2);}", true, typeof(DivideByZeroException));
        Expect("bool main(){return false || !false && 1 + 1 == 2 && 2 != 3;}", null, true);
        Expect("bool main(){return (true == !false) && (true != false);}", null, true);
        Expect("bool main(){return -9223372036854775808 < 0 && 9223372036854775807 > 1;}", null, true);
        Expect("bool main(){return Recover(1/0 > 0, false);}", null, false);
        Expect("BoolOption main(){return Optional(false,1/0 > 0);}", null, new PublishedOption(false, null));
        Expect("BoolResult main(){return Attempt(1/0 > 0);}", null, new PublishedResult(2, null));
        Expect("bool Flip(bool flag,int i){return !flag;} bool main(){return Fold(11,false,Flip);}", null, true);
        Expect("bool main(bool x){return x;}", 1, typeof(InvalidDataException));
        foreach (int count in new[] { 64, 65 })
            Expect("bool main(){return " + new string('!', count) + "true;}", null, count % 2 == 0);
        const string branches = """
            int main(int n){
                if(n<0){return -1;}
                else if(12/n>2){
                    var x=10+n;
                    if(n==1){return x;}else{return x*2;}
                }else{return 0;}
            }
            """;
        Expect(branches, -1, -1);
        Expect(branches, 0, typeof(DivideByZeroException));
        Expect(branches, 1, 11);
        Expect(branches, 2, 24);
        Expect(branches, 7, 0);
        Expect("int main(){if(true){if(false){return 1/0;}else{return 42;}}else{return 0;}}", null, 42);
        const string products = "record Batch{int before;Pair first;Pair last;int after;}record Pair{long x;int y;}";
        const string batch = "var b=Batch(1,Pair(2,3),Pair(4,5),6);";
        Expect(products + "long main(){" + batch + "var p=b.last;return p.x+b.after;}", null, 10L);
        Expect(products + "int main(){var b=Batch(1,Pair(1,1/0),Pair(4,5),6);var p=b.first;return b.after;}", null, 6);
        Expect(products + "int main(){var b=Batch(1,Pair(1,1/0),Pair(4,5),6);var p=b.first;return p.y;}", null,
            typeof(DivideByZeroException));
        Expect(products + "int main(){var r=Attempt(Batch(1,Pair(1,1/0),Pair(4,5),6));return r.error;}", null, 2);
        Expect(products + "int main(){" + batch + "var q=Attempt(b);var v=q.value;var p=v.first;return p.y;}", null, 3);
        Expect("record R{int a;int b;}int main(){serial checkFields{var r=R(1,1/0);var a=r.a;}return a;}", null,
            typeof(DivideByZeroException));

        Expect(products + "long main(){" + batch + "return b.last.x+b.after;}", null, 10L);
        Expect(products + "long main(){" + batch + "return (if (false){b}else{b}).first.x;}", null, 2L);
        const string constrained = "shape Positive{long n;requires Valid;}record R extends Positive{}" +
            "bool Valid(long n){return n>0;}int main(R input){return 1;}";
        Expect(constrained, new PublishedRecord("R", new Dictionary<string, object>{{"n", 0L}}), typeof(ContractException));
        Expect(constrained, new PublishedRecord("R", new Dictionary<string, object>{{"n", 1L}}), 1);

        string Nested(int levels, bool wide) => "record N0{int v;}" + string.Concat(
            Enumerable.Range(1, levels - 1).Reverse().Select(i =>
                $"record N{i}{{N{i-1} a;" + (wide ? $"N{i-1} b;" : "") + "}")) + "int main(){return 1;}";
        Expect(Nested(16, false), null, 1);
        Expect(Nested(7, true), null, 1);
        Expect(Nested(32, false), null, 1);
        Expect(Nested(9, true), null, 1);
        Expect(Nested(10, true), null, 1);
        foreach (string invalid in new[] {
            Nested(33, false), Nested(32, true),
            "bool main(){return true" + string.Concat(Enumerable.Repeat(".a", 66)) + ";}",
            "bool main(){return 1;}", "int main(){return true;}", "int main(){return 1+false;}",
            "bool main(){return !1;}", "bool main(){return 0 && false;}", "bool main(){return false && 1;}",
            "bool main(){return true || Missing();}", "bool main(){return 1==true;}",
            "bool main(){return true < false;}", "bool main(){return 0<1<2;}",
            "record A{A a;}int main(){return 0;}", "record A{B b;}record B{A a;}int main(){return 0;}",
            products + "record Other{long x;int y;}int main(){var b=Batch(1,Other(2,3),Pair(4,5),6);return b.after;}",
            "record Inner{int n;}shape Outer{Inner child;}int main(){return 0;}"
        })
            Assert(!DataCompiler.AnalyzeGive(SyntaxTree.ParseText(invalid)).Diagnostics.IsEmpty, "Accepted " + invalid);

        var guarded = Plan("int main(int n){return if(!(n >= 2147483647)){n+1}else{n};}");
        Assert(guarded.Proof.Checks.Any(c => c.Operation == "Add" && c.Proven), "Lost negated range");
        foreach (var test in new[]{"n <= 2147483646","2147483647 > n","!(n >= 2147483647)","n < 2147483647"})
        {
            var code = "int main(int n){return if(" + test + "){n+1}else{n};}";
            foreach (int n in new[] { int.MinValue, -1, 0, 1, int.MaxValue - 1, int.MaxValue })
                Expect(code, n, n == int.MaxValue ? n : n + 1);
        }
        var serialized = guarded.Write();
        foreach (string altered in new[] { serialized.Replace("give.scalar.v7","give.scalar.v6"),
            serialized.Replace("AtLeast","Truth"), serialized.Replace("Flag","Not") })
        {
            try { ScalarPlan.Read(Encoding.UTF8.GetBytes(altered)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Malformed Boolean plan accepted");
        }

        const string source = """
            namespace Policy;
            ordered audit(log) bool Send(int n);
            bool Maybe(bool yes){return !(!yes);}
            public bool Main(bool bypass, bool yes){return bypass || Maybe(yes) && Send(1);}
            """;
        var app = EntryPackage.Read(new GivePackage([new(source)]).Model.Write());
        var host = new HostBinding(app.Analyze("Policy.Main").Requirements.Single(), "audit");
        int calls = 0;
        var runner = new EntryRunner(app.Link(["Policy.Main"], [host])["Policy.Main"],
            (_, args) => { calls++; return args[0] is 1; });
        Assert(runner.Run([true, true]) is true && runner.Run([false, false]) is false && calls == 0,
            "A skipped callback ran");
        Assert(runner.Run([false, true]) is true && calls == 1, "A demanded callback was lost");
        Console.WriteLine("PASS Boolean types, guards, proofs, nested products, checked boundaries and ordered callbacks");
    }
}
