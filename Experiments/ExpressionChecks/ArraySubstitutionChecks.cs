// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ArraySubstitutionChecks
{
    private const string Definitions = "private record Row{int hidden;int key;}" +
        "private T[] Single<T>(T x){return Append(T[](),x);}" +
        "private Row[] Rows(int n){return Single<Row>(Row(10/n,7));}" +
        "private int Read(Row[] a){return a[0].key;}"+
        "private Row[] Relay(int n){return Rows(n);}"+
        "private record Cart{Row[] items;}"+
        "private record Box{int bad;int count;}";

    public static void Run()
    {
        foreach (var body in new[] {
            "return Count($);", "return $[0].key;", "return Read($);",
            "return Append($,Row(8,9))[1].key;",
            "var a=$;return a[^1].key;",
            "var a=$;var old=a;a=Append(a,Row(8,9));return old[0].key+a[1].key;",
            "var a=$;var s=0;foreach(var r in a){s+=r.key;}return s;",
            "if(n==0){return Count($);}return $[0].key;",
            "var x=Recover($[0].hidden,9);return x;",
            "var f=(int x)=>$;return f(n)[0].key;",
            "var a=$;var f=()=>a;return f()[0].key;",
            "var c=Cart($);return c.items[0].key;",
            "return if(n==0){Count($)}else{Read($)};",
            "var a=$;return Attempt(a[0].hidden).error;",
            "return Recover(Box(1/0,Count($)),Box(8,9)).count;",
            "return Recover(Box(Count($),1/0),Box(8,9)).count;",
            "var a=$;int s=0;foreach(Row r in a){s+=r.key;}return s;"
        })
        foreach (var producer in new[] {
            "Rows(n)", "Relay(n)", "Single<Row>(Row(10/n,7))", "Append(Row[](),Row(10/n,7))"
        })
            Check(body.Replace("$", producer));
        Siblings();
        Refusals();
        Console.WriteLine("PASS 68 array substitutions, 3 inputs, six execution paths, pinned siblings and refusals");
    }

    private static void Siblings()
    {
        var left = new SourceText("namespace Left;private record Row{int hidden;int key;}" +
            "private T[] Single<T>(T x){return Append(T[](),x);}" +
            "public int A(int n){var a=Single<Row>(Row(1/0,7));return a[0].key;}", "Left.gv");
        var right = new SourceText("namespace Right;private record Row{int key;int hidden;}" +
            "private T[] Single<T>(T x){return Append(T[](),x);}" +
            "public int B(int n){var a=Single<Row>(Row(8,1/0));return a[0].key;}", "Right.gv");
        var client = new SourceText("namespace Client;import Left;import Right;" +
            "private record Row{int key;}private T[] Single<T>(T x){return Append(T[](),x);}" +
            "public int main(int n){var a=Single<Row>(Row(n));" +
            "return A(n)+10*B(n)+100*a[0].key;}", "Client.gv");
        var pins = new[] { Pin("Left", left), Pin("Right", right) };
        foreach (var order in new[] { pins, pins.Reverse().ToArray() })
        {
            ImmutableArray<GiveModule> modules = [.. order];
            var linked = GiveModule.Link(SyntaxTree.ParseGiveText(client), modules).Plan();
            var scalar = linked.Scalar ?? throw new Exception(string.Join(" ", linked.Diagnostics));
            var source = new GivePackage([client, left, right], entries:["Client.main"]).Model.Write();
            var sealedBytes = new GivePackage([client], modules:modules, entries:["Client.main"]).Model.Write();
            if (!source.SequenceEqual(sealedBytes)) throw new Exception("Sibling pin changed plan");
            var runner = new EntryRunner(EntryPackage.Read(sealedBytes).Link(["Client.main"],[])["Client.main"],
                (_,_)=>throw new Exception("host"));
            for (int n=0;n<3;n++)
            {
                var expected = 87+100*n;
                if (!ScalarRunner.RunChecked(scalar,n).Equals(expected) ||
                    !ScalarRunner.Run(scalar,n).Equals(expected) ||
                    !runner.RunChecked([n]).Equals(expected) ||
                    !runner.Run([n]).Equals(expected))
                    throw new Exception("Sibling array ownership changed");
            }
        }

        static GiveModule Pin(string name, SourceText source)
        {
            var bytes = GiveModule.Create(name,[source]).Write();
            return GiveModule.Read(bytes,Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
    }

    private static void Refusals()
    {
        foreach (var (body, code) in new[] {
            ("return Count(Single<int>(Row(n,7)));", "MS5108"),
            ("var a=Rows(n);foreach(text r in a){return 1;}return 0;", "GV2034"),
            ("return Rows(n)[1].key;", "Bounds")
        })
        {
            var source = new SourceText("namespace Client;"+Definitions+
                "public int main(int n){"+body+"}", "Client.gv");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
            if (code == "Bounds")
            {
                var plan = analysis.Scalar ?? throw new Exception(string.Join(" ",analysis.Diagnostics));
                var wire = new GivePackage([source], entries:["Client.main"]).Model.Write();
                var runner = new EntryRunner(EntryPackage.Read(wire).Link(["Client.main"],[])["Client.main"],
                    (_,_)=>throw new Exception("host"));
                for(int n=0;n<3;n++)
                foreach (var run in new Func<object>[] {
                    () => ScalarRunner.RunChecked(plan,n), () => ScalarRunner.Run(plan,n),
                    () => runner.RunChecked([n]), () => runner.Run([n]) })
                {
                    try { _ = run(); }
                    catch(ArgumentOutOfRangeException) { continue; }
                    throw new Exception("Accepted an invalid index");
                }
            }
            else
            {
                if (analysis.Scalar != null || !analysis.Diagnostics.Any(d=>d.Code==code))
                    throw new Exception($"Expected {code} in {body} but got {string.Join(" ",analysis.Diagnostics)}");
                try { _ = new GivePackage([source], entries:["Client.main"]); }
                catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal)) { continue; }
                throw new Exception("Package accepted an invalid array program");
            }
        }
    }

    private static void Check(string body)
    {
        var lib = new SourceText("namespace Lib;"+Definitions+"public int Eval(int n){"+body+"}", "Lib.gv");
        var client = new SourceText("namespace Client;import Lib;public int main(int n){return Eval(n);}", "Client.gv");
        var local = new SourceText(lib.Text.Replace("namespace Lib;", "namespace Client;").Replace("public int Eval", "public int main"), "Client.gv");
        var direct = new GivePackage([client,lib], entries:["Client.main"]).Model.Write();
        var moduleBytes=GiveModule.Create("Lib",[lib]).Write();
        var module=GiveModule.Read(moduleBytes,Convert.ToHexStringLower(SHA256.HashData(moduleBytes)));
        var pinned=new GivePackage([client],modules:[module],entries:["Client.main"]).Model.Write();
        if (!direct.SequenceEqual(pinned)) throw new Exception("Source/pin changed: "+body);
        var binding=module.Link(SyntaxTree.ParseGiveText(client)).Plan();
        var scalar=binding.Scalar??throw new Exception("Link: "+body+" "+string.Join(" ",binding.Diagnostics));
        scalar=ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        var localPlan=DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(local)).Scalar??throw new Exception("Local: "+body);
        localPlan=ScalarPlan.Read(Encoding.UTF8.GetBytes(localPlan.Write()));
        var runner=new EntryRunner(EntryPackage.Read(pinned).Link(["Client.main"],[])["Client.main"],(_,_)=>throw new Exception("host"));
        for (int n=0;n<3;n++)
        {
            foreach(bool guided in new[]{false,true})
            {
                object Eval(Func<object> f) {try{return f();}catch(Exception e) when(ScalarRunner.Classify(e) is {} fault){return fault;}}
                var wanted=Eval(()=>guided?ScalarRunner.Run(localPlan,n):ScalarRunner.RunChecked(localPlan,n));
                var linked=Eval(()=>guided?ScalarRunner.Run(scalar,n):ScalarRunner.RunChecked(scalar,n));
                var packaged=Eval(()=>guided?runner.Run([n]):runner.RunChecked([n]));
                object expected = body switch
                {
                    var b when b.StartsWith("return Count(", StringComparison.Ordinal) => 1,
                    var b when b.Contains("Recover(Box(", StringComparison.Ordinal) => 9,
                    var b when b.Contains("Attempt(a[0].hidden)", StringComparison.Ordinal) => n == 0 ? 2 : 0,
                    var b when b.Contains(".hidden,9)", StringComparison.Ordinal) => n == 0 ? 9 : 10/n,
                    _ => wanted
                };
                if(!wanted.Equals(expected)||!wanted.Equals(linked)||!wanted.Equals(packaged)) throw new Exception($"Mismatch at {n} in {body}: {wanted}/{linked}/{packaged}");
            }
        }
    }
}
