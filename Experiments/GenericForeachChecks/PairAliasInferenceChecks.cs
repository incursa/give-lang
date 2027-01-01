// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PairAliasInferenceChecks
{
    public static void Run()
    {
        const string pick = "public V Pick<K,V>(K key,V item){return item;}";
        var library = new SourceText("namespace Pairs;" + pick +
            "public record Pair<K,V>{K key;V item;}" +
            "public Pair<K,V> Make<K,V>(K k,V v){return Pair<K,V>(k,v);}" +
            "public V Get<K,V>(Pair<K,V> p,K key){return p.item;}" +
            "public V First<K,V>(K[] keys,V[] items){return items[0];}", "Pairs.gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static GiveModule Load(string name, SourceText file)
        {
            var bytes = GiveModule.Create(name, [file]).Write();
            return GiveModule.Read(bytes, Pin(bytes));
        }
        var pairs = Load("Pairs", library);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        static TextSpan At(SourceText file, string call) =>
            new(file.Text.IndexOf(call + "(", StringComparison.Ordinal), call.Length);
        static SourceText Client(string body) => new("namespace App;import Pairs;" + body, "App.gv");
        void RunPackage(GivePackage package)
        {
            var entry = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.Run([7]).Equals(7) && runner.RunChecked([7]).Equals(7), "Retained result.");
        }
        string Scalar(GiveBinding binding)
        {
            var result = binding.Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.Run(plan, 7).Equals(7) && ScalarRunner.RunChecked(plan, 7).Equals(7), "Scalar result.");
            return plan.Write();
        }
        void Compare(string body, string call = "Pick", string actual = "text,int", string declarations = "")
        {
            SourceText Code(string arguments) => Client(declarations + "public int main(int n){" +
                body.Replace("?", arguments, StringComparison.Ordinal) + "}");
            var file = Code("");
            var explicitFile = Code("<" + actual + ">");
            var direct = new GivePackage([library, file]);
            var pinned = new GivePackage([file], modules: [pairs]);
            var span = At(file, call);
            Check(direct.InferredArgumentAt(file.Path, span) == actual &&
                pinned.InferredArgumentAt(file.Path, span) == actual, "Wrong canonical arguments for " + body);
            var baseline = new GivePackage([explicitFile], modules: [pairs]);
            Check(direct.Model.Write().SequenceEqual(baseline.Model.Write()) &&
                pinned.Model.Write().SequenceEqual(baseline.Model.Write()), "Package changed for " + body);
            RunPackage(pinned);
            Check(Scalar(pairs.Link(pinned.SourceTree(file.Path)!)) == Scalar(pairs.Link(baseline.SourceTree(file.Path)!)),
                "Scalar changed for " + body);
        }
        Compare("string k=\"a\";return Pick?(k,n);");
        Compare("string string=\"a\";return Pick?(string,n);");
        Compare("string k=\"a\";return Pick?(k,n);", declarations: "private int string(int n){return n;}");
        Compare("return Get?(Make<string,int>(\"a\",n),\"a\");", "Get");
        Compare("var d=Make<string,int>(\"a\",n);return Pick?(d.key,d.item);");
        Compare("return First?(string[](),Append(int[](),n));", "First");
        Compare("string k=\"a\";return Echo(Pick?(k,n));", declarations: "private T Echo<T>(T x){return x;}");
        Compare("string k=\"a\";return Pick?(Echo(k),n);", declarations: "private T Echo<T>(T x){return x;}");
        Compare("string v=\"a\";var a=Pick?(n,v);return n;", actual: "int,text");
        Compare("text k=\"a\";return Pick?(k,n);", declarations: "private record string{int x;}");

        // No initializer or active call can supply the parameter's type.
        // The unchanged dormant use must follow edits to the rest of its scope.
        const string dormant = "private int Idle(string k){return Pick(k,1);}public int main(int n){return n;}";
        var file = Client(dormant);
        var site = At(file, "Pick");
        var previous = new GivePackage([file], modules: [pairs]);
        Check(previous.InferredArgumentAt(file.Path, site) == "text,int", "Missing dormant decision.");
        void Shadow(ImmutableArray<SourceText> files, ImmutableArray<GiveModule> modules)
        {
            var current = files.Single(f => f.Text.Contains("Pick(k,1)", StringComparison.Ordinal));
            var cold = new GivePackage(files, modules: modules);
            var warm = new GivePackage(files, previous, modules: modules);
            var span = At(current, "Pick");
            Check(cold.InferredArgumentAt(current.Path, span) == "string,int" &&
                warm.InferredArgumentAt(current.Path, span) == "string,int" &&
                warm.Model.Write().SequenceEqual(cold.Model.Write()), "A record called string was treated as text.");
            RunPackage(warm);
        }
        const string record = "record string{int x;}";
        Shadow([Client("private " + record + dormant)], [pairs]);
        var nominal = Client("private " + record + "public int main(int n){return Pick<string,int>(string(n),n);}");
        RunPackage(new GivePackage([nominal], modules: [pairs]));
        Scalar(pairs.Link(SyntaxTree.ParseGiveText(nominal)));
        Shadow([file, new("namespace App;private " + record, "Sibling.gv")], [pairs]);
        var dependency = new SourceText("namespace Domain;public " + record, "Domain.gv");
        var domain = Load("Domain", dependency);
        var edge = new SourceText("namespace App;import Domain;private int Extra(int n){return n;}", "Sibling.gv");
        void ImportedShadow(ImmutableArray<SourceText> sources, ImmutableArray<GiveModule> modules)
        {
            var cold = new GivePackage(sources, modules: modules);
            var rebound = new GivePackage(sources, previous, modules: modules);
            Check(cold.InferredArgumentAt(file.Path, site) == "string,int" &&
                rebound.InferredArgumentAt(file.Path, site) == "string,int" &&
                rebound.Model.Write().SequenceEqual(cold.Model.Write()), "Imported string became text.");
            RunPackage(rebound);
        }
        ImportedShadow([file, edge, dependency], [pairs]);
        ImportedShadow([file, edge], [domain, pairs]);
        var renamed = Load("Domain", new("namespace Domain;public record Label{int x;}", dependency.Path));
        previous = new GivePackage([file, edge], modules: [renamed, pairs]);
        ImportedShadow([file, edge], [domain, pairs]);
        var hidden = Load("Domain", new("namespace Domain;private " + record + "public int Info(int x){return x;}", dependency.Path));
        var warm = new GivePackage([file, edge], previous, modules: [hidden, pairs]);
        Check(warm.Model.Write().SequenceEqual(new GivePackage([file, edge], modules: [hidden, pairs]).Model.Write()) &&
            warm.InferredArgumentAt(file.Path, site) == "text,int", "A hidden record changed the alias.");
        Check(previous.InferredArgumentAt(file.Path, site) == "text,int", "Prior snapshot changed.");

        // The import and the pair call are in different physical files.
        // The consumer's own record must not change the wrapper's meaning.
        var api = new SourceText("namespace Wrapper;import Pairs;public int Read(int n){return Lookup(\"a\",n);}", "A.gv");
        var impl = new SourceText("namespace Wrapper;private int Lookup(string k,int n){return Pick(k,n);}", "B.gv");
        var wire = GiveModule.CreateWithImports("Wrapper", [api, impl], [pairs], new()).Write();
        var image = pairs.Write();
        var pins = GiveModule.ReadMany([(wire, Pin(wire)), (image, Pin(image))], new());
        Check(pins.Single(p => p.Name == "Wrapper").UsesInferredCalls, "Wrapper lost inference metadata.");
        var buyer = new SourceText("namespace App;import Wrapper;private " + record +
            "public int main(int n){return Read(n);}", "Buyer.gv");
        RunPackage(new GivePackage([buyer, impl, library, api]));
        RunPackage(new GivePackage([buyer], modules: pins));
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(buyer), pins));
        Console.WriteLine($"Pair aliases passed {checks} checks.");
    }
}
