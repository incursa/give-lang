// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class DispatchChecks
{
    private static GiveBinding Bind(string src, GiveModule? module = null)
    {
        var tree = SyntaxTree.ParseText(src);
        return module == null ? DataCompiler.BindGive(tree) : module.Link(tree);
    }

    private static ScalarPlan Compile(string source, GiveModule? module = null)
    {
        var a = Bind(source, module).Plan();
        if (a.Scalar == null) throw new Exception(source + string.Join(" ", a.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(a.Scalar.Write()));
    }

    private static void Reject(string source, GiveModule? module = null)
    {
        if (Bind(source, module).Diagnostics.IsEmpty) throw new Exception("Unexpected acceptance: " + source);
    }

    private static void Check(ScalarPlan plan, object? input, object expected)
    {
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.Run, ScalarRunner.RunChecked })
        {
            object got;
            try { got = run(plan, input); }
            catch (Exception e) when (e.GetType().Equals(expected)) { continue; }
            if (!got.Equals(expected)) throw new Exception($"Expected {expected}, received {got}");
        }
    }

    private static void Forgery(Action invalid)
    {
        try { invalid(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted forged dispatch or outcome.");
    }

    private static void WideDispatch()
    {
        // Inherited selectors must survive projection back to the base view.
        string methods = string.Concat(Enumerable.Range(0, 16)
            .Select(i => $"operation int Price{i}(int n) default Add;"));
        string rates = $$"""
            private shape Rate { int x; {{methods}} }
            private shape Tax extends Rate { operation int Last(int n) default Plain; }
            private record Row { int x; override Price8=Multiply; override Last=Subtract; }
            private int Add(Rate r,int n){return r.x+n;}
            private int Multiply(Rate r,int n){return r.x*n;}
            private int Plain(Tax r,int n){return 1/0;}
            private int Subtract(Tax r,int n){return r.x-n;}
            private int BaseFee(Rate r){return r.Price0(1)+r.Price8(5);}
            private int Total(Tax t){return BaseFee(t)+t.Last(2);}
            public int main(int n){return Total(Row(n));}
            """;
        Compare(rates, true, (7, 48), (0, -1));
        RejectWide(rates.Replace("Subtract(Tax r", "Subtract(Rate r"));

        foreach (int count in new[] { 17, 65 })
        {
            int middle = count / 2, last = count - 1;
            var source = new StringBuilder("""
                private interface Charge {
                    int units;
                    requires Valid;
                    operation int Price(int fee) requires (fee>0) ensures (result>0) default Add0;
                }
                private bool Valid(int units){return units>0;}
                private record Plain implements Charge { int units; }
                private int Add0(Charge c,int fee){return c.units+fee;}
                """);
            for (int i = 1; i < count; i++)
            {
                source.Append($"private record R{i} implements Charge {{int units;override Price=Add{i};}}");
                string value = i switch { 1 => "1/0", 2 => "-1", _ => $"c.units+fee+{i * 10}" };
                source.Append($"private int Add{i}(Charge c,int fee){{return {value};}}");
            }
            source.Append($$"""
                private record Alias implements Charge {int units;override Price=Add{{middle}};}
                private Charge Pick(int n){
                    if(n==-2){return R1(3);}
                    if(n==-1){return R1(0);}
                    if(n==1){return R1(3);}
                    if(n==2){return R2(3);}
                    if(n==3){return R{{middle}}(3);}
                    if(n==4){return Alias(3);}
                    if(n==5){return R{{last}}(3);}
                    return Plain(3);
                }
                public int main(int n){return Pick(n).Price(n+2);}
                """);
            Compare(source.ToString(), count == 17,
                (-2, ScalarFailure.Contract), (-1, ScalarFailure.Contract), (0, 5),
                (1, ScalarFailure.DivisionByZero), (2, ScalarFailure.Contract),
                (3, 8 + 10 * middle), (4, 9 + 10 * middle), (5, 10 + 10 * last));
            // A missing override uses the default. Keep the last provider
            // reachable through Alias so the provider count stays the same.
            string fallback = source.ToString().Replace($"override Price=Add{last};", "")
                .Replace($"Alias implements Charge {{int units;override Price=Add{middle};",
                    $"Alias implements Charge {{int units;override Price=Add{last};");
            Compare(fallback, count == 17, (4, 9 + 10 * last), (5, 10));
            RejectWide(fallback.Replace(" default Add0", "")
                .Replace("Plain implements Charge { int units;", "Plain implements Charge { int units; override Price=Add0;"));
            RejectWide(source.ToString().Replace($"override Price=Add{last};", "override Price=Missing;"));
        }

        static SourceText Unit(string text) => new("namespace Fees;\n" + text, "Fees.gv");

        static void RejectWide(string text)
        {
            if (!DataCompiler.BindGive(SyntaxTree.ParseGiveText(Unit(text))).Diagnostics.Any(d => d.Code == "GV2012"))
                throw new Exception("Expected an invalid provider diagnostic.");
        }

        static void Compare(string text, bool scalar, params (int Input, object Expected)[] cases)
        {
            var source = Unit(text);
            var tree = SyntaxTree.ParseGiveText(source);
            foreach (var (mode, replay) in new[] { (GiveTextMode.LegacyExpansion, false), (GiveTextMode.Inline, true) })
                if (!DataCompiler.BindGive(tree, mode, replay).Diagnostics.Any(d => d.Code == "GV2012"))
                    throw new Exception("Original dispatch profile accepted a wide view or provider set.");

            if (scalar)
            {
                var analysis = DataCompiler.AnalyzeGive(tree);
                if (analysis.Scalar == null) throw new Exception(string.Join("\n", analysis.Diagnostics.Select(source.Format)));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
                Verify(n => ScalarRunner.Run(plan, n));
                Verify(n => ScalarRunner.RunChecked(plan, n));
            }
            var wire = new GivePackage([source]).Model.Write();
            var package = EntryPackage.Read(wire);
            if (!wire.SequenceEqual(package.Write())) throw new Exception("Changed dispatch package on replay.");
            var runner = new EntryRunner(package.Link(["Fees.main"], [])["Fees.main"],
                (_, _) => throw new Exception("Unexpected provider effect."));
            Verify(n => runner.Run([n]));
            Verify(n => runner.RunChecked([n]));

            void Verify(Func<int, object> run)
            {
                foreach (var (n, expected) in cases)
                {
                    object actual;
                    try { actual = run(n); }
                    catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { actual = fault; }
                    if (!expected.Equals(actual)) throw new Exception($"Dispatch input {n} gave {actual}, expected {expected}.");
                }
            }
        }
    }

    public static void Test()
    {
        // An early return has to carry the selector even on a fieldless view.
        var tree = SyntaxTree.ParseGiveText(new SourceText("""
            namespace Fees;
            private shape Rate { operation int Cost(int n) default Plus; }
            private record Basic { int x; }
            private record Special { int x; override Cost=Times; }
            private int Plus(Rate r,int n){return n+1;}
            private int Times(Rate r,int n){return n*2;}
            private Rate Pick(int n){
                { if(n>0){return Special(n);} }
                return Basic(n);
            }
            public int main(int n){return Pick(n).Cost(5);}
            """, "Fees.gv"));
        var partial = DataCompiler.AnalyzeGive(tree);
        if (partial.Scalar == null) throw new Exception(string.Join(" ", partial.Diagnostics));
        Check(partial.Scalar, 1, 10);
        Check(partial.Scalar, 0, 6);

        WideDispatch();
        var example = File.ReadAllText("examples/give/Charges.gv");
        var charges = Compile(example);
        Check(charges, 0, 110L);
        Check(charges, -1, 105L);
        if (!charges.Body.Steps.Any(s => s.Activity.Name == "Div" && !s.Activity.Guards.IsEmpty))
            throw new Exception("The override must appear in a guarded graph path.");
        var trap = Compile(example.Replace("fee / 2", "fee / 0"));
        Check(trap, 0, 110L);
        Check(trap, 1, typeof(DivideByZeroException));
        Check(Compile(example.Replace("fee / 2", "fee / 0").Replace("Total(10)", "Total(0)")), 1, typeof(ContractException));
        Check(Compile(example.Replace("item.units + fee / 2", "0")), 1, typeof(ContractException));
        Check(Compile(example.Replace("Member(100)", "Member(-1)")), 1, typeof(ContractException));
        Reject(example.Replace("Charge item, long fee", "Charge item, int fee"));
        Reject(example.Replace("override Total = Discounted;", "override Total = Total;"));
        Reject(example.Replace(" default Standard", ""));
        Reject(example.Replace("override Total = Discounted;", "override Total = Discounted; override Total = Standard;"));
        Reject(example.Replace("override Total = Discounted;", "override Unknown = Discounted;"));
        Reject(example.Replace("long Discounted(", "serial long Discounted("));

        const string contract = "interface Rule{operation int Apply(int n) requires (0<n) ensures (result<100);}";
        const string consumer = "record R implements Rule{int x;override Apply=Twice;}" +
            "int Twice(Rule r,int n){return n*2;}int main(int n){var r=R(1);return r.Apply(n);}";
        var bytes = GiveModule.Create("Rules", SyntaxTree.ParseText(contract)).Write();
        static GiveModule Read(byte[] snapshot) => GiveModule.Read(snapshot, Convert.ToHexStringLower(SHA256.HashData(snapshot)));
        var module = Read(bytes);
        var linked = Compile(consumer, module);
        Check(linked, 20, 40);
        Check(linked, 0, typeof(ContractException));
        Check(linked, 50, typeof(ContractException));
        Reject(consumer.Replace("override Apply=Twice;", ""), module);
        Reject(consumer.Replace("implements Rule", ""), module);
        var doc = JsonNode.Parse(bytes)!;
        if ((string?)doc["schema"] != "give.module.v3") throw new Exception("Missing dispatch metadata");
        doc["dispatch"]!["declarations"]![0]!["requires"] = "1";
        Forgery(() => Read(Encoding.UTF8.GetBytes(doc.ToJsonString())));
        const string shape = "shape Rate{int n;operation int Amount(int x) default Plus;}" +
            "shape Tax extends Rate{int y;}record R{int n;int y;override Amount=Times;}" +
            "int Plus(Rate r,int x){return r.n+x;}int Times(Rate r,int x){return r.n*x;}" +
            "int Cost(Tax t){return t.Amount(5);}int main(){return Cost(R(7,1));}";
        Check(Compile(shape), null, 35);
        Check(Compile(shape.Replace("override Amount=Times;", "")), null, 12);
        Reject(shape.Replace("override Amount=Times;", "").Replace(" default Plus", ""));

        var optional = Compile("IntOption main(int x){return Optional(x,40/x);}");
        Check(optional, 0, new PublishedOption(false, null));
        Check(optional, -2, new PublishedOption(true, -20));
        var result = Compile("IntResult main(int x){return Attempt(40/x);}");
        Check(result, 0, new PublishedResult(2, null));
        Check(result, -2, new PublishedResult(0, -20));
        Check(Compile("serial IntOption main(){var o=Optional(0,1/0);return o;}"), null, new PublishedOption(false, null));
        var handlers = Compile("int Good(int n){return n+1;}int Bad(int e){return 0-e;}" +
            "int main(int x){return Resolve(Attempt(8/x),Good,Bad);}");
        Check(handlers, 0, -2);
        Check(handlers, 4, 3);
        Check(Compile("int Accept(int x){return x;}int Fail(){return 1/0;}" +
            "int main(){return Resolve(Optional(1,7),Accept,Fail);}"), null, 7);
        Reject("int main(){var o=IntOption(0,1);return o.value;}");
        Reject("int Good(int n){return n;}int main(){return Resolve(Optional(0,1),Good,Good);}");
        Reject("int main(){return Resolve(Attempt(1));}");
        Reject("IntOption main(){return Optional(1,Byte(3));}");
        Forgery(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Write().Replace("result.int","result.long"))));
        Forgery(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(optional.Write().Replace("give.scalar.v4","give.scalar.v3"))));
        Console.WriteLine("PASS guarded providers, shared constraints, separately linked signatures, typed outcomes and exhaustive handlers");
    }
}
