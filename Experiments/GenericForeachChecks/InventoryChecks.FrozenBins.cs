// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private async Task FrozenBins(bool typed)
    {
        var frozen = new SourceText(Read("FrozenDictionary.gv"), "FrozenDictionary.gv");
        var locations = new SourceText(Read(typed ? "indexed.Locations.gv" : "bins.Locations.gv"), "Locations.gv");
        var ids = Pin("Locations", locations);
        var units = Pin("Length", length);
        var tables = Pin("FrozenCollections", frozen);
        Check(Hash(tables.Write()) == "7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59",
            "Frozen collections pin changed.");
        ImmutableArray<GiveModule> dependencies = [tables, ids, units];
        var desk = new SourceText(Read("bins.Desk.gv"), "Desk.gv");
        string lesson = Read(typed ? "indexed.Stock.gv" : "frozen.Stock.gv");
        int[] inches = [0, 13, 8454661, 4, 9, 8454660, 12, 11];
        await IncomingCut(lesson, dependencies, typed);
        await Verify("scan", [1, 7, 12], []);
        await Verify("dense", [1, 7, 12, 10, 3, 6, 9], [1, 0, 5, 0, 0, 6, 2, 0, 7, 4, 0, 3]);
        // All eight start at slot 16 of 17. A miss at 152 must reach the gap at slot 7.
        await Verify("collision", [16, 118, 50, 67, 33, 101, 84, 135],
            [2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1]);

        async Task Verify(string kind, int[] keys, int[] index)
        {
            int count = keys.Length;
            var start = lesson.IndexOf("    cuts = AddFrozen", StringComparison.Ordinal);
            var end = lesson.IndexOf("\n}", start, StringComparison.Ordinal);
            string Id(int n) => typed ? FormattableString.Invariant($"BinId({n})") : FormattableString.Invariant($"Key(BinId({n}))");
            var rows = keys.Select((key, i) => (i == count - 1 ? "    return " : "    cuts = ") +
                FormattableString.Invariant($"AddFrozen(cuts, {Id(key)}, Inches({inches[i]}));"));
            var text = lesson[..start] + string.Join('\n', rows) + lesson[end..];
            text = text.Replace("ReplaceFrozen(Saved, " + Id(12), "ReplaceFrozen(Saved, " + Id(keys[2]));
            if (kind == "dense") Check(text == lesson, "Dense fixture diverged from the lesson.");

            int[] probes = [.. keys, 2, 4, 8, 11, 13, 15, 17, 23, 152, 999, 0, 1000, -1, int.MaxValue, keys[0]];
            int[] positions = [-1, .. Enumerable.Range(0, count), count];
            object Value(int number, bool replace = false, bool trap = false)
            {
                if (number is < 1 or > 999) return "Contract";
                int row = Array.IndexOf(keys, number);
                if (row == -1) return trap ? "DivisionByZero" : 508;
                if (row == 2) return replace ? 3048 : "Overflow";
                return inches[row] * 254;
            }

            GivePackage? previous = null;
            foreach (bool freeze in new[] { false, true })
            {
                string label = (typed ? "nominal " : "numeric ") + kind + (freeze ? " frozen" : " original");
                var source = Caller(freeze ? text : text.Replace("Freeze(Load())", "Load()"));
                var stockPin = GiveModule.CreateWithImports("Stock", [source], dependencies, new());
                Profile(stockPin, Storage, tables, ids, units);
                var pins = Reopen(units.Write(), stockPin.Write(), ids.Write(), tables.Write());
                var revised = new GivePackage([desk, source], previous, modules: dependencies, entries: ["Desk.main"]);
                var reader = new GivePackage([desk], modules: pins, entries: ["Desk.main"]);
                Check(revised.Model.Write().SequenceEqual(reader.Model.Write()), label + " pin mismatch");
                if (typed)
                {
                    var direct = new GivePackage([desk, source, locations, length, frozen], entries: [DeskEntry]);
                    Check(direct.Model.Write().SequenceEqual(reader.Model.Write()), label + " source mismatch");
                }
                previous = revised;
                var root = reader.Model.Analyze("Desk.main");
                var data = root.Dependencies.Append(root).SelectMany(x => x.Plan.Steps)
                    .Select(s => s.Activity.Bytes).OfType<ByteConstant>().Select(OwnedColumn.ReadInt32).ToArray();
                Check(data.Length == 3 && data[0].SequenceEqual(keys) && data[1].SequenceEqual(inches.Take(count)) &&
                    data[2].SequenceEqual(freeze ? index : []), label + " keys, values or offsets changed");
                int Visits(int number)
                {
                    if (number is < 1 or > 999 || freeze && kind == "dense") return 0;
                    int row = Array.IndexOf(keys, number);
                    if (row >= 0) return row + 1;
                    if (!freeze || kind == "scan") return count;
                    // Fixed cluster at 16,0..6. Include the first empty slot.
                    int home = number % 17;
                    return home == 16 ? 9 : Math.Max(1, 8 - home);
                }
                await Exercise(label, reader.Model, probes, n => Value(n), "Desk.main", Visits);

                string keyField = typed ? ".number" : "";
                string rack = source.Text + $$"""
                    public int RowKey(int n) { return FrozenKeyAt(Saved, n){{keyField}}; }
                    public int RowInches(int n) { return FrozenValueAt(Saved, n).amount; }
                    public int UpdatedKey(int n) {
                        var changed = ReplaceFrozen(Saved, FrozenKeyAt(Saved, 2), Inches(12));
                        return FrozenKeyAt(changed, n){{keyField}};
                    }
                    public int UpdatedInches(int n) {
                        var changed = ReplaceFrozen(Saved, FrozenKeyAt(Saved, 2), Inches(12));
                        return FrozenValueAt(changed, n).amount;
                    }
                    public int Fallback(int n) {
                        return LookupFailing(Saved, BinId(n));
                    }
                    private int LookupFailing(FrozenDictionary<{{(typed ? "BinId" : "int")}}, Inches> cuts, BinId bin)
                        requires(bin.number <= 999)
                    {
                        return ToTenths(FrozenGetOr(cuts, {{(typed ? "bin" : "Key(bin)")}}, Inches(1 / (bin.number - bin.number))));
                    }
                    """;
                var model = new GivePackage([Caller(rack)], modules: dependencies, entries: [
                    "Stock.Corrected", "Stock.RowKey", "Stock.RowInches", "Stock.UpdatedKey",
                    "Stock.UpdatedInches", "Stock.Fallback"]).Model;
                // The edit first finds the third bin. Replacing a value keeps the index intact.
                // A rejected query never demands the updated dictionary.
                await Exercise(label + " replacement", model, probes, n => Value(n, replace: true), "Stock.Corrected",
                    n => n is < 1 or > 999 ? 0 : Visits(keys[2]) + Visits(n));
                await Exercise(label + " failing spare", model, probes, n => Value(n, trap: true), "Stock.Fallback", Visits);
                foreach (bool changed in new[] { false, true })
                {
                    string name = changed ? "Stock.Updated" : "Stock.Row";
                    await Exercise(label + " order", model, positions,
                        i => i < 0 || i >= count ? "Bounds" : keys[i], name + "Key");
                    await Exercise(label + " values", model, positions,
                        i => i < 0 || i >= count ? "Bounds" : changed && i == 2 ? 12 : inches[i], name + "Inches");
                }
            }
        }
    }

    private async Task IncomingCut(string lesson, ImmutableArray<GiveModule> dependencies, bool typed)
    {
        const string entry = "Desk.main";
        var caller = new SourceText("""
            namespace Desk;
            import Stock;
            public int main(int amount) {
                return Require(Cut(2) == 508, Receive(2, amount, 2));
            }
            """, "Desk.gv");
        const string add = """
            public int Receive(int number, int amount, int query)
                requires(number <= 999)
            {
                var next = AddFrozen(Saved, Key(BinId(number)), Inches(amount));
                return Lookup(next, BinId(query));
            }
            """;
        int[] amounts = [0, 1, 13, 8454660, 8454661, -1, 0];
        foreach (bool rebuild in new[] { false, true })
        {
            string operation = rebuild ? add.Replace("Lookup(next,", "Lookup(Freeze(next),") : add;
            if (typed) operation = operation.Replace("Key(BinId(number))", "BinId(number)");
            var source = Caller(lesson + "\n" + operation);
            var pin = GiveModule.CreateWithImports("Stock", [source], dependencies, new());
            var loaded = Reopen([pin.Write(), .. dependencies.Select(m => m.Write())]);
            var compiled = new GivePackage([source, caller], modules: dependencies, entries: [entry]);
            var imported = new GivePackage([caller], modules: loaded, entries: [entry]);
            Check(compiled.Model.Write().SequenceEqual(imported.Model.Write()), "Receive changed on sealing.");

            // Adding a key drops the old index. Rebuilding visits eight keys,
            // creates twelve slots and fills eight slots before the direct hit.
            await Exercise("new bin", imported.Model, amounts, n => ConvertLength(n, 254), entry, _ => rebuild ? 28 : 8);
            var choose = new SourceText(caller.Text.Replace("Receive(2, amount, 2)", "Receive(amount, 0, amount)"),
                caller.Path);
            var varied = new GivePackage([choose], imported, modules: loaded, entries: [entry]);
            await Exercise("new position", varied.Model, [2, 1, 4, 7, 12, 999, 0, -1, 1000, 2],
                n => n is 2 or 4 or 999 ? 0 : "Contract", entry);
        }
    }
}
