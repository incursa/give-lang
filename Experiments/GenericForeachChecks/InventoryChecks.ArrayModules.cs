// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

internal sealed partial class InventoryChecks
{
    private const string Fields = "give.module.v37";
    private const string Storage = "give.module.v38";
    private void Profile(GiveModule module, string version, params GiveModule[] direct)
    {
        using var doc = JsonDocument.Parse(module.Write());
        var root = doc.RootElement;
        Check(root.GetProperty("schema").GetString() == version &&
            root.GetProperty("types").GetArrayLength() == 0 && !root.TryGetProperty("reads", out _) &&
            root.GetProperty("dependencies").EnumerateArray().Select(e =>
                (e.GetProperty("name").GetString()!, e.GetProperty("sha256").GetString()!))
            .SequenceEqual(direct.OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => (m.Name, Hash(m.Write())))),
            "Unexpected dependency profile on " + module.Name);
    }

    private async Task GrowingModules(GiveModule units, GiveModule lists)
    {
        var lib = Caller(growing.Text.Replace("int main(", "int Cut("));
        Check(!lib.Text.Contains("[]"), "The example must exercise storage reached only through the template.");
        var desk = Lesson("Desk");
        var client = Lesson("Counter");
        GiveModule Inventory(SourceText unit) =>
            GiveModule.CreateWithImports("Stock", [unit], [units, lists], new());
        GiveModule Lookup(GiveModule inventory) =>
            GiveModule.CreateWithImports("Desk", [desk], [lists, inventory, units], new());
        var inventory = Inventory(lib);
        var before = Lookup(inventory);
        var edit = Caller(lib.Text.Replace("Inches(13)", "Inches(14)"));
        var replacement = Inventory(edit);
        var after = Lookup(replacement);
        Profile(inventory, Storage, lists, units);
        Profile(before, Storage, inventory);
        Profile(after, Storage, replacement);
        byte[] s = inventory.Write(), d = before.Write(), l = lists.Write(), u = units.Write();
        Reject(() => Reopen(d, replacement.Write(), l, u), "Stale pin");
        Reject(() => Reopen(after.Write(), s, l, u), "Stale pin");
        Reject(() => Reopen(d, s, u), "Missing pinned module");
        Reject(() => Reopen(Change(s, Storage, Fields), l, u), "GV2084");
        Reject(() => Reopen(Change(d, Storage, Fields), s, l, u), "GV2130");
        Reject(() => Reopen(Change(d, Storage, "give.module.v22"), s, l, u), "GV2130");
        Reject(() => GiveModule.ReadMany(GiveTextMode.LegacyExpansion, [Saved(d), Saved(s), Saved(u), Saved(l)],
            new()), "GV2130");
        Reject(() => Reopen(Change(s, "\"name\":\"Cut\"", "\"name\":\"Hidden\""), l, u), "metadata");
        Reject(() => Inventory(Caller(lib.Text + "public Inches[] Leak(){return Saved.values;}")), "GV4011");
        Reject(() => Inventory(Caller(lib.Text + "public record Leak{int value;}")), "GV2130");
        Reject(() => Inventory(Caller(lib.Text.Replace("Inches(13)", "Millimetres(13)"))), "GV2084");
        Reject(() => Inventory(Caller(lib.Text.Replace("import Length;", "import Length;read int Extra(int n);"))), "GV2084");

        var pins = Reopen(d, s, l, u);
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), "GV2130");
        ConsumerReads(client, pins);
        GivePackage? previous = null;
        foreach (bool changed in new[] { false, true, false })
        {
            var source = new GivePackage([client, desk, changed ? edit : lib, length, series], previous, entries: [Client]);
            var modules = changed ? Reopen(u, after.Write(), l, replacement.Write()) : pins;
            var partial = new GivePackage([client, desk], previous,
                modules: [.. modules.Where(m => m.Name != "Desk")], entries: [Client]);
            var loaded = new GivePackage([client], previous, modules: modules, entries: [Client]);
            Check(loaded.Model.Version == "give.entries.v17" && loaded.Model.Write().SequenceEqual(source.Model.Write()) &&
                loaded.Model.Write().SequenceEqual(partial.Model.Write()), "Growing module changed the executable.");
            int[] current = [.. Cuts, changed ? 14 : 13];
            await Exercise("pinned growth", loaded.Model, [.. Indices, 9, 8],
                i => ConvertLength(i is >= 0 and <= 8 ? current[i] : -1, 254), Client);
            previous = loaded;
        }
        Check(d.SequenceEqual(before.Write()) && s.SequenceEqual(inventory.Write()), "Pin changed on later edit.");
        await ForwardedStorage(units, lists);
    }

    private async Task ForwardedStorage(GiveModule units, GiveModule lists)
    {
        var pages = Pin("Give.Collections", page);
        var original = Lesson("Stock");
        var inventory = GiveModule.CreateWithImports("Stock", [original], [units, pages], new());
        byte[] s = inventory.Write(), p = pages.Write(), u = units.Write(), l = lists.Write();
        Profile(inventory, Fields, units, pages);
        Reject(() => Reopen(Change(s, Fields, Storage), p, u), "GV2130");
        // Frozen pre-change bytes. A generic operation on int in this
        // forwarding library never needed access to any imported row.
        var use = new SourceText("namespace Desk;\nimport Stock;\nimport Collections;\n\n\n" +
            "public int Lookup(int n){return Read(Push(Start<int>(),Cut(n)),0,-1);}\n", "Desk.gv");
        var prior = GiveModule.CreateWithImports("Desk", [use], [lists, units, inventory, pages], new());
        Check(Hash(prior.Write()) == "562e061f362b669479ec26bf4a105226219395279aef20051db4d608ef94ad88",
            "The int series in the old forwarder changed.");
        Profile(prior, Fields, inventory, lists);
        Reject(() => Reopen(Change(prior.Write(), Fields, Storage), s, l, p, u), "GV2130");

        // The original compiler rejected a locally declared int[] in this
        // same role. Require the new binding profile through the next edge.
        var local = new SourceText("namespace Desk;import Stock;" +
            "public int Lookup(int n){return Append(int[](),Cut(n))[0];}", "Desk.gv");
        var next = GiveModule.CreateWithImports("Desk", [local], [inventory, units, pages], new());
        var facade = new SourceText("namespace Facade;import Desk;public int Price(int n){return Lookup(n);}", "Facade.gv");
        var outer = GiveModule.CreateWithImports("Facade", [facade], [next, inventory, units, pages], new());
        Profile(next, Storage, inventory);
        Profile(outer, Storage, next);
        byte[] d = next.Write(), f = outer.Write();
        Reject(() => Reopen(Change(d, Storage, Fields), s, p, u), "GV2130");
        Reject(() => Reopen(Change(f, Storage, Fields), d, s, p, u), "GV2130");
        var client = new SourceText("namespace Counter;import Facade;public int main(int n){return Price(n);}", "Counter.gv");
        var src = new GivePackage([client, original, page, length, local, facade], entries: [Client]);
        var pinned = new GivePackage([client], modules: Reopen(f, d, u, s, p), entries: [Client]);
        Check(src.Model.Write().SequenceEqual(pinned.Model.Write()), "The int[] forwarder changed on replay.");
        await Exercise("array forwarder", pinned.Model, Indices,
            i => ConvertLength(i is >= 0 and < 8 ? Cuts[i] : -1, 254), Client);

        var ordinary = new SourceText("namespace Desk;\nimport Collections;\nimport Length;\n\n\n" +
            "public int Lookup(int n){return Read(Push(Start<int>(),ToTenths(Inches(n))),0,0);}\n", "Desk.gv");
        var earlier = GiveModule.CreateWithImports("Desk", [ordinary], [lists, units], new());
        Check(Hash(earlier.Write()) == "fdd095ae6a7b2319b49a902419def2b77521c39cb0c84093613e9f085dd6cd7f",
            "An ordinary conversion changed its historical pin.");
        Profile(earlier, "give.module.v32", lists, units);
        Reject(() => Reopen(Change(earlier.Write(), "give.module.v32", Storage), l, u), "GV2130");
        var unused = new SourceText(ordinary.Text + "private int Size(Series<Inches> xs){return Count(xs.values);}", ordinary.Path);
        var dormant = GiveModule.CreateWithImports("Desk", [unused], [units, lists], new());
        Profile(dormant, Storage, lists, units);
        Reject(() => Reopen(Change(dormant.Write(), Storage, Fields), u, l), "GV2084");
    }
}
