// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class PredicateChecks
{
    public static int Run()
    {
        var classify = typeof(FunctionSyntax).Assembly.GetType("Monad.Compiler.GivePredicateProof", true)!
            .GetMethod("Classify", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<FunctionSyntax, Func<InvocationSyntax, bool>, string?>>();
        int checks = 0;
        void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception(detail);
            checks++;
        }

        // Simulate the binder by granting only the particular source occurrence.
        // A different definition at the same positions must not inherit the grant.
        static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new(source));
        void Expect(string source, string? expected)
        {
            var tree = Parse(source);
            Check(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty, source + string.Join(" ", tree.Diagnostics));
            var f = tree.Root.Functions.Single();
            var length = f.DescendantNodes().OfType<InvocationSyntax>().FirstOrDefault(i => i.Name.Text == "Count");
            bool Bound(InvocationSyntax call) => ReferenceEquals(call, length);
            Check(classify(f, Bound) == expected, source);
            if (expected == null) return;
            Check(classify(f, _ => false) == null, "unresolved length " + source);
            Check(classify(Parse(source).Root.Functions.Single(), Bound) == null, "stale occurrence " + source);
        }

        const string bounds = "bool Fits<E>(E[] list,int pos){return pos>=0 && pos<Count(list);}";
        Expect(bounds, "InBounds");
        Expect(bounds.Replace("pos>=0 && pos<Count(list)", "Count(list)>pos && 0<=pos"), "InBounds");
        Expect(bounds.Replace("pos>=0 && pos<Count(list)", "!(pos<0 || pos>=Count(list))"), "InBounds");
        Expect(bounds.Replace("pos>=0 &&", "pos > -1 &&"), "InBounds");
        Expect(bounds.Replace("return pos>=0 &&", "if(pos<0){return false;} return"), "InBounds");
        foreach (string expression in new[] {
            "true", "pos>=0", "pos<Count(list)", "pos>=0 || pos<Count(list)",
            "pos>0 && pos<Count(list)", "pos>=0 && pos<=Count(list)",
            "pos>=0 && pos<Other(list)", "pos>=0 && pos<Count(another)",
            "pos>=0 && pos<Count(list) && Probe(pos)", "pos>=0 && pos<Count(list) && 1/pos>0",
            "pos>=0 && pos<Count(list) && (pos>=0 || Hidden(pos))",
            "pos>=0 && pos<Count(list) && pos<Count(list)" })
            Expect(bounds.Replace("pos>=0 && pos<Count(list)", expression), null);
        Expect(bounds.Replace("{return", "requires(pos>=0){return"), null);
        Expect(bounds.Replace("{return", "{var fault=1/pos;return"), null);
        Expect(bounds.Replace("E[]", "int[]"), null);
        Expect(bounds.Replace("Fits", "InBounds").Replace("pos<Count(list)", "true"), null);

        const string every = """
            bool Inspect<Element>(Element[] data, bool(int) accept) {
                for(var k=0;k<Count(data);k++) { if(!accept(k)){return false;} }
                return true;
            }
            """;
        Expect(every, "ForAll");
        // A suffix (or no visits at all) cannot prove a universal predicate.
        Expect(every.Replace("k=0", "k=1"), null);
        Expect(every.Replace("k=0", "k=Count(data)"), null);
        Expect(every.Replace("k=0", "k=-1"), null);
        Expect(every.Replace("Inspect", "InspectOther").Replace("accept", "ok")
            .Replace("data", "cells").Replace("var k", "int k").Replace("Element", "Item")
            .Replace("!ok(k)", "!((ok((k))))"), "ForAll");
        foreach (var (from, to) in new[] {
            ("Count(data)", "Length(data)"), ("Count(data)", "Count(other)"),
            ("Count(data)", "Count(data)-1"), ("Count(data)", "Count(data)+1"),
            ("!accept(k)", "accept(k)"), ("!accept(k)", "!another(k)"),
            ("!accept(k)", "!accept(0)"), ("!accept(k)", "!accept(k+1)"),
            ("!accept(k)", "!accept(k) && Test(k)"), ("return false;", "break;"),
            ("return false;", "return true;"), ("return true;", "return false;"),
            ("if(!accept", "var observed=Log(k); if(!accept"),
            ("if(!accept", "var fault=1/k; if(!accept"),
            ("bool(int)", "int"), ("for(var", "var t=Log(0);for(var") })
            Expect(every.Replace(from, to), null);
        Expect("bool ForAll<T>(T[] data,bool(int) accept){return true;}", null);
        foreach (string header in new[] { "k=;k<Count(data);k++", "k=0;i<Count(data);k++", "k=0;k<Count(data);i++" })
        {
            string bad = every.Replace("k=0;k<Count(data);k++", header);
            Check(!Parse(bad).Diagnostics.IsEmpty, "expected invalid counted loop " + bad);
        }

        // Finite execution is independent of the structural evidence above.
        var helpers = new SourceText($"namespace Ranges; public {bounds} public {every}", "Ranges.gv");
        var app = new SourceText("""
            namespace Grid;
            import Ranges;
            private const int[] Empty=int[]();
            private const int[] Fees=Append(Append(Append(Empty,1),2),3);
            public bool Valid(int i){return Fits<int>(Fees,i);}
            public bool None(int i){return Fits<int>(Empty,i);}
            public bool Scan(int miss,int trap){
                return Inspect<int>(Fees,(int k)=>k!=miss && 42/(k-trap)!=0);
            }
            public bool Vacuous(int miss,int trap){
                return Inspect<int>(Empty,(int k)=>k!=miss && 42/(k-trap)!=0);
            }
            """, "Grid.gv");
        var model = EntryPackage.Read(new GivePackage([helpers, app]).Model.Write());
        EntryRunner Runner(string name) => new(model.Link([name], [])[name], (_, _) => throw new Exception("host"));
        foreach (int length in new[] { 0, 3 })
        {
            var valid = Runner(length == 0 ? "Grid.None" : "Grid.Valid");
            foreach (int i in new[] { int.MinValue, -1, 0, 1, 2, 3, int.MaxValue })
                Check((bool)valid.RunChecked([i]) == (i >= 0 && i < length), $"wrong membership {length} {i}");

            var run = Runner(length == 0 ? "Grid.Vacuous" : "Grid.Scan");
            for (int miss = 0; miss <= 3; miss++)
            for (int trap = 0; trap <= 3; trap++)
            {
                // At the same index the first false skips division. At an
                // earlier index division by zero must propagate immediately.
                int count = Math.Min(length, Math.Min(miss, trap) + 1);
                bool? expected = trap < Math.Min(length, miss) ? null : miss >= length;
                int visits = 0;
                bool? actual;
                try
                {
                    actual = (bool)run.RunChecked([miss, trap], default,
                        new(count, e => { if (e.Phase == IterationPhase.Visit) visits++; }));
                }
                catch (DivideByZeroException) { actual = null; }
                Check(actual == expected && visits == count, $"wrong demand {length} {miss} {trap}");
                if (count == 0) continue;
                try
                {
                    run.RunChecked([miss, trap], default, new(count - 1));
                    throw new Exception("ignored visit quota");
                }
                catch (IterationLimitException e) { Check(e.Limit == count - 1, "wrong quota"); }
            }
        }
        return checks;
    }
}
