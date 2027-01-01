// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using System.Text;

internal static class CaptureSubstitution
{
    // The alias is a reference to a producer in the enclosing invocation.
    // A spelling change must preserve the same value, faults and dormant work.
    public static void Run(bool observe = false)
    {
        var missing = new List<string>();
        int runs = 0, programs = 0;
        foreach (var (form, field, saved) in new (string, string, string)[] {
            ("plain", "plan.rate", "plan.rate"),
            ("grouped", "(plan).rate", "plan.rate"),
            ("nested", "box.inner.rate", "box.inner.rate"),
            ("computed", "Echo(plan.rate)", "Echo(plan.rate)"),
            ("two-fields", "plan.rate + plan.extra", "plan.rate + plan.extra"),
        })
        foreach (var (context, text) in new (string, string)[] {
            ("update", "for (var i=0;i<n;i++) { sum=sum+(X); }"),
            ("let", "for (var i=0;i<n;i++) { var amount=X; sum=sum+amount; }"),
            ("block", "for (var i=0;i<n;i++) { { sum=sum+(X); } }"),
            ("nested", "for (var i=0;i<n;i++) { for (var j=0;j<1;j++){ sum=sum+(X); } }"),
            ("if", "for (var i=0;i<n;i++) { if(i>=0){sum=sum+(X);} }"),
            ("foreach", "foreach(var b in Utf8(\"abc\")){ if(b-97>=n){break;} sum=sum+(X); }"),
            ("inside", "for (var i=0;i<n;i++){var add=(int v)=>v+(X); sum=add(sum);}"),
            ("outside", "var add=(int v)=>v+(X); for (var i=0;i<n;i++){sum=add(sum);}"),
            ("argument", "for (var i=0;i<n;i++){sum=Plus(sum,X);}"),
        })
        foreach (bool alias in new[] {true,false})
        {
            string name = $"{form}/{context}";
            string program = $$"""
                namespace Walk;
                record Price { int rate; int extra; int dormant; requires Valid; }
                bool Valid(int rate, int extra, int dormant) {return rate>=0;}
                record Envelope { Price inner; }
                int Echo(int v) {return v;}
                int Plus(int left,int right) {return left+right;}
                public int main(int n) {
                    var plan=Price(n-2,3,1/0);
                    var box=Envelope(plan);
                    {{(alias ? $"var saved={saved};" : "")}}
                    var sum=0;
                    {{text.Replace("X",alias?"saved":field)}}
                    return sum;
                }
                """;
            programs++;
            var source = new SourceText(program,"Walk.gv");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
            var error = analysis.Diagnostics.FirstOrDefault();
            EntryPackage package;
            try
            {
                var bytes = new GivePackage([source]).Model.Write();
                package = EntryPackage.Read(bytes);
            }
            catch (InvalidDataException ex) when (!alias && !analysis.Diagnostics.IsEmpty &&
                error!.Code=="GV2035" && ex.Message.Contains("GV2035", StringComparison.Ordinal))
            {
                missing.Add(name);
                continue;
            }
            if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception($"{name} alias={alias}: {string.Join(" ",analysis.Diagnostics)}");
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
            var entry = new EntryRunner(package.Link(["Walk.main"], [])["Walk.main"],(_,_)=>throw new Exception());
            foreach (int n in new[]{0,1,2,3})
            foreach (bool guided in new[]{false,true})
            foreach (bool retained in new[]{false,true})
            {
                object actual;
                try {
                    actual = retained ? (guided ? entry.Run([n]) : entry.RunChecked([n]))
                        : (guided ? ScalarRunner.Run(scalar,n) : ScalarRunner.RunChecked(scalar,n));
                } catch(ContractException) { actual="Contract"; }
                object expected = n==1 ? "Contract" : n*(n-2+(form=="two-fields"?3:0));
                if(!actual.Equals(expected)) throw new Exception($"{name} {n} got {actual}, expected {expected}");
                runs++;
            }
        }
        Console.WriteLine($"{programs} programs, {runs} results, {missing.Count} rejected on both paths: {string.Join(", ",missing)}");
        if (!observe && missing.Count!=0) throw new Exception("Capture substitutions still rejected.");
    }
}
