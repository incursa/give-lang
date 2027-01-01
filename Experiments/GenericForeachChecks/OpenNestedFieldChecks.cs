// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class OpenNestedFieldChecks
{
    private const string Inner = "public record Box<E>{E value;}";
    private const string Outer = "public record Envelope<T>{Box<T> box;}";
    private const string Api =
        "public Envelope<A> Pack<A>(A x){return Envelope<A>(Box<A>(x));}" +
        "public A Get<A>(Envelope<A> e){return e.box.value;}";
    private const string Pair = "public record Slot<X,Y>{X key;Y value;}" +
        "public record Envelope<K,V>{Slot<K,V> box;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            ++checks;
        }
        void Reject(Action action, string code)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Expected rejection " + code);
        }
        static SourceText Kit(string body) => new("namespace Kit;" + body, "Kit.gv");
        static SourceText App(string expr, string extra = "") =>
            new("namespace App;import Kit;" + extra + "public int main(){return " + expr + ";}", "App.gv");
        static string Hash(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
        static GiveModule Pin(SourceText source)
        {
            var wire = GiveModule.Create("Kit", [source]).Write();
            return GiveModule.Read(wire, Hash(wire));
        }
        void Retained(GivePackage package)
        {
            var image = EntryPackage.Read(package.Model.Write());
            var entry = image.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.Run([]).Equals(7) && runner.RunChecked([]).Equals(7), "Wrong retained value.");
        }
        void Scalar(GiveBinding binding)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            Check(ScalarRunner.Run(plan).Equals(7) && ScalarRunner.RunChecked(plan).Equals(7), "Wrong scalar value.");
        }
        void Compare(SourceText source, SourceText use)
        {
            var wire = GiveModule.Create("Kit", [source]).Write();
            var module = GiveModule.Read(wire, Hash(wire));
            Check(module.UsesNestedRecordFields && module.Write().SequenceEqual(wire), "Lost field on reload.");
            var stale = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module.v33", "give.module.v31"));
            Reject(() => GiveModule.Read(stale, Hash(stale)), "GV2128");
            var direct = new GivePackage([source, use], entries: ["App.main"]);
            var pinned = new GivePackage([use], modules: [module]);
            Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()), "Source and pinned entries differ.");
            Retained(pinned);
            Scalar(module.Link(SyntaxTree.ParseGiveText(use)));
        }

        // Formal names differ at each level. Only the position carries identity.
        var main = App("Read()");
        const string run = "public int Read(){return Envelope<int>(Box<int>(7)).box.value;}";
        foreach (string order in new[] { Inner + Outer, Outer + Inner })
            Compare(Kit(order.Replace("public", "private") + run), main);
        Compare(Kit(Pair), App("Envelope<text,int>(Slot<text,int>(\"seven\",7)).box.value"));
        const string hiddenPair = "public record Slot<X,Y>{X key;private Y value;}" +
            "public record Envelope<K,V>{private Slot<K,V> box;}" +
            "public Envelope<K,V> Wrap<K,V>(K k,V v){return Envelope<K,V>(Slot<K,V>(k,v));}" +
            "public V Pick<K,V>(Envelope<K,V> e){return e.box.value;}";
        Compare(Kit(hiddenPair), App("Pick<text,int>(Wrap<text,int>(\"seven\",7))"));
        Compare(Kit(Outer + Inner + Api), App("Get<int>(Pack<int>(7))"));

        void Deny(SourceText source, SourceText use, string code)
        {
            var module = Pin(source);
            Reject(() => new GivePackage([use, source]), code);
            Reject(() => new GivePackage([use], modules: [module]), code);
            Check(module.Link(SyntaxTree.ParseGiveText(use)).Diagnostics.Any(d => d.Code == code),
                "Scalar visibility differed for " + use.Text);
        }
        const string hiddenInner = "public record Box<E>{private E value;}";
        const string hiddenOuter = "public record Envelope<T>{private Box<T> box;}";
        var getter = App("Get<int>(Pack<int>(7))");
        var leak = App("Pack<int>(7).box.value");
        var before = new GivePackage([Kit(Inner + Outer + Api), leak]);
        foreach (string types in new[] { hiddenInner + Outer, hiddenOuter + Inner, hiddenOuter + hiddenInner })
        {
            var source = Kit(types + Api);
            Compare(source, getter);
            Deny(source, leak, "GV2090");
            Reject(() => new GivePackage([source, leak], before), "GV2090");
        }
        Retained(before);
        Deny(Kit(Inner + hiddenOuter + Api), App("Get<int>(Envelope<int>(Box<int>(7)))"), "GV2090");
        Deny(Kit(hiddenInner + Outer + Api), App("Get<int>(Envelope<int>(Box<int>(7)))"), "GV2090");

        // The client owns its outer layout. It never owns the imported representation.
        var provider = Kit(hiddenInner +
            "public Box<T> Seal<T>(T x){return Box<T>(x);}public T Unseal<T>(Box<T> b){return b.value;}");
        var box = Pin(provider);
        const string local = "private record Envelope<T>{Box<T> box;}";
        const string wrapped = "Envelope<int>(Seal<int>(7))";
        var client = App("Unseal<int>(" + wrapped + ".box)", local);
        Retained(new GivePackage([client, provider]));
        Retained(new GivePackage([client], modules: [box]));
        Scalar(box.Link(SyntaxTree.ParseGiveText(client)));
        Deny(provider, App(wrapped + ".box.value", local), "GV2090");
        Deny(provider, App("7", local + "private A Bad<A>(Envelope<A> e){return e.box.value;}"), "GV2090");

        // Relocation crosses Kit -> private wrapper -> App. A consumer's names
        // cannot reinterpret the wrapper's string alias or imported Box.
        var relay = new SourceText("namespace Relay;import Kit;" + local +
            "private A ReadBox<A>(Envelope<A> e){return Unseal<A>(e.box);}" +
            "public int Read(){return Length(ReadBox<string>(Envelope<string>(Seal<string>(\"1234567\"))));}",
            "Relay.gv");
        var relayWire = GiveModule.CreateWithImports("Relay", [relay], [box], new()).Write();
        var original = box.Write();
        var pins = GiveModule.ReadMany([(relayWire, Hash(relayWire)), (original, Hash(original))], new());
        var old = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(relayWire).Replace("give.module.v34", "give.module.v32"));
        Reject(() => GiveModule.ReadMany([(old, Hash(old)), (original, Hash(original))], new()), "GV2128");
        var final = new SourceText("namespace App;import Relay;private record string{int n;}" +
            "private record Box<X>{X other;}private record Envelope<X>{X visible;}" +
            "public int main(){return string(Box<int>(Envelope<int>(Read()).visible).other).n;}", "App.gv");
        Retained(new GivePackage([relay, final, provider]));
        Retained(new GivePackage([final], modules: pins));
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(final), pins));
        var transitive = new SourceText("namespace App;import Relay;public int main(){return Unseal(Seal(7));}",
            "App.gv");
        Reject(() => new GivePackage([transitive], modules: pins), "MS5106");
        Check(GiveModule.Link(SyntaxTree.ParseGiveText(transitive), pins).Diagnostics.Any(d => d.Code == "MS5106"),
            "Transitive helper was callable.");

        // Count shared layouts once per field. Resolve a forward chain at the depth limit.
        static string Chain(int depth, bool shared)
        {
            var fields = new List<string> { "public record L0<T>{T item;}" };
            for (int i = 1; i < depth; ++i)
            {
                string child = $"L{i - 1}<T>";
                fields.Add($"public record L{i}<T>{{{child} x;" + (shared ? child + " y;" : "") + "}");
            }
            if (!shared) fields.Reverse();
            return string.Concat(fields);
        }
        Compare(Kit(Chain(32, false)), App("7"));
        Compare(Kit(Chain(9, true)), App("7")); // 256 leaves
        Compare(Kit(Chain(10, true)), App("7")); // 512 leaves

        // Check the graph of open declarations before any specialization is requested.
        foreach (string invalid in new[]
        {
            Chain(33, false),
            "public record Slot<X,Y>{X key;Y value;}public record E<T>{Slot<T> pair;}",
            Inner + Outer.Replace("Box<T>", "Box<int>"),
            Inner + Outer.Replace("Box<T>", "Box<E>"),
            Inner + Outer.Replace("Box<T>", "Box<T,T>"),
            Pair.Replace("Slot<K,V>", "Slot<V,K>"),
            Pair.Replace("Slot<K,V>", "Slot<K,K>"),
            "public record Loop<T>{Loop<T> item;}",
            "public record Left<T>{Right<T> other;}public record Right<T>{Left<T> other;}"
        })
        {
            var source = Kit(invalid);
            Reject(() => GiveModule.Create("Kit", [source]), "GV2085");
            Reject(() => new GivePackage([App("7"), source]), "GV2085");
        }

        var mismatch = Kit(Inner + Outer + "public record Same<E>{E value;}" +
            "public Envelope<T> Bad<T>(Same<T> x){return Envelope<T>(x);}");
        Reject(() => Pin(mismatch), "GV2082");

        var owner = Kit((Inner + Outer).Replace("public", "private") +
            "private Envelope<int> Make(){return Envelope<int>(Box<int>(7));}");
        var peer = new SourceText("namespace Kit;public int Read(){return 7;}" +
            "private int Dormant(){return Make().box.value;}", "Peer.gv");
        Reject(() => new GivePackage([main, owner, peer]), "GV2084");
        Reject(() => GiveModule.Create("Kit", [peer, owner]), "GV2084");
        Console.WriteLine($"Open nested fields passed {checks} checks.");
    }
}
