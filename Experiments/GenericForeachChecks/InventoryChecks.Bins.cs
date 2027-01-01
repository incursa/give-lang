// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;

internal sealed partial class InventoryChecks
{
    private async Task Bins()
    {
        const string entry = "Desk.main";
        static SourceText File(string name) => new(Read("bins." + name + ".gv"), name + ".gv");
        var dictionary = new SourceText(Read("Dictionary.gv"), "Dictionary.gv");
        var locations = File("Locations");
        var lib = File("Stock");
        var desk = File("Desk");
        var maps = Pin("Collections", dictionary);
        var units = Pin("Length", length);
        var ids = Pin("Locations", locations);
        var bins = GiveModule.CreateWithImports("Stock", [lib], [maps, ids, units], new());
        Profile(bins, Storage, ids, units, maps);
        var dependencies = Reopen(units.Write(), ids.Write(), maps.Write());
        var all = Reopen(bins.Write(), maps.Write(), ids.Write(), units.Write());
        Check(Hash(maps.Write()) == "19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72",
            "Dictionary pin changed.");
        var original = new GivePackage([desk, dictionary, length, lib, locations], entries: [entry]);
        var wire = original.Model.Write();
        var bound = new GivePackage([desk], modules: all, entries: [entry]);
        Check(original.Model.Version == "give.entries.v17" && wire.SequenceEqual(bound.Model.Write()),
            "Pinning the bin lookup changed the package.");

        int[] queries = [1, 7, 2, 0, 12, 999, 1000, -1, int.MaxValue, int.MinValue, 1];
        static object Want(int n) => n switch
        {
            < 1 or > 999 => "Contract",
            1 => 0,
            7 => 3302,
            12 => "Overflow",
            _ => 508
        };
        using var saved = JsonDocument.Parse(Read("bins.Desk.gv.tests.json"));
        int index = 0;
        foreach (var row in saved.RootElement.GetProperty("cases").EnumerateArray())
        {
            int n = int.Parse(row.GetProperty("input").GetString()!);
            object expected = row.TryGetProperty("failure", out var f) ? f.GetString()! :
                int.Parse(row.GetProperty("value").GetString()!);
            Check(n == queries[index++] && expected.Equals(Want(n)), "Bin case " + index);
        }
        Check(index == queries.Length, "Missing saved bin case.");
        await Exercise("bins", bound.Model, queries, Want, entry);

        GivePackage Bind(string text)
        {
            var source = Caller(text);
            var editable = new GivePackage([dictionary, locations, length, source, desk], original, entries: [entry]);
            var pinned = new GivePackage([desk, source], modules: dependencies, entries: [entry]);
            Check(editable.Model.Write().SequenceEqual(pinned.Model.Write()), "Bin source and pin mismatch.");
            return editable;
        }

        const string guard = "    requires(bin.number <= 999)\n";
        var empty = lib.Text.Replace("Lookup(Saved,", "Lookup(Empty<int, Inches>(),");
        var guarded = Bind(empty);
        await Exercise("empty", guarded.Model, queries, n => n is < 1 or > 999 ? "Contract" : 508, entry);
        // Without the guard the empty map needs no comparisons. Even the argument to Key is dormant.
        await Exercise("empty lazy", Bind(empty.Replace(guard, "")).Model, queries, _ => 508, entry);
        const string trap = "Inches(1 / (bin.number - bin.number))";
        await Exercise("present zero", Bind(lib.Text.Replace("Inches(2)", trap)).Model, queries,
            n => n is 2 or 999 ? "DivisionByZero" : Want(n), entry);
        await Exercise("guard first", Bind(empty.Replace("Inches(2)", trap)).Model, queries,
            n => n is < 1 or > 999 ? "Contract" : "DivisionByZero", entry);
        var corrected = new SourceText(desk.Text.Replace("Cut(number)", "Corrected(number)"), desk.Path);
        var update = new GivePackage([corrected], bound, modules: all, entries: [entry]);
        await Exercise("updated bin", update.Model, queries, n => n == 12 ? 3048 : Want(n), entry);
        var both = lib.Text.Replace("return Lookup(fixedCuts, BinId(number));",
            "return Require(GetOr(Saved, 12, Inches(0)).amount == 8454661, Lookup(fixedCuts, BinId(number)));");
        var compare = new GivePackage([corrected, Caller(both)], modules: dependencies, entries: [entry]);
        await Exercise("distinct copies", compare.Model, queries, n => n == 12 ? 3048 : Want(n), entry);

        var missing = Caller(lib.Text.Replace("Replace(Saved, Key(BinId(12))", "Replace(Saved, Key(BinId(8))"));
        var noSuchBin = new GivePackage([corrected, missing], modules: dependencies, entries: [entry]);
        await Exercise("replace absent", noSuchBin.Model, [1, 7, 8, 12], _ => "Contract", entry);

        // Change only the owner validator. On an empty map, bin 2 now fails before lookup.
        var strict = new SourceText(locations.Text.Replace("number > 0;", "number > 0 && number != 2;"), locations.Path);
        var denied = Pin("Locations", strict);
        Reject(() => Reopen(denied.Write(), bins.Write(), units.Write(), maps.Write()), "Stale pin");
        var newLib = GiveModule.CreateWithImports("Stock", [Caller(empty)], [maps, denied, units], new());
        var revised = new GivePackage([desk, Caller(empty), strict, length, dictionary], guarded, entries: [entry]);
        var cold = new GivePackage([desk], modules: Reopen(denied.Write(), newLib.Write(), units.Write(), maps.Write()),
            entries: [entry]);
        Check(revised.Model.Write().SequenceEqual(cold.Model.Write()), "Old bin validator survived edit.");
        await Exercise("revised empty", cold.Model, queries, n => n is < 1 or > 999 or 2 ? "Contract" : 508, entry);
        await Exercise("old empty", guarded.Model, [2], _ => 508, entry);
        Check(bound.Model.Write().SequenceEqual(wire), "Mutated an earlier bin package.");
        await Exercise("old bin", bound.Model, [2, 12], Want, entry);

        void Deny(string text, string code, string token)
        {
            var bad = Caller(text);
            Reject(() => new GivePackage([bad, dictionary, locations, length, desk], original, entries: [entry]), code, token);
            Reject(() => new GivePackage([bad, desk], modules: dependencies, entries: [entry]), code, token);
            Reject(() => GiveModule.CreateWithImports("Stock", [bad], dependencies, new()), code, token);
        }
        Deny(lib.Text.Replace("Lookup(Saved, BinId(", "Lookup(Saved, ShelfId("), "MS3058", "ShelfId(number)");
        Deny(lib.Text.Replace("Key(BinId(1))", "Key(ShelfId(1))"), "MS3058", "ShelfId(1)");
        Deny(lib.Text.Replace("Key(BinId(1))", "Key(BinId(0))"), "GV2015", "Load()");
        Deny(lib.Text.Replace("Key(BinId(7))", "Key(BinId(1))"), "GV2015", "Load()");
        Deny(lib.Text.Replace("Inches(13)", "Millimetres(13)"), "GV2084", "Add");
        Deny(lib.Text.Replace("Inches(12)", "Millimetres(12)"), "GV2084", "Replace");
        Deny(lib.Text.Replace("Inches(12)", "Millimetres(12)").Replace("Replace(", "Replace<int, Inches>("),
            "MS3058", "Millimetres(12)");

        // Storage alone needs no equality. Find must be legal for any size, even for a known empty dictionary.
        const string prefix = "namespace Stock;import Collections;import Length;import Locations;public int Cut(int n){return ";
        const string start = "Empty<BinId, Inches>()";
        await Exercise("nominal keys without comparison", Bind(prefix + "Size(" + start + ");}").Model, [0, 2], _ => 0, entry);
        Deny(prefix + "Find(" + start + ", BinId(n));}", "GV2089", "Find");
        Check(Hash(bins.Write()) == "adbf2a0fdc9340a4bbd3e1c8dbaa1f71f1a148301c0183e6915c16dce3bfdfde",
            "Original numeric-key stock pin changed.");
        await TypedBins(dictionary, maps, units, ids, desk, queries, Want);
    }
}
