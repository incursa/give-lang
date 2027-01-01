// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CaptureChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Loop field capture: " + message);
    }

    private const string Types = """
        record Price {
            int cost;
            int spare;
            requires Positive;
            operation int Tag(){return 7;}
        }
        record Plan { Price price; int extra; }
        bool Positive(int cost,int spare){return cost>0;}
        int Cost(Price choice){return choice.cost;}
        int Routed(Plan choice){return Cost(choice.price);}
        int Ignore(Price choice){return 4;}
        Price Through(Price choice){return choice;}
        """;

    public static void Run()
    {
        Projections();
        Width();
        Effects();
        Invalid();
        Console.WriteLine("PASS projected captures, nested arguments, strict receivers, guarded validation, lazy reads and ordered visits");
    }

    private static void Projections()
    {
        // Preserve the call, including its ordinary receiver contract. A free
        // helper can ignore an argument. A member still owes the whole receiver.
        const string prefix = "var q=Price(n-1,1/0);var p=Plan(q,2);var x=0;";
        foreach (string use in new[] {
            "q.cost", "p.price.cost", "Cost(q)", "Cost(p.price)", "Routed(p)",
            "Through(q).cost", "local(q)", "outside()", "pass()", "inside()"
        })
        {
            var local = use switch {
                "local(q)" => "var local=(Price a)=>a.cost;",
                "outside()" => "var outside=()=>p.price.cost;",
                "pass()" => "var get=()=>q;var pass=()=>Cost(get());",
                _ => ""
            };
            string inner = use == "inside()" ? "var inside=()=>p.price.cost;" : "";
            BlockChecks.Compare(prefix + local + $$"""
                for(var i=0;i<n;i++){ {{inner}} x=x+{{use}}; }
                return x;
                """, [0,1,2,3], n => n==1 ? typeof(ContractException) : n*(n-1), definitions:Types);
        }

        BlockChecks.Compare("var q=Price(1,2);for(var i=0;i<n;i++){q=Price(i+1,1/0);}return q.cost;",
            [0,1,2,3], n => n == 0 ? 1 : n, definitions:Types);
        BlockChecks.Compare(prefix + "for(var i=0;i<n;i++){x=x+Ignore(q);}return x;",
            [0,1,3], n=>4*n, definitions:Types);
        BlockChecks.Compare(prefix + "for(var i=0;i<n;i++){x=x+q.Tag();}return x;",
            [0,1,2], n=>n==0 ? 0 : n==1 ? typeof(ContractException) : typeof(DivideByZeroException), definitions:Types);
        BlockChecks.Compare(prefix + """
            serial work {
                for(var i=0;i<n;i++){if(i<1){continue;}x=x+p.price.cost;}
                var next=x+1;
            }
            return next;
            """, [0,1,2,3], n => n < 2 ? 1 : (n-1)*(n-1)+1, definitions:Types);
        BlockChecks.Compare(prefix + """
            for(var i=0;i<n;i++){
                serial audit {var item=q.cost;}
                if(i==1){return p.extra;}
                x=x+1;
            }
            return x;
            """, [0,1,2,4], n=>n==0 ? 0 : n==1 ? typeof(ContractException) : 2, definitions:Types);
        BlockChecks.Compare(prefix + """
            var fetch=()=>p.price.cost;
            for(var i=0;i<n;i++){
                var item=Plan(Price(i+2,1/0),4);
                for(var j=0;j<2;j++){
                    if(n==1){continue;}
                    var readItem=()=>item.price.cost;
                    x=x+fetch()+readItem();
                }
            }
            return if(n>1){x+fetch()}else{x};
            """, [0,1,2,4], n=>n<2 ? 0 : 2*n*(n+1)+n*(n-1)+n-1, definitions:Types);

        BlockChecks.Compare("""
            var a=Inputs(3,true,Widen(4),"à",Utf8("e"),SplitLines("blue"));
            var b=Inputs(5,false,Widen(8),"?",Utf8("z"),SplitLines("green"));
            var value=Widen(0);
            for(var i=0;i<n;i++){
                if(a.enabled && !b.enabled){
                    var textSize=ByteCount(Utf8(a.title));
                    value=value+a.units+b.units+a.units+a.total+b.total+textSize+ByteCount(a.data)+Count(b.list);
                }
            }
            return value;
            """, [0,1,3], n=>27L*n, "long",
            "record Inputs{int units;bool enabled;long total;string title;bytes data;lines list;}");
    }


    private static void Width()
    {
        // Maximum-width input. Reading the same field twice uses one port.
        // The public input still owes validation of an unselected child.
        string fields = string.Concat(Enumerable.Range(0, 255).Select(i => $"int f{i};"));
        string code = $$"""
            namespace Tables;
            public record Tail { int value; requires Valid; }
            bool Valid(int value){return value>=0;}
            public record Row { {{fields}} Tail tail; }
            public int main(Row row){
                var sum=0;
                for(var i=0;i<2;i++){sum=sum+row.f254+row.f254;}
                return sum;
            }
            int Cost(Row r){return r.f254;}
            """;
        var source = new SourceText(code,"Tables.gv");
        var tree = SyntaxTree.ParseGiveText(source);
        var analysis = DataCompiler.AnalyzeGive(tree);
        var plan = analysis.Scalar ?? throw new Exception(string.Join(" ",analysis.Diagnostics));
        Check(plan.Body.Steps.Where(s => s.Activity.Name.StartsWith("Field.")).Select(s => s.Activity.Name)
            .SequenceEqual(["Field.254","Field.255"]), "demanded an unrelated input");
        Check(plan.Functions.Single().Value.Steps.Count(s => s.Activity.Form == Form.Argument) == 3,
            "duplicated a captured field");
        Check(DataCompiler.BindGive(tree).UsesProjectedCaptures, "missing rebuild marker");
        var values = Enumerable.Range(0,255).ToDictionary(i => $"f{i}", i => (object)i);
        foreach (bool guided in new[] {false,true})
        foreach (int v in new[] {-1,1})
        {
            values["tail"] = new PublishedRecord("Tail",new Dictionary<string,object>{{"value",v}});
            var input = new PublishedRecord("Row",values);
            try
            {
                var actual = guided ? ScalarRunner.Run(plan,input) : ScalarRunner.RunChecked(plan,input);
                Check(v==1 && actual.Equals(1016), "omitted a required input validator");
            }
            catch (ContractException) when (v<0) { }
        }
        var whole = new SourceText(code.Replace("row.f254+row.f254","Cost(row)"),"Tables.gv");
        var retained = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(whole));
        Check(retained.Diagnostics.IsEmpty && retained.Transform != null, "Missing whole-row transform");
        var transform = TransformPlan.Read(retained.Transform!.Write());
        var wide = transform.Package;
        var runner = new EntryRunner(wide.Link([transform.Name], [])[transform.Name], (_, _) => throw new Exception());
        var args = TransformArguments.Bind(transform, new PublishedRecord("Row", values));
        Check(runner.Run(args).Equals(508) && runner.RunChecked(args).Equals(508), "Wrong whole-row result");
        try { _ = new GivePackage([whole]).Model; throw new Exception("Published a record as a scalar argument"); }
        catch (InvalidDataException e) when (e.Message.Contains("service arguments must be owned scalar values")) { }
        Check(wide.Definitions.Any(d => d.Plan.Steps.Count(s => s.Activity.Form == Form.Argument) >= 258),
            "Lost whole-row capture arguments");
    }

    private static void Effects()
    {
        const string program = """
            namespace Rates;
            read int Read();
            read int Spare();
            ordered audit int Write(int v);
            public int main(int n){
                var before=Write(-1);
                var p=Plan(Price(Read(),Spare()),3);
                var via=()=>p.price.cost;
                var total=0;
                for(var i=0;i<n;i++){
                    if(i==0){continue;}
                    if(i==3){break;}
                    var seen=Write(i);
                    total=total+via()+p.price.cost+Routed(p);
                }
                var after=Write(-2);
                return total;
            }
            """;
        var source = new SourceText(program + "\n" + Types, "Rates.gv");
        var model = EntryPackage.Read(new GivePackage([source]).Model.Write());
        var route = model.Link(["Rates.main"], [
            new HostBinding(new("host.Rates.Read", [], "int", Effect.Read)),
            new HostBinding(new("host.Rates.Spare", [], "int", Effect.Read)),
            new HostBinding(new("host.Rates.Write", ["int"], "int", Effect.Ordered, "audit"), "audit")
        ])["Rates.main"];
        foreach (bool guided in new[] { false, true })
        foreach (var (n, rate, expected, reads, writes) in new (int,int,object,int,int[])[] {
            (0,0,0,0,[-1,-2]), (1,0,0,0,[-1,-2]), (2,4,12,1,[-1,1,-2]),
            (10,4,24,1,[-1,1,2,-2]), (4,0,typeof(ContractException),1,[-1,1]),
            (4,-1,typeof(IOException),1,[-1,1])
        })
        {
            var log = new List<int>();
            int calls = 0;
            var runner = new EntryRunner(route,(binding,args) => {
                switch (binding.Contract.Name)
                {
                    case "host.Rates.Read":
                        calls++;
                        if (rate < 0) throw new IOException("read");
                        return rate;
                    case "host.Rates.Write":
                        log.Add((int)args.Single());
                        return log[^1];
                    default: throw new Exception("unused sibling demanded");
                }
            });
            object actual;
            try { actual = guided ? runner.Run([n]) : runner.RunChecked([n]); }
            catch (Exception e) when (expected is Type) { actual = e.GetType(); }
            Check(actual.Equals(expected) && calls == reads && log.SequenceEqual(writes),
                $"guided={guided}, {n}/{rate}, got {actual}, reads {calls}, writes [{string.Join(',',log)}]");
        }
    }

    private static void Invalid()
    {
        foreach (var (use, code) in new[] {
            ("x=x+q.missing;", "MS5100"), ("var q=Price(i,3);x=x+q.cost;", "GV2035"),
            ("x=x+v[0];", "GV2035")
        })
        {
            string program = $$"""
                namespace Bad;
                public int main(int n){
                    var x=0;var q=Price(1,2);var v=Utf8("a")[..];
                    for(var i=0;i<n;i++){ {{use}} }
                    return x;
                }
                {{Types}}
                """;
            var source = new SourceText(program,"Bad.gv");
            var issues = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source)).Diagnostics;
            Check(issues.Any(d=>d.Code==code), $"{use} expected {code}, got {string.Join(' ',issues)}");
            try { _ = new GivePackage([source]).Model; }
            catch (InvalidDataException e) when (e.Message.Contains(code)) { continue; }
            throw new Exception("Package accepted " + use);
        }
    }
}
