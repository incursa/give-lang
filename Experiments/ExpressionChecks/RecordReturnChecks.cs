// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RecordReturnChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Record loop returns: " + message);
    }

    private static SyntaxTree Parse(string text) =>
        SyntaxTree.ParseGiveText(new SourceText(text, "Result.gv"));

    private const string Types = """
        record Line { int count; int spare; requires Positive; }
        bool Positive(int count, int spare) { return count > 0; }
        record Result { int tag; Line line; }
        Result Fallback(int n) { return Result(n, Line(n, 1/0)); }
        Result Find(int n) {
            var total = 0;
            for (var i=0;i<4;i++) {
                if (i==0) { continue; }
                foreach (var item in Utf8("AB")) {
                    if (item==65) { continue; }
                    total=total+i;
                    if (n<1) { return Fallback(n); }
                    if (i==n) { return Result(total,Line(item+i,1/0)); }
                    break;
                }
            }
            return Result(total,Line(10,42));
        }
        """;

    internal static void Run()
    {
        int[] rows = [-1,0,1,2,3,4];
        BlockChecks.Compare("return Find(n).tag;", rows, n => n < 1 ? n : Math.Min(n*(n+1)/2,6), definitions: Types);
        BlockChecks.Compare("return Find(n).line.count;", rows,
            n => n < 1 ? typeof(ContractException) : n < 4 ? 66+n : 10, definitions: Types);
        BlockChecks.Compare("return Find(n).line.spare;", rows,
            n => n < 1 ? typeof(ContractException) : n < 4 ? typeof(DivideByZeroException) : 42, definitions: Types);
        BlockChecks.Compare("""
            var find=(int k)=>{
                for(var i=0;i<k;i++){return Fallback(k);}
                return Result(5,Line(11,12));
            };
            return find(n).line.count;
            """, rows, n => n>0?n:11, definitions: Types);
        BlockChecks.Compare("""
            var first=Find(n);
            for(var i=0;i<1;i++){return first.tag;}
            return 99;
            """, rows, n=> n<1?n:Math.Min(n*(n+1)/2,6), definitions: Types);
        BlockChecks.Compare("return Pick(n).value;", rows, n => n<1 ? typeof(ContractException) : n, definitions: """
            record Checked { int value; int spare; requires Valid; }
            bool Valid(int value,int spare){return value>0;}
            Checked Pick(int n){
                for(var i=0;i<3;i++){if(i==1){return Checked(n,1/0);}}
                return Checked(2,3);
            }
            """);
        BlockChecks.Compare("return Pick(n).value;", rows, n => n<1 ? 5UL : ulong.MaxValue, "ulong", """
            record Wide { ulong value; char mark; bit low; }
            Wide Pick(int n) {
                for(var i=0;i<n;i++){return Wide(18446744073709551615UL,'界',1);}
                return Wide(5UL,'a',0);
            }
            """);
        Hosts();
        Limits();
        Console.WriteLine("PASS concrete early loop returns, nested member demand, validators, checked faults, limits and ordered prefixes");
    }

    private static void Hosts()
    {
        // A nonescaping local keeps the ordered writes in the entry's scope.
        const string text = """
            namespace Actions;
            read int Rate();
            ordered audit int Write(int v);
            record Pair { int value; int spare; }
            public int main(int n) {
                var choose = (int bound) => {
                    for(var i=0;i<bound;i++) {
                        var observed = Write(i);
                        if (i==1) { return Pair(10, Rate()); }
                    }
                    return Pair(5,Rate());
                };
                var p = choose(n);
                return if (n==3) { p.spare } else { p.value };
            }
            """;
        var model = new GivePackage([new SourceText(text,"Actions.gv")]).Model;
        var read = new HostBinding(new("host.Actions.Rate", [], "int", Effect.Read));
        var write = new HostBinding(new("host.Actions.Write", ["int"], "int", Effect.Ordered,"audit"), "audit");
        var linked = EntryPackage.Read(model.Write()).Link(["Actions.main"],[read,write])["Actions.main"];
        foreach (bool guided in new[]{false,true})
        foreach (var (n,limit,expected) in new (int,int,object)[]{
            (0,0,5),(1,1,5),(2,2,10),(3,2,9),(int.MaxValue,2,10),(5,1,typeof(IterationLimitException))
        })
        {
            var writes = new List<int>();
            int reads=0;
            var runner = new EntryRunner(linked,(binding,args)=>{
                if(binding.Contract.Name=="host.Actions.Rate"){reads++;return 9;}
                int value=(int)args.Single(); writes.Add(value);return value;
            });
            var options = new IterationOptions(limit);
            object actual;
            try { actual=guided ? runner.Run([n],default,options) : runner.RunChecked([n],default,options); }
            catch(IterationLimitException){actual=typeof(IterationLimitException);}
            Check(actual.Equals(expected) && reads==(n==3?1:0) && writes.SequenceEqual(Enumerable.Range(0,limit)),
                $"ordered writes {string.Join(',',writes)} and reads {reads} at {n}");
        }
    }

    private static void Limits()
    {
        string Width(int count) => "record Wide{"+string.Concat(Enumerable.Range(0,count).Select(i=>$"int f{i};"))+
            "}Wide F(Wide value){for(var i=0;i<1;i++){return value;}return value;}int main(int n){return n;}";
        const string wrong = "record A{int a;}record B{int b;}A F(int x){for(var i=0;i<x;i++){return B(i);}return A(5);}int main(int n){return F(n).a;}";
        Check(!DataCompiler.BindGive(Parse(wrong)).Diagnostics.IsEmpty,"foreign nominal type accepted");
        Check(DataCompiler.BindGive(Parse(Width(63))).Diagnostics.IsEmpty,"63 fields + return flag");
        Check(DataCompiler.BindGive(Parse(Width(64))).Diagnostics.IsEmpty,"64 fields + return flag");
    }
}
