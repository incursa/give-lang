// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PrivateRecordModuleChecks
{
    private const string Parcel = "private record Parcel<T>{T zone;T items;}";
    private const string Helper = "private int GetCost(Parcel<int> order){return order.zone+order.items;}";
    private const string Cost = "public int Cost(int zone,int items){return GetCost(Parcel<int>(zone,items));}";
    private const string Plain = Parcel + Helper + Cost;
    private const string Unused = "private int Probe(){return Count(int[]());}";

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
        static SourceText Freight(string source, string path = "Freight.gv") => new("namespace Freight;" + source, path);
        static SourceText Client(string declarations = "", string expression = "Cost(3,13)") =>
            new("namespace App;import Freight;" + declarations + "public int main(){return " + expression + ";}", "App.gv");
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Retained(GivePackage package, int expected)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var entry = model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host call."));
            Check(runner.Run([]).Equals(expected) && runner.RunChecked([]).Equals(expected), "Retained cost.");
        }
        void Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var replay = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
            Check(ScalarRunner.Run(replay).Equals(expected) && ScalarRunner.RunChecked(replay).Equals(expected),
                "Scalar cost.");
        }
        var app = Client();
        var tree = SyntaxTree.ParseGiveText(app);
        GiveModule Compare(string body, int expected, string? peer = null)
        {
            SourceText[] files = peer == null ? [Freight(body)] : [Freight(body), Freight(peer, "Peer.gv")];
            var direct = new GivePackage([app, .. files], entries: ["App.main"]);
            var bytes = GiveModule.Create("Freight", [.. files.Reverse()]).Write();
            var pin = GiveModule.Read(bytes, Hash(bytes));
            Check(pin.Write().SequenceEqual(bytes), "Module changed on reload.");
            var doc = JsonElement.Parse(bytes);
            Check(doc.GetProperty("types").GetArrayLength() == 0 &&
                doc.GetProperty("exports").EnumerateArray().Single().GetProperty("name").GetString() == "Cost",
                "Private representation became public.");
            var pinned = new GivePackage([app], modules: [pin]);
            Check(pinned.VisibleFrom(app.Path).Single().Declaration is FunctionSyntax { Name.Text: "Cost" },
                "Private symbol reached lookup.");
            Check(pinned.Model.Write().SequenceEqual(direct.Model.Write()), "Source and pin entries differ.");
            Retained(pinned, expected);
            Scalar(pin.Link(tree), expected);
            Scalar(GiveModule.Link(tree, [pin]), expected);
            return pin;
        }

        // An unused array must not be needed to enter the record layout path.
        var plain = Compare(Plain, 16);
        var control = Compare(Plain + Unused, 16);
        Check(Hash(control.Write()) == "a12d93af2ba64cc3ab6483df9283f20e36adc155b476907f9a16f39cd98bc1a0",
            "Existing v14 array control changed.");
        byte[] Executable(GiveModule module) => new GivePackage([app], modules: [module]).Model.Write();
        Check(Executable(plain).SequenceEqual(Executable(control)), "Unused helper changed compiled entries.");
        Reject(() => GiveModule.Read(plain.Write(), Hash(control.Write())), "pin");
        Compare(Parcel + """
            private int GetCost(Parcel<int> order){
                var cases=(order.items+11)/12;
                var rate=if(order.zone==1){1}else{3};
                return Require(order.items>0,cases*rate+if(order.zone==3){20}else{0});
            }
            """ + Cost, 26);
        Compare(Parcel.Replace("T zone", "private T zone") + Helper + Cost, 16);
        Compare(Parcel + Helper + "private int Relay(int z,int n){return GetCost(Parcel<int>(z,n));}", 16,
            "public int Cost(int z,int n){return Relay(z,n);}");
        Compare(Parcel + "public int Cost(int z,int n){return z+n;}", 16);
        Compare(Parcel + "private const Parcel<int> Saved=Parcel<int>(3,13);" +
            "public int Cost(int z,int n){return Saved.zone+Saved.items;}", 16);
        Compare(Parcel + "private Z View<Z>(Parcel<Z> p){return p.zone;}" +
            "public int Cost(int z,int n){return View<int>(Parcel<int>(z,n));}", 3);

        // Local names on the consumer side cannot change the library's type alias.
        var alias = Compare(Parcel + "public int Cost(int z,int n){return Length(Parcel<string>(\"zone\",\"abc\").zone)+n;}", 17);
        var collision = Client("private record string{int count;}private record Parcel<X>{X local;}",
            "Parcel<int>(string(Cost(3,13)).count).local");
        Retained(new GivePackage([collision], modules: [alias]), 17);
        Scalar(alias.Link(SyntaxTree.ParseGiveText(collision)), 17);

        const string pair = "private record Parcel<K,V>{K zone;V items;}" +
            "private V Last<K,V>(Parcel<K,V> x){return x.items;}" +
            "public int Cost(int z,int n){return Last(Parcel<text,int>(\"zone\",n));}";
        Compare(pair, 13);
        Compare(pair + Unused, 13);

        // The scoped reader checks use of the new layout independently of the supplied pin.
        static byte[] Retag(byte[] wire, string oldTag, string newTag) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module." + oldTag, "give.module." + newTag));
        foreach (var forged in new[] { Retag(plain.Write(), "v33", "v11"), Retag(control.Write(), "v14", "v33") })
            Reject(() => GiveModule.Read(forged, Hash(forged)), "GV2128");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [Freight(Plain), app]), "GV2085");
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [app], modules: [plain]), "GV2128");
        Reject(() => plain.Link(tree, GiveTextMode.LegacyExpansion), "GV2128");
        var unscoped = new SourceText(Plain.Replace("private ", "").Replace("public ", ""), "Solo.gv");
        Reject(() => GiveModule.Create("Freight", SyntaxTree.ParseGiveText(unscoped)), "GV2085");

        void Bad(string body, string code, string? peer = null)
        {
            SourceText[] files = peer == null ? [Freight(body)] : [Freight(body), Freight(peer, "Peer.gv")];
            Reject(() => GiveModule.Create("Freight", [.. files]), code);
            Reject(() => new GivePackage([app, .. files.Reverse()]), code);
        }
        Bad("read int Fetch();" + Plain, "GV2085");
        Bad(Plain + "private int Bad(){var p=Parcel<int>(1,\"wrong\");return 7;}", "MS5108");
        Bad(pair + "private Parcel<int> Bad(){return Parcel<int>(1,2);}", "GV2084");
        foreach (string access in new[] { "public", "internal" })
        {
            Bad(Plain.Replace("private record", access + " record"), "GV2085");
            Bad(Plain + access + " int Bad(Parcel<int> p){return p.zone;}", "GV4011");
            Bad(Plain + access + " Parcel<int> Bad(){return Parcel<int>(1,2);}", "GV4011");
        }
        const string make = Parcel + "private Parcel<int> Make(){return Parcel<int>(3,13);}";
        Bad(make, "GV2084", "public int Cost(int z,int n){return Make().zone;}");
        Bad(make + Cost + Helper, "GV2084", "private int Unused(){var ignored=Make();return 7;}");
        var hidden = Client(expression: "GetCost(3)");
        Reject(() => new GivePackage([hidden], modules: [plain]), "MS5106");
        Check(plain.Link(SyntaxTree.ParseGiveText(hidden)).Diagnostics.Any(d => d.Code == "MS5106"),
            "A consumer reached a private helper.");

        var origin = new SourceText("namespace Base;public record Item{int value;}", "Base.gv");
        var foreign = Freight("import Base;" + Parcel +
            "public int Cost(int z,int n){return Parcel<Item>(Item(z),Item(n)).zone.value;}");
        Retained(new GivePackage([app, foreign, origin]), 3);
        Retained(new GivePackage([app, foreign], modules: [GiveModule.Create("Base", [origin])]), 3);
        var originModule = GiveModule.Create("Base", [origin]);
        var freight = GiveModule.CreateWithImports("Freight", [foreign], [originModule], new());
        Retained(new GivePackage([app], modules: [freight, originModule]), 3);
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(app), [freight, originModule]), "GV2130");

        // Dependent unary modules already had a v22 encoding. A private pair needs v34.
        var basis = GiveModule.Create("Base", [new SourceText("namespace Base;public int Start(){return 0;}", "Base.gv")]);
        var dependency = basis.Write();
        foreach (bool two in new[] { false, true })
        {
            var owner = Freight("import Base;" + (two ? pair : Plain));
            var wire = GiveModule.CreateWithImports("Freight", [owner], [basis], new()).Write();
            if (!two)
                Check(Hash(wire) == "0b6744106e291cbf067f06598cecb953fe0e1b1bafcc4c56197a80f0a4e04ce0",
                    "Existing dependent unary pin changed.");
            var modules = GiveModule.ReadMany([(wire, Hash(wire)), (dependency, Hash(dependency))], new());
            Retained(new GivePackage([app], modules: modules), two ? 13 : 16);
            Scalar(GiveModule.Link(tree, modules), two ? 13 : 16);
            var forged = two ? Retag(wire, "v34", "v22") : Retag(wire, "v22", "v34");
            Reject(() => GiveModule.ReadMany([(forged, Hash(forged)), (dependency, Hash(dependency))], new()), "GV2128");
        }
        Console.WriteLine($"Private record modules passed {checks} checks.");
    }
}
