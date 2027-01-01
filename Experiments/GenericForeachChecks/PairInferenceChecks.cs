// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PairInferenceChecks
{
    public static void Run()
    {
        var source = new SourceText("""
            namespace Tables;
            public record Table<A,B>{private A[] keys;private B[] values;}
            public Table<K,V> Start<K,V>(){return Table<K,V>(K[](),V[]());}
            public Table<K,V> Put<K,V>(Table<K,V> d,K key,V item){
                return Table<K,V>(Append(d.keys,key),Append(d.values,item));
            }
            public V At<K,V>(Table<K,V> d,int index){return d.values[index];}
            public V[] Items<K,V>(Table<K,V> d){return d.values;}
            public V First<K,V>(K[] keys,V[] items){return items[0];}
            public K Left<K,V>(V item,K key){return key;}
            public K Only<K,V>(K key){return key;}
            public bool Same<K,V>(K x,V value,K y){return x==y;}
            """, "Tables.gv");
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }
        static string Pin(byte[] image) => Convert.ToHexStringLower(SHA256.HashData(image));
        static SourceText App(string code, string declarations = "") =>
            new("namespace App;import Tables;" + declarations + "public int main(int n){" + code + "}", "App.gv");
        var bytes = GiveModule.Create("Tables", [source]).Write();
        var module = GiveModule.Read(bytes, Pin(bytes));
        Check(module.Write().SequenceEqual(bytes) && !module.UsesInferredCalls, "Explicit template pin changed.");

        static string Scalar(GiveBinding binding, int expected)
        {
            var result = binding.Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            if (!ScalarRunner.Run(plan, 7).Equals(expected) || !ScalarRunner.RunChecked(plan, 7).Equals(expected))
                throw new Exception("Incorrect scalar result.");
            return plan.Write();
        }
        void Retained(GivePackage package, int expected)
        {
            var entry = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.RunChecked([7]).Equals(expected) && runner.Run([7]).Equals(expected), "Wrong package result.");
        }
        void Compare(string code, string types, int expected, string declarations = "")
        {
            var explicitFile = App(code.Replace("?", "<" + types + ">", StringComparison.Ordinal), declarations);
            var file = App(code.Replace("?", "", StringComparison.Ordinal), declarations);
            var direct = new GivePackage([source, file]);
            var pinned = new GivePackage([file], modules: [module]);
            var baseline = new GivePackage([explicitFile], modules: [module]);
            var image = baseline.Model.Write();
            Check(image.SequenceEqual(direct.Model.Write()) && image.SequenceEqual(pinned.Model.Write()), "Changed retained plan.");
            Retained(pinned, expected);
            var tree = pinned.SourceTree(file.Path)!;
            Check(tree.ToFullString() == file.Text, "Changed source.");
            int seen = 0;
            foreach (var call in tree.Root.DescendantNodes().OfType<InvocationSyntax>())
            {
                var type = pinned.InferredArgumentAt(file.Path, call.Name.Span);
                if (type == null) continue;
                Check(type == types && call.TypeArgument == null &&
                    direct.InferredArgumentAt(file.Path, call.Name.Span) == types, "Wrong inferred pair at " + call.Name.Text);
                seen++;
            }
            Check(seen == code.Count(c => c == '?'), "Wrong inferred call count.");
            Check(Scalar(module.Link(tree), expected) ==
                Scalar(module.Link(baseline.SourceTree(explicitFile.Path)!), expected), "Changed scalar plan.");
        }
        Compare("return At?(Put?(Start<text,int>(),\"a\",n),0);", "text,int", 7);
        Compare("var d=Put?(Start<int,int>(),0,n);return At?(d,0);", "int,int", 7);
        Compare("return Left?(\"item\",n);", "int,text", 7);
        Compare("var d=Put?(Start<text,int>(),\"a\",n);return First?(text[](),Items?(d));", "text,int", 7);
        Compare("var v=At?(Put?(Start<int,Cost>(),n,Cost(n)),0);return v.amount;", "int,Cost", 7,
            "private record Cost{int amount;}");

        void Invalid(Action action, string reason, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception(reason);
        }
        void Reject(string body, string code = "GV2084", string declarations = "")
        {
            var file = App(body, declarations);
            Invalid(() => new GivePackage([file, source]), body, code);
            Invalid(() => new GivePackage([file], modules: [module]), body, code);
        }
        Reject("Table<int,int> d=Start();return n;");
        Reject("return Only(n);");
        Reject("var d=Table(text[](),int[]());return n;");
        Reject("var x=Left(unknown,n);return n;", "MS5105");
        Reject("var ok=Same(n,true,3L);return n;");
        Compare("return Left?(n,byte(n)).value;", "byte,int", 7, "private record byte{int value;}");
        Reject("var d=Put(Start<text,int>(),n,n);return n;");
        Reject("var d=Put(Start<text,int>(),\"k\",3L);return n;");
        Reject("return At(Start<text,int>(),false);");
        Compare("return Left?(Read(n),n);", "int,int", 7, "private int Read(int x){return x;}");
        Reject("return Left(Missing(n),n);", "MS5106");
        Reject("var d=Put(Start<int,Cost>(),n,Other(n));return n;", declarations:
            "private record Cost{int amount;}private record Other{int amount;}");
        Reject("var d=Start<text,int>();return Count(d.values);", "GV2090");
        Reject("var d=Table<text,int>(text[](),int[]());return n;", "GV2090");
        Reject("var ok=Same(Cost(n),1,Cost(n));return n;", "GV2089", "private record Cost{int amount;}");

        // A call at the same position must be rebound when a pin changes
        // which parameter the first input supplies.
        var swap = new SourceText(source.Text.Replace("Left<K,V>(V item,K key){return key;}",
            "Left<K,V>(K item,V key){return item;}", StringComparison.Ordinal), source.Path);
        var swapModule = GiveModule.Create("Tables", [swap]);
        var edit = App("var v=Left(true,n);return n;");
        var old = new GivePackage([edit], modules: [module]);
        var warm = new GivePackage([edit], old, modules: [swapModule]);
        var span = new TextSpan(edit.Text.IndexOf("Left(", StringComparison.Ordinal), 4);
        Check(old.InferredArgumentAt(edit.Path, span) == "int,bool" &&
            warm.InferredArgumentAt(edit.Path, span) == "bool,int", "Stale formal order.");
        Check(warm.Model.Write().SequenceEqual(new GivePackage([edit], modules: [swapModule]).Model.Write()),
            "Stale closed definitions.");
        Invalid(() => new GivePackage(GiveTextMode.LegacyExpansion, [edit], modules: [module]), "Legacy inference.", "GV2127");
        var supplier = new SourceText("namespace Store;public record Cost{int amount;}", "Store.gv");
        var foreign = new SourceText("namespace App;import Tables;import Store;" +
            "private int Price(Cost c){return Left(c,1);}public int main(int n){return n;}", "App.gv");
        var imported = new GivePackage([supplier, foreign], modules: [module]);
        var left = new TextSpan(foreign.Text.IndexOf("Left(", StringComparison.Ordinal), 4);
        Check(imported.InferredArgumentAt(foreign.Path, left) == "int,Cost", "Missing imported type in dormant body.");
        var tables = App("var tab=Put(Start<int,Cost>(),n,Cost(n));return At(tab,0).amount;", "import Store;");
        Retained(new GivePackage([supplier, tables], modules: [module]), 7);
        var mismatch = new SourceText(tables.Text.Replace("Cost(n)", "Other(n)").Replace("public int main",
            "private record Other{int amount;}public int main"), tables.Path);
        Invalid(() => new GivePackage([supplier, mismatch], modules: [module]), "Accepted an unrelated row.", "GV2084");

        // Both private leaves must relocate independently, even if a client
        // has unrelated declarations with exactly the same spellings.
        var wrapper = new SourceText("""
            namespace Wrapper;import Tables;
            private record Key{int code;}private record Cost{int amount;}
            public int Read(int n){
                var d=Put(Start<Key,Cost>(),Key(n),Cost(n));
                var value=At(d,0);return value.amount;
            }
            """, "Wrapper.gv");
        var wire = GiveModule.CreateWithImports("Wrapper", [wrapper], [module], new()).Write();
        Check(Encoding.UTF8.GetString(wire).Contains("give.module.v32", StringComparison.Ordinal), "Missing inference gate.");
        var retagged = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module.v32",
            "give.module.v30", StringComparison.Ordinal));
        Invalid(() => GiveModule.ReadMany([(retagged, Pin(retagged)), (bytes, Pin(bytes))], new()),
            "Forged prior version.", "GV2127");
        var pins = GiveModule.ReadMany([(wire, Pin(wire)), (bytes, Pin(bytes))], new());
        var client = new SourceText("namespace App;import Wrapper;private record Key{int x;}" +
            "private record Cost{int y;}public int main(int n){return Read(n);}", "App.gv");
        Retained(new GivePackage([client], modules: pins), 7);
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), 7);
        var hidden = new SourceText("namespace App;import Wrapper;public int main(int n){return Left(true,n);}", "App.gv");
        Invalid(() => new GivePackage([hidden], modules: pins), "Transitive import leaked.");
        Check(!GiveModule.Link(SyntaxTree.ParseGiveText(hidden), pins).Diagnostics.IsEmpty, "Scalar import leaked.");
        Console.WriteLine($"Pair inference passed {checks} checks.");
    }
}
