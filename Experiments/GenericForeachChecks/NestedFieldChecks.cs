// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class NestedFieldChecks
{
    private const string Box = "private record Box<T>{T value;}";
    private const string Row = "private record Row{Box<int> data;}";
    private const string Make = "private Row Make(){return Row(Box<int>(7));}";
    private const string Many = "private Row[] Many(){return Append(Row[](),Make());}";
    private const string Read = "public int Read(){return Make().data.value;}";
    private const string Seven = "public int Read(){return 7;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            ++checks;
        }
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Expected rejection " + reason);
        }
        static SourceText Owner(string body) => new("namespace Kit;" + body, "Kit.gv");
        static SourceText Peer(string body) => new("namespace Kit;" + body, "Peer.gv");
        static string Hash(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
        static GiveModule Reload(byte[] wire) => GiveModule.Read(wire, Hash(wire));
        static byte[] Retag(byte[] wire, string oldTag, string newTag) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module." + oldTag,
                "give.module." + newTag, StringComparison.Ordinal));
        var app = new SourceText("namespace App;import Kit;public int main(){return Read();}", "App.gv");
        var tree = SyntaxTree.ParseGiveText(app);
        void Scalar(GiveBinding binding)
        {
            var result = binding.Plan();
            var program = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(program.Write()));
            Check(ScalarRunner.Run(plan).Equals(7) && ScalarRunner.RunChecked(plan).Equals(7),
                "Scalar nested field changed.");
        }
        void Retained(GivePackage package)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call."));
            Check(runner.Run([]).Equals(7) && runner.RunChecked([]).Equals(7),
                "Retained nested field changed.");
        }
        void Compare(SourceText owner, params SourceText[] peers)
        {
            var direct = new GivePackage([app, owner, .. peers], entries: ["App.main"]);
            var reverse = new GivePackage([.. peers, owner, app], direct, entries: ["App.main"]);
            Check(direct.Model.Write().SequenceEqual(reverse.Model.Write()), "Reordering changed binding.");
            if (peers.Length > 0)
            {
                var visible = reverse.VisibleFrom(peers[0].Path).Select(s => s.Declaration).ToArray();
                Check(visible.OfType<FunctionSyntax>().Select(f => f.Name.Text).SequenceEqual(["Head"]) &&
                    !visible.OfType<TypeDeclarationSyntax>().Any(), "Lookup exposed a private layout.");
            }
            Retained(reverse);
            var bytes = GiveModule.Create("Kit", [owner, .. peers]).Write();
            Check(bytes.SequenceEqual(GiveModule.Create("Kit", [.. peers, owner]).Write()), "Order changed pin.");
            var pin = Reload(bytes);
            Check(pin.Write().SequenceEqual(bytes), "Nested module changed on reload.");
            Reject(() => Reload(Retag(bytes, "v33", "v31")), "GV2128");
            var pinned = new GivePackage([app], modules: [pin]);
            Check(pinned.Model.Write().SequenceEqual(direct.Model.Write()), "Pin changed compiled entries.");
            Retained(pinned);
            Scalar(pin.Link(tree));
        }

        // Digest controls from before applied types were accepted in ordinary fields.
        void Historical(string body, string version, string hash)
        {
            var bytes = GiveModule.Create("Kit", [Owner(body)]).Write();
            Check(Hash(bytes) == hash, "Historical pin changed.");
            Scalar(Reload(bytes).Link(tree));
            Reject(() => Reload(Retag(bytes, version, "v33")), "GV2128");
        }
        Historical("private record Cell{int value;}private record Row{Cell data;}" +
            "public int Read(){return Row(Cell(7)).data.value;}", "v4",
            "a39267e2705354041cc80c9f7c8e9445728c318918a9aa595a19ffb41eb152b0");
        Historical("private record Row{int[] data;}public int Read(){return Row(Append(int[](),7)).data[0];}",
            "v14", "93050e97592d764a89e2ce488cc469e0ce3ee143670ca37e5be1f7fc51a342fa");
        Historical("private record Shelf<T>{T[] items;}public int Read(){return Shelf<int>(Append(int[](),7)).items[0];}",
            "v14", "20a671231f7aa14d0138786cdea88878d905ed56257555185fa04589845ccf5f");

        const string product = Box + Row + Make;
        Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(Owner(product + Read.Replace("Read", "main")))));
        Compare(Owner(product + Read));
        Compare(Owner(Box + "private record Row{Box<Box<int>> data;}" +
            "public int Read(){return Row(Box<Box<int>>(Box<int>(7))).data.value.value;}"));
        Compare(Owner(Box + "public int Read(){return Box<int>(7).value;}"));
        Compare(Owner(Box.Replace("T value", "private T value") + Row + Make + Many +
            "private int Head(){return Many()[0].data.value;}"), Peer("public int Read(){return Head();}"));
        Compare(Owner(product + "private T Keep<T>(T x){return x;}" +
            "public int Read(){return Keep(Make()).data.value;}"));

        // Check declarations even when no edge from the public function reaches them.
        void Deny(string body, string reason, string? peer = null)
        {
            SourceText[] files = peer == null ? [Owner(body)] : [Owner(body), Peer(peer)];
            Reject(() => new GivePackage([app, .. files]), reason);
            Reject(() => GiveModule.Create("Kit", [.. files.Reverse()]), reason);
        }
        Deny(Box + "private record Row{Box<int,int> data;}" + Seven, "GV2084");
        Deny(Box + "private record Row{Box<Missing> data;}" + Seven, "GV2084");
        Deny(Box + "private record Row{Box<Row> data;}" + Seven, "GV2004");
        Deny(Box + Row + "private Row Bad(){return Row(Box<text>(\"wrong\"));}" + Seven, "MS5108");
        foreach (string access in new[] { "public", "internal" })
            Deny(Box + Row.Replace("private", access) + Seven, "GV4011");
        Deny(product, "GV2084", Read);
        Deny(product, "GV2084", "public int Read(){return if(false){Make().data.value}else{7};}");
        Deny(product + Many, "GV2084", "public int Read(){return if(false){Many()[0].data.value}else{7};}");
        Deny(product + Seven, "GV2084", "private int Dead(){var ignored=Make();return 1;}");
        Deny(product + Seven, "GV2084", "private int Dead(Row[] xs){return xs[0].data.value;}");
        Deny(product + Seven, "GV2084", "private record Layer{Row[] rows;}");
        Deny(product + Seven, "GV2084",
            "private T[] Empty<T>(){return T[]();}private int Dead(){return Count(Empty<Row>());}");
        Deny(product + "public int Read(){return Leak(Make());}", "GV2084",
            "private int Leak(Row r){return r.data.value;}");
        Deny(Box + Row + "private const Row Saved=Row(Box<int>(7));", "GV2084",
            "public int Read(){return Saved.data.value;}");
        Deny(product + Many + "private record Layer{Row[] rows;}private Layer Wrap(){return Layer(Many());}",
            "GV2084", "public int Read(){return Wrap().rows[0].data.value;}");

        // A previously ordinary layout can become file-private without changing the caller.
        var ordinary = Owner("private record Cell{int value;}private record Row{Cell data;}" +
            "private Row Make(){return Row(Cell(7));}");
        var peer = Peer(Read);
        var original = new GivePackage([app, peer, ordinary], entries: ["App.main"]);
        Reject(() => new GivePackage([app, peer, Owner(product)], original, entries: ["App.main"]), "GV2084");
        Retained(original);

        // A dormant private field is checked but adds no new retained ports.
        // The module needs the owner even if the executable omits the field.
        var origin = new SourceText("namespace Origin;public record Token{int key;}", "Origin.gv");
        var borrowed = Owner("import Origin;" + Box + "private record Row{Box<Token> data;}" + Seven);
        var dormant = new GivePackage([origin, borrowed, app], entries: ["App.main"]);
        var simple = new GivePackage([origin, Owner("import Origin;" + Seven), app], entries: ["App.main"]);
        Check(dormant.Model.Write().SequenceEqual(simple.Model.Write()), "Dormant owner changed the model.");
        Retained(dormant);
        var token = GiveModule.Create("Origin", [origin]);
        var stored = GiveModule.CreateWithImports("Kit", [borrowed], [token], new());
        var storedApp = new GivePackage([app], modules: [stored, token], entries: ["App.main"]);
        Check(storedApp.Model.Write().SequenceEqual(simple.Model.Write()), "Packing changed dormant demand.");
        Retained(storedApp);
        Reject(() => GiveModule.Link(tree, [stored, token]), "GV2130");

        // A public product can travel between peers. Its representation stays with Data.
        const string library = "namespace Data;public record Vault<E>{private E item;}" +
            "public Vault<T> Seal<T>(T x){return Vault<T>(x);}public T Open<T>(Vault<T> x){return x.item;}";
        var data = new SourceText(library, "Data.gv");
        var vault = GiveModule.Create("Data", [data]);
        var dependency = vault.Write();
        const string maker = "import Data;private record Row{Vault<int> data;}" +
            "private Row Make(){return Row(Seal<int>(7));}";
        void Imported(SourceText file, SourceText use, string stale)
        {
            var direct = new GivePackage([app, data, file, use], entries: ["App.main"]);
            var warm = new GivePackage([use, file, data, app], direct, entries: ["App.main"]);
            Check(direct.Model.Write().SequenceEqual(warm.Model.Write()), "Reordered template owner.");
            Retained(warm);
            var wire = GiveModule.CreateWithImports("Kit", [use, file], [vault], new()).Write();
            var altered = Retag(wire, "v34", stale);
            Reject(() => GiveModule.ReadMany([(altered, Hash(altered)), (dependency, Hash(dependency))], new()),
                "GV2128");
            var pins = GiveModule.ReadMany([(wire, Hash(wire)), (dependency, Hash(dependency))], new());
            Retained(new GivePackage([app], modules: pins));
            Scalar(GiveModule.Link(tree, pins));
        }
        // Inference would normally select v32. This field requires v34 instead.
        Imported(Owner(maker.Replace("Seal<int>", "Seal")),
            Peer("public int Read(){return Open(Make().data);}"), "v32");
        var owner = Owner(maker + Many);
        Imported(owner, Peer("public int Read(){return Open<int>(Many()[0].data);}"), "v22");

        var leak = Peer("public int Read(){return Make().data.item;}");
        var open = new SourceText(library.Replace("private E", "E"), data.Path);
        var before = new GivePackage([owner, leak, open, app], entries: ["App.main"]);
        Retained(before);
        Reject(() => new GivePackage([owner, leak, data, app], before, entries: ["App.main"]), "GV2090");
        Reject(() => GiveModule.Read(dependency, Hash(GiveModule.Create("Data", [open]).Write())), "pin");
        foreach (var violation in new[] { leak, Peer(Seven + "private Row Bad(){return Row(Vault<int>(7));}") })
        {
            Reject(() => new GivePackage([owner, violation, app], modules: [vault]), "GV2090");
            Reject(() => GiveModule.CreateWithImports("Kit", [owner, violation], [vault], new()), "GV2090");
        }
        Console.WriteLine($"Nested fields passed {checks} checks.");
    }
}
