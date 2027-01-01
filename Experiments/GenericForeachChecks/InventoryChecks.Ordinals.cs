// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private async Task Ordinals()
    {
        var owner = new SourceText(Read("indexed.Locations.gv"), "Locations.gv");
        var ids = Pin("Locations", owner);
        var plain = Pin("Locations", new(Read("typed.Locations.gv"), "Locations.gv"));
        var frozen = new SourceText(Read("FrozenDictionary.gv"), "FrozenDictionary.gv");
        var maps = Pin("FrozenCollections", frozen);
        var units = Pin("Length", length);
        var stockFile = Caller(Read("indexed.Stock.gv"));
        var library = GiveModule.CreateWithImports("Stock", [stockFile], [maps, ids, units], new());
        var pins = Reopen(library.Write(), maps.Write(), units.Write(), ids.Write());
        var counter = new SourceText(Read("typed.Counter.gv"), "Counter.gv");
        var original = new GivePackage([counter, stockFile, frozen, owner, length], entries: [Client]);
        var sealedApp = new GivePackage([counter], modules: pins, entries: [Client]);
        Check(original.Model.Write().SequenceEqual(sealedApp.Model.Write()), "Frozen positions changed on sealing.");
        int[] keys = [1, 7, 12, 10, 3, 6, 9];
        await Exercise("typed frozen position", sealedApp.Model, [.. keys, 0, -2, 2, 8, int.MaxValue],
            n => n <= 0 ? "Contract" : Array.IndexOf(keys, n), Client, _ => 0);

        // Preserve equality-only modules. Neither their declaration nor their
        // exact layout is enough to discharge an integer cast in another library.
        Check(Hash(plain.Write()) == "70830fb774eb16116102091e934f7b8266b70fc62598b7c21b0b7fe1db1ddea2",
            "Equality-only owner pin changed.");
        Reject(() => Reopen(library.Write(), maps.Write(), units.Write(), plain.Write()), "Stale pin");
        Reject(() => Reopen(Change(ids.Write(), "give.module.v41", "give.module.v39")), "GV2132");
        Reject(() => Reopen(Change(plain.Write(), "give.module.v39", "give.module.v41")), "GV2132");
        Reject(() => Reopen(Change(ids.Write(), "\"ordinal\":\"number\"", "\"ordinal\":\"id\"")), "metadata");
        Reject(() => GiveModule.CreateWithImports("Stock", [stockFile], [maps, plain, units], new()), "GV2091", "AddFrozen");
        var removed = new SourceText(owner.Text.Replace("ordinal(number);", ""), owner.Path);
        Reject(() => new GivePackage([counter, stockFile, frozen, removed, length], original, entries: [Client]),
            "GV2091", "AddFrozen");
        var revoked = new SourceText(owner.Text.Replace("number > 0", "number > 0 && number != 7"), owner.Path);
        Reject(() => new GivePackage([counter, stockFile, frozen, revoked, length], original, entries: [Client]),
            "GV2015", "Freeze(Load())");
        Reject(() => GiveModule.CreateWithImports("Stock", [stockFile], [maps, Pin("Locations", revoked), units], new()),
            "GV2015", "Freeze(Load())");
        foreach (string changed in new[] { "BinId(0)", "BinId(1)" })
            Reject(() => GiveModule.CreateWithImports("Stock", [Caller(stockFile.Text.Replace("BinId(7)", changed))],
                [maps, ids, units], new()), "GV2015", "Freeze(Load())");

        // The actual search may make zero comparisons. Keep it distinct
        // from the rack policy, whose precondition demands the identifier.
        const string header = "namespace Stock;import Locations;import FrozenCollections;";
        const string empty = "StartFrozen<BinId,int>()";
        foreach (string type in new[] { "", "<BinId,int>" })
        {
            SourceText Find(string map, string key = "BinId(n)") => Caller(header +
                $"public int main(int n){{return FrozenFind{type}({map},{key});}}");
            var query = Find(empty);
            var dormant = new GivePackage([query, owner, frozen], entries: [Entry]);
            await Exercise("no keys", dormant.Model, [0, -1, 7], _ => -1, Entry, _ => 0);
            Reject(() => new GivePackage([query], dormant, modules: [plain, maps], entries: [Entry]), "GV2091");
            Reject(() => new GivePackage([Find(empty, "ShelfId(n)")], modules: [ids, maps], entries: [Entry]),
                type.Length == 0 ? "GV2084" : "MS3058");
            var populated = Find($"Freeze(AddFrozen({empty},BinId(7),1))");
            var direct = new GivePackage([populated, owner, frozen], dormant, entries: [Entry]);
            var loaded = new GivePackage([populated], modules: [maps, ids], entries: [Entry]);
            Check(direct.Model.Write().SequenceEqual(loaded.Model.Write()), "Ordinal owner changed under inference.");
            await Exercise("demanded key", loaded.Model, [0, -1, 7, 8],
                n => n <= 0 ? "Contract" : n == 7 ? 0 : -1);
        }

        const string identity = "private record Cell{int id;equality(id);ordinal(id);}";
        const string app = "namespace Stock;";
        const string main = "public int main(int n){return ";
        var signed = Caller(app + "import FrozenCollections;" + identity + """
            private FrozenDictionary<Cell,int> Table(){
                var d=StartFrozen<Cell,int>();
                d=AddFrozen(d,Cell(-2147483648),1);
                d=AddFrozen(d,Cell(2147483647),2);
                d=AddFrozen(d,Cell(-1),3);
                d=AddFrozen(d,Cell(0),4);
                d=AddFrozen(d,Cell(1),5);
                d=AddFrozen(d,Cell(-18),6);
                d=AddFrozen(d,Cell(-35),7);
                return AddFrozen(d,Cell(16),8);
            }
            private const FrozenDictionary<Cell,int> T=Freeze(Table());
            public int main(int n){return FrozenGetOr(T,Cell(n),-1);}
            """);
        int[] signedKeys = [int.MinValue, int.MaxValue, -1, 0, 1, -18, -35, 16];
        var signedPlan = new GivePackage([signed, frozen], entries: [Entry]);
        Check(signedPlan.Model.Write().SequenceEqual(new GivePackage([signed], modules: [maps], entries: [Entry]).Model.Write()),
            "Signed ordinal plan changed.");
        await Exercise("signed ordinal", signedPlan.Model, [.. signedKeys, int.MinValue + 1, -52, 33, int.MaxValue - 1],
            n => Array.IndexOf(signedKeys, n) switch { -1 => -1, var row => row + 1 });

        var comparison = SyntaxTree.ParseGiveText(Caller(app + "import Locations;" + main +
            "if(n==0){0}else{(int)BinId(n)};}"));
        var scalar = GiveModule.Link(comparison, [ids]).Plan().Scalar ?? throw new Exception("Missing ordinal cast.");
        Check(ScalarRunner.RunChecked(scalar, 0).Equals(0) && ScalarRunner.Run(scalar, 19).Equals(19),
            "Typed scalar conversion or skip failed.");
        Reject(() => GiveModule.Create("Stock", [Caller(app + identity +
            "public int Test(int n){return (long)Cell(n);}")]), "GV2071");
        Reject(() => new GivePackage([Caller(app + identity + main + "Cell(n)+1;}")], entries: [Entry]), "MS5108");
        Reject(() => new GivePackage([Caller(app + identity + main + "if(Cell(n)==n){1}else{0};}")], entries: [Entry]), "MS3058");
        Reject(() => new GivePackage([Caller(app + identity.Replace("ordinal(id);", "") + main + "(int)Cell(n);}")],
            entries: [Entry]), "GV2071");

        // A second generic parameter and a forwarding edge unrelated to maps.
        var codes = new SourceText("namespace Codes;" +
            "public int Code<A,B>(A ignore,B key){return (int)key;}" +
            "public int Through<X,Y>(X ignore,Y key){return Code<X,Y>(ignore,key);}", "Codes.gv");
        var converter = Pin("Codes", codes);
        foreach (var (kind, value, expected) in new (string, string, int)[] {
            ("sbyte","(sbyte)(-128)",-128), ("byte","(byte)255",255), ("short","(short)(-32768)",-32768),
            ("ushort","(ushort)65535",65535), ("bit","(bit)1",1), ("char","(char)1114111",1114111),
            ("int","-2147483648",int.MinValue) })
        {
            var file = Caller(app + "import Codes;" + identity.Replace("int id", kind + " id") + main +
                $"Through<int,Cell>(n,Cell({value}));}}");
            var direct = new GivePackage([file, codes], entries: [Entry]);
            var loaded = new GivePackage([file], modules: [converter], entries: [Entry]);
            Check(direct.Model.Write().SequenceEqual(loaded.Model.Write()), kind + " code changed on sealing");
            await Exercise(kind + " code", loaded.Model, [1], _ => expected);
        }
        foreach (var fields in new[] { "long id;", "uint id;", "ulong id;", "text id;", "bool id;" })
            Reject(() => new GivePackage([Caller(app + identity.Replace("int id;", fields) + main + "n;}")],
                entries: [Entry]), "GV2132");
        foreach (var clauses in new[] { "ordinal(id);", "equality(id);ordinal(other);", "ordinal(id);ordinal(id);equality(id);" })
            Reject(() => new GivePackage([Caller(app + identity.Replace("equality(id);ordinal(id);", clauses) +
                main + "n;}")], entries: [Entry]), "GV2132");
        var contextual = Caller(app + "private record ordinal{int ordinal;}private record Old{ordinal value;}" +
            main + "Old(ordinal(n)).value.ordinal;}");
        await Exercise("contextual ordinal", new GivePackage([contextual], entries: [Entry]).Model, [0, 1], n => n);
        var consumer = Caller(app + "import Length;" + identity +
            "public int Convert(int n){return ToTenths(Inches((int)Cell(n)));}");
        var linked = GiveModule.CreateWithImports("Stock", [consumer], [units], new());
        Profile(linked, "give.module.v42", units);
        Check(Reopen(linked.Write(), units.Write())[0].Write().SequenceEqual(linked.Write()), "Ordinal dependency changed.");
        Reject(() => Reopen(Change(linked.Write(), "give.module.v42", "give.module.v40"), units.Write()), "GV2132");
    }
}
