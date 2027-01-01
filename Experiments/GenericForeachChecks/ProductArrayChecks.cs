// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ProductArrayChecks
{
    private const string Box = "private record Box<T>{T value;}";
    private const string Row = "private record Row{Box<int>[] data;}";
    private const string Make = "private Row Make(){return Row(Append(Box<int>[](),Box<int>(7)));}";
    private const string Raw = "private Box<int>[] Raw(){return Append(Box<int>[](),Box<int>(7));}";
    private const string Seven = "public int Read(){return 7;}";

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
        static SourceText Owner(string body) => new("namespace Kit;" + body, "Kit.gv");
        static SourceText Peer(string body) => new("namespace Kit;" + body, "Peer.gv");
        static string Hash(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
        static GiveModule Reload(byte[] wire) => GiveModule.Read(wire, Hash(wire));
        static byte[] Retag(byte[] wire, string from, string to) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module." + from, "give.module." + to));
        var app = new SourceText("namespace App;import Kit;public int main(){return Read();}", "App.gv");
        var tree = SyntaxTree.ParseGiveText(app);
        void Retained(GivePackage package)
        {
            var entry = EntryPackage.Read(package.Model.Write()).Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.Run([]).Equals(7) && runner.RunChecked([]).Equals(7), "Retained product value.");
        }
        void Scalar(GiveBinding binding)
        {
            var analysis = binding.Plan();
            var program = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(program.Write()));
            Check(ScalarRunner.Run(plan).Equals(7) && ScalarRunner.RunChecked(plan).Equals(7), "Scalar product value.");
        }
        void Compare(string body, string? peer = null)
        {
            SourceText[] files = peer == null ? [Owner(body)] : [Owner(body), Peer(peer)];
            var source = new GivePackage([app, .. files], entries: ["App.main"]);
            var wire = GiveModule.Create("Kit", [.. files.Reverse()]).Write();
            var pin = Reload(wire);
            Check(pin.Write().SequenceEqual(wire), "Product module changed on reload.");
            var pinned = new GivePackage([app], modules: [pin]);
            Check(pinned.Model.Write().SequenceEqual(source.Model.Write()), "Product pin changed entry.");
            Retained(pinned);
            Scalar(pin.Link(tree));
            Reject(() => Reload(Retag(wire, "v33", "v31")), "GV2128");
        }

        // These encodings predate the direct product array syntax.
        void Historical(string body, string version, string digest)
        {
            var wire = GiveModule.Create("Kit", [Owner(body)]).Write();
            Check(Hash(wire) == digest, "Historical pin changed.");
            Scalar(Reload(wire).Link(tree));
            Reject(() => Reload(Retag(wire, version, version == "v33" ? "v31" : "v33")), "GV2128");
        }
        Historical("private record Row{int[] data;}public int Read(){return Row(Append(int[](),7)).data[0];}",
            "v14", "93050e97592d764a89e2ce488cc469e0ce3ee143670ca37e5be1f7fc51a342fa");
        Historical(Box + "private E[] Single<E>(E x){return Append(E[](),x);}" +
            "public int Read(){return Single<Box<int>>(Box<int>(7))[0].value;}",
            "v21", "1efd3191f485bfe6572d948c1e9c879a3d0d79da8fb579838f439b8159cd36fb");
        const string closed = Box + "private record Row{Box<int> data;}";
        Historical(closed + "public int Read(){return Row(Box<int>(7)).data.value;}",
            "v33", "17cdf114448592245b7176e464798ef145ac885d0c59d034a020495188240808");
        Historical(closed + "private Row[] Make(){return Append(Row[](),Row(Box<int>(7)));}" +
            "public int Read(){return Make()[0].data.value;}",
            "v33", "586d5e7d820c38730d37d8fa7694ac80fa1f3b4bc0d555616199e9efb10a40cf");

        Compare(Box + Row + Make + """
            public int Read(){
                var before=Append(Make().data,Box<int>(4));
                var after=ReplaceAt(before,1,Box<int>(1));
                return Count(after)+before[1].value+after[1].value;
            }
            """);
        Compare(Box + Row + Seven);
        Compare(Box + "public int Read(){Box<Box<int>> [] xs=Append(Box<Box<int>>[]()," +
            "Box<Box<int>>(Box<int>(7)));return xs[0].value.value;}");
        Compare(Box + "private const Box<int>[] Rows=Append(Box<int>[](),Box<int>(7));" +
            "public int Read(){return Rows[0].value;}");
        Compare(Box + "public int Read(){return Count(Box<int>[]())+7;}");
        Compare(Box + Raw + "private int At(Box<int>[] a){return a[0].value;}public int Read(){return At(Raw());}");
        Compare(Box + Raw + "public int Read(){return if(false){Raw()[42].value}else{7};}");
        Compare(Box + "public int Read(){var xs=Append(Box<int>[](),Box<int>(4));" +
            "var ys=Append(Box<text>[](),Box<text>(\"abc\"));return xs[0].value+Length(ys[0].value);}");
        Compare(Box + Raw + "private int First(){return Raw()[0].value;}", "public int Read(){return First();}");

        void Deny(string body, string code, string? peer = null)
        {
            SourceText[] files = peer == null ? [Owner(body)] : [Owner(body), Peer(peer)];
            Reject(() => new GivePackage([app, .. files]), code);
            Reject(() => GiveModule.Create("Kit", [.. files.Reverse()]), code);
        }
        Deny(Box + Row.Replace("int", "Missing") + Seven, "GV2084");
        Deny(Box + Row.Replace("int", "int,int") + Seven, "GV2084");
        Deny(Box + "private record Other<U>{U value;}public int Read(){" +
            "var xs=Append(Box<int>[](),Other<int>(7));return 7;}", "MS5108");
        Deny(Box + Raw + "private int Idle(){var xs=ReplaceAt(Raw(),0,Box<text>(\"bad\"));return 7;}" +
            Seven, "MS5108");
        Deny(Box + Raw + "public int Read(){return if(false){Count(Append(Raw(),Box<text>(\"bad\")))}else{7};}",
            "MS5108");
        Deny(Box + Raw + "public Box<int>[] Leak(){return Raw();}" + Seven, "GV4011");

        // Wrapping an array or skipping the caller must not erase its file boundary.
        Deny(Box + Raw, "GV2084", "public int Read(){return Raw()[0].value;}");
        Deny(Box + Row + Make + Seven, "GV2084", "private int Idle(){return Count(Make().data);}");
        Deny(Box + Row + Make + Seven, "GV2084", "private int Idle(Row r){return r.data[0].value;}");
        Deny(Box + Row + Make + "private record Layer{Row rows;}private Layer Fetch(){return Layer(Make());}",
            "GV2084", "public int Read(){return Fetch().rows.data[0].value;}");

        // A client owns its array of public products. Each product's private
        // representation is still accessible only to the declaring library.
        var data = new SourceText("namespace Data;public record Vault<E>{private E item;}" +
            "public Vault<T> Seal<T>(T x){return Vault<T>(x);}public T Open<T>(Vault<T> x){return x.item;}", "Data.gv");
        var library = GiveModule.Create("Data", [data]);
        var dependency = library.Write();
        const string factory = "import Data;private record Batch{Vault<int>[] data;}" +
            "private Batch Get(){return Batch(Append(Vault<int>[](),Seal<int>(7)));}";
        var owner = Owner(factory);
        var peer = Peer("public int Read(){var rows=ReplaceAt(Get().data,0,Seal<int>(6));" +
            "return Count(rows)+Open<int>(rows[0]);}");
        var direct = new GivePackage([app, owner, data, peer], entries: ["App.main"]);
        Retained(direct);
        var wire = GiveModule.CreateWithImports("Kit", [peer, owner], [library], new()).Write();
        var pins = GiveModule.ReadMany([(wire, Hash(wire)), (dependency, Hash(dependency))], new());
        Retained(new GivePackage([app], modules: pins));
        Scalar(GiveModule.Link(tree, pins));
        var old = Retag(wire, "v34", "v32");
        Reject(() => GiveModule.ReadMany([(old, Hash(old)), (dependency, Hash(dependency))], new()), "GV2128");
        var leak = Peer("public int Read(){return Get().data[0].item;}");
        Reject(() => new GivePackage([owner, data, leak, app], direct), "GV2090");
        Reject(() => GiveModule.CreateWithImports("Kit", [owner, leak], [library], new()), "GV2090");
        var forged = Owner(factory.Replace("Seal<int>", "Vault<int>"));
        int column = forged.Text.LastIndexOf("Vault<int>(7)", StringComparison.Ordinal) + 1;
        string denied = $"Kit.gv(1,{column}): error GV2090";
        Reject(() => new GivePackage([forged, peer, app], modules: [library]), denied);
        Reject(() => new GivePackage([forged, data, peer, app], direct), denied);
        var wrong = Owner(factory.Replace("Seal<int>(7)", "Seal<text>(\"seven\")"));
        int value = wrong.Text.IndexOf("Seal<text>", StringComparison.Ordinal) + 1;
        Reject(() => new GivePackage([wrong, peer, app], modules: [library]),
            $"Kit.gv(1,{value}): error MS5108");
        Reject(() => GiveModule.CreateWithImports("Kit", [forged, peer], [library], new()), "GV2090");
        // The first type argument affects identity even though the only stored field is Y.
        var labels = new SourceText("namespace Data;public record Stamp<X,Y>{Y tag;}", "Data.gv");
        var stamps = GiveModule.Create("Data", [labels]);
        var tag = stamps.Write();
        const string read = "public int Read(){return Raw()[0].tag;}";
        foreach (string first in new[] { "int", "Stamp<int,int>", "Box<int>", "Stamp<Box<int>,int>", "Local" })
        {
            string type = $"Stamp<{first},int>";
            string prefix = "import Data;" + Box + "private record Local{Box<int> row;}" +
                $"private {type}[] Raw(){{return Append({type}[](),{type}(7));}}";
            var one = Owner(prefix + read);
            var whole = GiveModule.CreateWithImports("Kit", [one], [stamps], new()).Write();
            var all = GiveModule.ReadMany([(tag, Hash(tag)), (whole, Hash(whole))], new());
            Retained(new GivePackage([app], modules: all));
            Scalar(GiveModule.Link(tree, all));

            var head = Owner(prefix);
            var tail = Peer(read);
            if (first is "int" or "Stamp<int,int>")
            {
                var split = GiveModule.CreateWithImports("Kit", [tail, head], [stamps], new()).Write();
                var group = GiveModule.ReadMany([(tag, Hash(tag)), (split, Hash(split))], new());
                Retained(new GivePackage([labels, head, tail, app]));
                Scalar(GiveModule.Link(tree, group));
            }
            else
            {
                Reject(() => new GivePackage([app, head, tail, labels]), "GV2084");
                Reject(() => new GivePackage([tail, head, app], modules: [stamps]), "GV2084");
                Reject(() => GiveModule.CreateWithImports("Kit", [tail, head], [stamps], new()), "GV2084");
                var unused = Peer(Seven + "private int CountRows(){return Count(Raw());}");
                Reject(() => new GivePackage([app, head, unused, labels]), "GV2084");
            }
        }
        Console.WriteLine($"Product arrays passed {checks} checks.");
    }
}
