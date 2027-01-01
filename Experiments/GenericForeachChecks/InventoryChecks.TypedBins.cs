// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private async Task TypedBins(SourceText dictionary, GiveModule maps, GiveModule units, GiveModule unmarked,
        SourceText desk, int[] queries, Func<int, object> want)
    {
        static SourceText File(string name) => new(Read("typed." + name + ".gv"), name + ".gv");
        var locations = File("Locations");
        var lib = File("Stock");
        var counter = File("Counter");
        var ids = Pin("Locations", locations);
        var comparison = SyntaxTree.ParseGiveText(Caller("namespace Stock;import Locations;" +
            "public int main(int n){return if(BinId(n)==BinId(7)){1}else{0};}"));
        var scalar = GiveModule.Link(comparison, [ids]).Plan().Scalar ?? throw new Exception("Missing scalar comparison.");
        Check(ScalarRunner.RunChecked(scalar, 7).Equals(1) && ScalarRunner.Run(scalar, 8).Equals(0),
            "Pinned identifier equality changed during scalar linking.");
        var dependencies = Reopen(maps.Write(), ids.Write(), units.Write());
        var stockPin = GiveModule.CreateWithImports("Stock", [lib], dependencies, new());
        Profile(stockPin, Storage, ids, units, maps);
        var all = Reopen(stockPin.Write(), maps.Write(), ids.Write(), units.Write());
        var original = new GivePackage([desk, lib, dictionary, locations, length], entries: [DeskEntry]);
        var wire = original.Model.Write();
        Check(System.Text.Encoding.UTF8.GetString(wire).Contains("record.BinId.number.int@unit.Locations"),
            "Typed keys lost the record owner.");
        foreach (var (client, entry) in new[] { (desk, DeskEntry), (counter, Client) })
        {
            var source = new GivePackage([client, dictionary, length, locations, lib], entries: [entry]);
            var sealedApp = new GivePackage([client], modules: all, entries: [entry]);
            Check(source.Model.Write().SequenceEqual(sealedApp.Model.Write()), "Typed key source and pin disagree.");
            if (entry == DeskEntry)
                await Exercise("typed bins", sealedApp.Model, queries, want, entry);
            else
            {
                static object Index(int n) => n switch { <= 0 => "Contract", 1 => 0, 7 => 1, 12 => 2, _ => -1 };
                using var tests = JsonDocument.Parse(Read("typed.Counter.gv.tests.json"));
                foreach (var row in tests.RootElement.GetProperty("cases").EnumerateArray())
                {
                    int n = int.Parse(row.GetProperty("input").GetString()!);
                    object expected = row.TryGetProperty("failure", out var f) ? f.GetString()! :
                        int.Parse(row.GetProperty("value").GetString()!);
                    Check(expected.Equals(Index(n)), "Wrong Counter prediction.");
                }
                await Exercise("typed key at position", sealedApp.Model, queries, Index, entry);
            }
        }
        var corrected = new SourceText(desk.Text.Replace("Cut(number)", "Corrected(number)"), desk.Path);
        await Exercise("typed replacement", new GivePackage([corrected], modules: all, entries: [DeskEntry]).Model,
            queries, n => n == 12 ? 3048 : want(n), DeskEntry);
        GivePackage Bind(string text)
        {
            var source = Caller(text);
            var warm = new GivePackage([desk, source, locations, length, dictionary], original, entries: [DeskEntry]);
            var bound = new GivePackage([desk, source], modules: dependencies, entries: [DeskEntry]);
            Check(warm.Model.Write().SequenceEqual(bound.Model.Write()), "Typed key incremental mismatch.");
            return warm;
        }
        var empty = lib.Text.Replace("Lookup(Saved,", "Lookup(Empty<BinId, Inches>(),");
        var guard = Bind(empty);
        await Exercise("empty validated", guard.Model, queries, n => n is < 1 or > 999 ? "Contract" : 508, DeskEntry);
        await Exercise("empty unused", Bind(empty.Replace("requires(bin.number <= 999)", "")).Model,
            queries, _ => 508, DeskEntry);
        await Exercise("lazy miss", Bind(lib.Text.Replace("Inches(2)", "Inches(1 / (bin.number - bin.number))")).Model,
            queries, n => n is 2 or 999 ? "DivisionByZero" : want(n), DeskEntry);
        const string head = "namespace Stock;import Collections;import Length;import Locations;public int Cut(int n){";
        var append = head + "var d=Add(Empty<BinId, Inches>(),BinId(7),Inches(0));";
        await Exercise("insert", Bind(append + "return Size(Add(d,BinId(n),Inches(2)));}").Model,
            queries, n => n is <= 0 or 7 ? "Contract" : 2, DeskEntry);
        await Exercise("replace", Bind(append + "return ValueAt(Replace(d,BinId(n),Inches(3)),0).amount;}").Model,
            queries, n => n == 7 ? 3 : "Contract", DeskEntry);
        await Exercise("unequal", Bind(append + "return if(KeyAt(d,0)!=BinId(n)){1}else{0};}").Model,
            queries, n => n <= 0 ? "Contract" : n == 7 ? 0 : 1, DeskEntry);

        void Deny(string text, string code, string token)
        {
            var source = Caller(text);
            Reject(() => new GivePackage([desk, source, locations, length, dictionary], original, entries: [DeskEntry]), code, token);
            Reject(() => new GivePackage([desk, source], modules: dependencies, entries: [DeskEntry]), code, token);
            Reject(() => GiveModule.CreateWithImports("Stock", [source], dependencies, new()), code, token);
        }
        Deny(lib.Text.Replace("BinId(1)", "BinId(0)"), "GV2015", "Load()");
        Deny(lib.Text.Replace("BinId(7)", "BinId(1)"), "GV2015", "Load()");
        Deny(lib.Text.Replace("Add(cuts, BinId(1)", "Add(cuts, ShelfId(1)"), "GV2084", "Add");
        Deny(append + "return Find<BinId, Inches>(d,ShelfId(n));}", "MS3058", "ShelfId(n)");
        Deny(append + "return if(KeyAt(d,0)==ShelfId(n)){1}else{0};}", "MS3058", "ShelfId(n)");
        Deny(append + "return Count(d.keys);}", "GV2090", "keys");
        Reject(() => Reopen(stockPin.Write(), unmarked.Write(), maps.Write(), units.Write()), "Stale pin");
        var removed = new SourceText(locations.Text.Replace("equality(number);", ""), locations.Path);
        Reject(() => new GivePackage([desk, lib, removed, length, dictionary], original, entries: [DeskEntry]), "GV2089", "Add");
        Reject(() => new GivePackage([desk, lib], modules: [maps, units, unmarked], entries: [DeskEntry]), "GV2089", "Add");

        var revised = new SourceText(locations.Text.Replace("number > 0;", "number > 0 && number != 2;"), locations.Path);
        var strict = Pin("Locations", revised);
        var revoked = new SourceText(revised.Text.Replace("number != 2", "number != 7"), locations.Path);
        Reject(() => new GivePackage([desk, lib, revoked, length, dictionary], original, entries: [DeskEntry]),
            "GV2015", "Load()");
        Reject(() => GiveModule.CreateWithImports("Stock", [lib], [maps, units, Pin("Locations", revoked)], new()),
            "GV2015", "Load()");
        var warm = new GivePackage([desk, lib, revised, length, dictionary], original, entries: [DeskEntry]);
        var cold = new GivePackage([desk, lib], modules: [maps, units, strict], entries: [DeskEntry]);
        Check(warm.Model.Write().SequenceEqual(cold.Model.Write()), "Edited key validator differs from cold load.");
        await Exercise("edited validator", warm.Model, queries, n => n == 2 ? "Contract" : want(n), DeskEntry);
        Check(original.Model.Write().SequenceEqual(wire), "Edit mutated the earlier key.");
        await Exercise("old typed bins", original.Model, [2, 7], want, DeskEntry);
        const string version = "give.module.v39";
        Reject(() => Reopen(Change(ids.Write(), version, "give.module.v4")), "GV2131");
        Reject(() => Reopen(Change(unmarked.Write(), "give.module.v4", version)), "GV2131");
        Reject(() => Reopen(Change(ids.Write(), "\"equality\":\"number\"", "\"equality\":\"other\"")), "metadata");
        Reject(() => Reopen(Change(ids.Write(), "equality(number);", "")), "GV2131");
        // FrozenFind also requires an integer conversion. Equality alone
        // does not authorize the conversion, even with only one int leaf.
        var frozen = new SourceText(Read("FrozenDictionary.gv"), "FrozenDictionary.gv");
        var lookup = Caller("namespace Stock;import Locations;import FrozenCollections;" +
            "public int main(int n){return FrozenFind(StartFrozen<BinId,int>(),BinId(n));}");
        Reject(() => new GivePackage([lookup, locations, frozen], entries: [Entry]), "GV2091");
        Reject(() => new GivePackage([lookup], modules: [ids, Pin("FrozenCollections", frozen)], entries: [Entry]), "GV2091");
        await EqualityChecks();
    }
}
