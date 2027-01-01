// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericGuardChecks
{
    private const string Pick = "T Pick<T>(T a,int n,T b){if(n>0)return a;return b;}";
    private const string Forward = "T Pass<T>(T a,int n,T b){if(n>0){return CopyOf<T>(a);}return CopyOf<T>(b);}";
    private const string Copy = "T CopyOf<T>(T x){return x;}";
    private const string Main = "public int main(int x){return Pick<int>(x,x,1);}";

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Generic guard: " + reason);
    }

    private static SyntaxTree Parse(string code) => SyntaxTree.ParseGiveText(new(code, "Guard.gv"));

    // No call site may supply facts to the open checker. Exercise rejection
    // before specialization through both the standalone and package binders.
    private static void Reject(string helper, string code)
    {
        var tree = Parse("namespace Demo; private " + helper + " public int main(){return 7;}");
        var binding = DataCompiler.BindGive(tree);
        Check(binding.Diagnostics.Any(d => d.Code == code) && binding.Plan().Scalar == null,
            helper + "\n" + string.Join("\n", binding.Diagnostics));
        try { _ = new GivePackage([tree.SourceText]); throw new Exception("Accepted " + helper); }
        catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { }
    }

    public static void Run()
    {
        int[] inputs = [-1, 0, 1, 3];
        byte[] Package(string helper) =>
            new GivePackage([new("namespace Demo; private " + helper + Main, "Guard.gv")]).Model.Write();
        var baseline = Package(Pick.Replace("return a;return b;", "{return a;}else{return b;}"));
        foreach (string helper in new[] { Pick, Pick.Replace("return a;", "{return a;}") })
        {
            Check(Package(helper).SequenceEqual(baseline), "guard must emit the explicit else plan");
            BlockChecks.Compare("return Pick<int>(n,n,1);", inputs, n => n > 0 ? n : 1, definitions: helper);
        }

        // The condition faults before either argument. Only a selected
        // payload may force its producers or trigger their failures.
        BlockChecks.Compare("return Pick<int>(2147483647+1,1/n,2147483647+1);", [0, 1],
            n => n == 0 ? typeof(DivideByZeroException) : typeof(OverflowException), definitions: Pick);
        BlockChecks.Compare("return Pick<int>(2147483647+n,1/n,12/(n+1));", inputs, n => n switch
        {
            -1 or 0 => typeof(DivideByZeroException),
            1 => typeof(OverflowException),
            _ => 3
        }, definitions: Pick);
        BlockChecks.Compare("return Pick<Row>(Row(n,1/0),n,Row(42,1/0)).used;", inputs,
            n => n > 0 ? n : 42, definitions: "record Row{int used;int unused;}" + Pick);
        BlockChecks.Compare("return Pass<int>(n,n,1)+Pass<int>(1,n,n);", inputs, n => n+1,
            definitions: Forward + Copy);
        BlockChecks.Compare("var items=Append(int[](),n);return First<int>(items,n,7);", inputs,
            n => n < 0 ? 7 : n == 0 ? 0 : typeof(ArgumentOutOfRangeException),
            definitions: "T First<T>(T[] xs,int i,T other){if(i<0)return other;return xs[i];}");
        BlockChecks.Compare("var xs=Append(int[](),n);return if(Ok<int>(xs,(int i)=>n>i)){1}else{0};",
            inputs, n => n > 0 ? 1 : 0,
            definitions: "bool Ok<T>(T[] xs,bool(int) test){if(Count(xs)==0){return false;}return test(0);}");

        // Use the exact same open declarations from source and a pinned
        // module. Client names conflict with template parameters on purpose.
        SourceText library = new("namespace Rules;public " + Forward + " public " + Copy, "Rules.gv");
        SourceText client = new("namespace App;import Rules; int a(){return 101;} int b(){return 102;}" +
            "public int main(int x){return Pass<int>(x,x,7);}", "App.gv");
        var bytes = GiveModule.Create("Rules", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var direct = new GivePackage([client, library]).Model;
        var linked = new GivePackage([client], modules: [pin]).Model;
        Check(direct.Write().SequenceEqual(linked.Write()), "forward template import");
        var runner = new EntryRunner(linked.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
        Check(runner.Run([3]) is 3 && runner.RunChecked([0]) is 7, "import captured caller names");

        Reject(Pick.Replace("n>0", "a"), "GV2082");
        Reject(Pick.Replace("n>0", "0>1").Replace("return a;", "return n;"), "GV2082");
        Reject(Pick.Replace("return a;", "return a.value;"), "GV2082");
        Reject(Pick.Replace("return b;", "return n;"), "GV2082");
        Reject(Pick.Replace("return b;", "return missing;"), "GV2082");
        Reject(Pick.Replace("return b;", "return Pick<T>(a,n,b);"), "GV2083");
        Reject(Pick.Replace("return b;", "return CopyOf<int>(n);") + Copy, "GV2082");
        Reject(Pick.Replace("return a;", "return Fetch(a);"), "GV2082");
        Reject(Pick.Replace("return a;", "return a+a;"), "GV2082");
        BlockChecks.Compare("return Pick<int>(n,n,1);", inputs, n => n > 0 ? n : 1,
            definitions: Pick.Replace("return a;", "{var x=a;return x;}"));
        Reject(Pick.Replace("return a;", "{var x=n;return x;}"), "GV2082");
        Reject(Pick.Replace("return b;", ""), "GV2082");
        BlockChecks.Compare("return Pick<int>(n,n,1);", inputs, n => n != 0 ? n : 1,
            definitions: Pick.Replace("return b;", "if(n<0)return a;return b;"));
        Reject(Pick.Replace("return b;", "if(n<0)return n;return b;"), "GV2082");
        Reject(Pick.Replace("return a;", "return;"), "MS2001");
        Reject("T Bad<T>(T[] xs,bool(int) test,T x){if(test(0))return x;return x;}", "GV2085");
        Reject("bool Bad<T>(T[] xs,bool(int) test){if(test(0))return true;return test(xs[0]);}", "GV2082");
        Console.WriteLine("PASS generic guard and fallback, open checking, lazy results and linked templates");
    }
}
