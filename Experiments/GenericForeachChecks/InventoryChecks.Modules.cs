// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Stock refers to two libraries. Desk refers to just Stock and exposes
// the scalar lookup. Counter never imports the representation or its owner.
internal sealed partial class InventoryChecks
{
    private const string Client = "Counter.main";
    private static SourceText Lesson(string name) => new(Read("reuse." + name + ".gv"), name + ".gv");
    private static (ReadOnlyMemory<byte> Document, string Pin) Saved(byte[] data) => (data, Hash(data));
    private static ImmutableArray<GiveModule> Reopen(params byte[][] docs) =>
        GiveModule.ReadMany(docs.Select(Saved), new());
    private static byte[] Change(byte[] data, string from, string to)
    {
        string original = Encoding.UTF8.GetString(data);
        string revised = original.Replace(from, to, StringComparison.Ordinal);
        if (original == revised) throw new Exception("Missing module token " + from);
        return Encoding.UTF8.GetBytes(revised);
    }

    private void Surface(byte[] bytes, string export, params GiveModule[] direct)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        var method = root.GetProperty("exports").EnumerateArray().Single();
        var edges = root.GetProperty("dependencies").EnumerateArray()
            .Select(x => (x.GetProperty("name").GetString()!, x.GetProperty("sha256").GetString()!));
        Check(root.GetProperty("schema").GetString() == "give.module.v37" &&
            !root.TryGetProperty("reads", out _) && root.GetProperty("types").GetArrayLength() == 0 &&
            method.GetProperty("name").GetString() == export && method.GetProperty("result").GetString() == "int" &&
            method.GetProperty("parameters").EnumerateArray().Single().GetProperty("type").GetString() == "int" &&
            edges.SequenceEqual(direct.OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => (m.Name, Hash(m.Write())))),
            export + " changed the scalar surface or direct dependency pins.");
    }

    private async Task Modules()
    {
        var units = Pin("Length", length);
        var pages = Pin("Give.Collections", page);
        var lib = Lesson("Stock");
        var desk = Lesson("Desk");
        var client = Lesson("Counter");
        Check(lib.Text == stock.Text.Replace("int main(", "int Cut("), "The two stock lessons drifted.");
        var original = GiveModule.CreateWithImports("Stock", [lib], [units, pages], new());
        var revised = new SourceText(lib.Text.Replace("Inches(8454661)", "Inches(12)"), lib.Path);
        var replacement = GiveModule.CreateWithImports("Stock", [revised], [pages, units], new());
        var before = GiveModule.CreateWithImports("Desk", [desk], [pages, units, original], new());
        var after = GiveModule.CreateWithImports("Desk", [desk], [replacement, units, pages], new());
        byte[] a = original.Write(), b = replacement.Write(), x = before.Write(), y = after.Write();
        byte[] p = pages.Write(), u = units.Write();
        Check(!a.SequenceEqual(b) && !x.SequenceEqual(y), "Changed library did not invalidate the forwarder.");
        Surface(a, "Cut", pages, units);
        Surface(x, "Lookup", original);
        Surface(y, "Lookup", replacement);
        Check(GiveModule.CreateWithImports("Stock", [lib], [pages, units], new()).Write().SequenceEqual(a),
            "Reordering the imports changed the module.");
        Reject(() => Reopen(x, b, u, p), "Stale pin");
        Reject(() => Reopen(y, a, p, u), "Stale pin");
        Reject(() => Reopen(x, u, p), "Missing pinned module");
        Reject(() => Reopen(x, a, u), "Missing pinned module");
        Reject(() => Reopen(x, a, p), "Missing pinned module");
        Reject(() => Reopen(x, a, b, p, u), "Duplicate module");
        Reject(() => new GivePackage([client], modules: [before, replacement, pages, units], entries: [Client]),
            "requires pinned module");
        Reject(() => GiveModule.ReadMany([Saved(a), Saved(p), (u, Hash(p))], new()), "incorrect SHA-256");
        Reject(() => GiveModule.ReadMany(GiveTextMode.LegacyExpansion, [Saved(x), Saved(a), Saved(p), Saved(u)], new()),
            "GV2130");
        Reject(() => Reopen(Change(a, "give.module.v37", "give.module.v32"), p, u), "GV2127");
        Reject(() => Reopen(Change(a, "give.module.v37", "give.module.v22"), p, u), "GV2084");
        Reject(() => Reopen(Change(x, "give.module.v37", "give.module.v22"), a, p, u), "GV2130");
        Reject(() => Reopen(Change(x, "\"name\":\"Lookup\"", "\"name\":\"Cast\""), a, p, u), "metadata");
        Reject(() => Reopen(Change(x, "{\"schema\"", "{ \"schema\""), a, p, u), "metadata");
        Reject(() => Reopen(Change(a, "Inches(12)", "Millimetres(12)"), p, u), "MS5108");
        var syntax = SyntaxTree.ParseGiveText(client);
        Reject(() => GiveModule.Link(syntax, [before, original, pages, units]), "GV2130");
        Reject(() => before.LinkWithImports(syntax, [units, original, pages], new()), "GV2130");

        object Answer(int index, bool edit) => ConvertLength(index is >= 0 and < 8 ?
            (edit && index == 4 ? 12 : Cuts[index]) : -1, 254);
        using var cases = JsonDocument.Parse(Read("reuse.Counter.gv.tests.json"));
        foreach (var test in cases.RootElement.GetProperty("cases").EnumerateArray())
        {
            int n = int.Parse(test.GetProperty("input").GetString()!);
            object expected = test.TryGetProperty("failure", out var failure) ? failure.GetString()! :
                int.Parse(test.GetProperty("value").GetString()!);
            Check(expected.Equals(Answer(n, false)), "Bad saved Counter answer.");
        }

        GivePackage? previous = null;
        foreach (bool edit in new[] { false, true, false })
        {
            var library = edit ? revised : lib;
            var pins = edit ? Reopen(y, u, b, p) : Reopen(p, x, u, a);
            var source = new GivePackage([desk, client, length, library, page], previous, entries: [Client]);
            var mixed = new GivePackage([client, desk], source, modules: [.. pins.Where(m => m.Name != "Desk")],
                entries: [Client]);
            var compiled = new GivePackage([client], previous, modules: pins, entries: [Client]);
            var bytes = compiled.Model.Write();
            Check(compiled.Model.Version == "give.entries.v19" && bytes.SequenceEqual(source.Model.Write()) &&
                bytes.SequenceEqual(mixed.Model.Write()), "Lost source, partial pin or full pin equivalence.");
            await Exercise("two libraries " + edit, compiled.Model, Indices, i => Answer(i, edit), Client);
            previous = compiled;
        }
        foreach ((string expr, string code) in new[] { ("Cuts", "MS5105"), ("Cut(0)", "MS5106"),
            ("Inches(0).amount", "MS5106"), ("At(Cuts,1,Inches(0))", "MS5106") })
        {
            var bad = new SourceText(client.Text + "private int Peek(){return " + expr + ";}", client.Path);
            Reject(() => new GivePackage([bad], previous, modules: [units, pages, original, before],
                entries: [Client]), code);
        }
        await ScalarOwners(units, desk, client);
        ModuleBoundaries(units, pages, original, before, client, lib);
    }

    private async Task ScalarOwners(GiveModule units, SourceText desk, SourceText client)
    {
        // No nested field survives in this graph. The source still needs
        // the imported nominal argument rule. The runner needs only v3.
        var element = Caller("""
            namespace Stock;
            import Length;
            private T Id<T>(T x) { return x; }
            public int Cut(int slot) { return Id<Inches>(Inches(slot)).amount; }
            """);
        var sibling = GiveModule.CreateWithImports("Spare", [new SourceText(
            "namespace Spare;import Length;public int Convert(int n){return ToTenths(Inches(n));}", "Spare.gv")],
            [units], new());
        var plain = sibling.Write();
        using (var doc = JsonDocument.Parse(plain))
            Check(doc.RootElement.GetProperty("schema").GetString() == "give.module.v22", "Ordinary dependency drift.");
        Reject(() => Reopen(Change(plain, "give.module.v22", "give.module.v37"), units.Write()), "GV2130");
        byte[]? prior = null;
        foreach (var source in new[] { element, Caller(element.Text.Replace("Id<Inches>", "Id")) })
        {
            var library = GiveModule.CreateWithImports("Stock", [source], [units], new());
            var forward = GiveModule.CreateWithImports("Desk", [desk], [units, library], new());
            Surface(library.Write(), "Cut", units);
            Surface(forward.Write(), "Lookup", library);
            var pins = Reopen(forward.Write(), plain, units.Write(), library.Write());
            Check(pins[1].Write().SequenceEqual(plain), "Unrelated pin changed.");
            var executable = new GivePackage([client], modules: pins, entries: [Client]);
            var editable = new GivePackage([client, length, source, desk], entries: [Client]);
            var bytes = executable.Model.Write();
            Check(executable.Model.Version == "give.entries.v3" && bytes.SequenceEqual(editable.Model.Write()) &&
                (prior == null || bytes.SequenceEqual(prior)), "Imported Id changed the entry format.");
            Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), "GV2130");
            await Exercise("identity", executable.Model, Indices, n => n, Client);
            prior = bytes;
        }

        // A private validator with the same name cannot replace the
        // element owner's rule, even after reopening both source documents.
        var offcut = Caller("namespace Stock;import Length;private record Offcut{Inches length;}" + LocalPredicate +
            "public int Cut(int n){return Offcut(Inches(n)).length.amount;}");
        var direct = new SourceText("namespace Counter;import Stock;public int main(int n){return Cut(n);}", client.Path);
        GivePackage? warm = null;
        foreach (int limit in new[] { 0, 10, 0 })
        {
            var owner = Rule("amount>" + limit);
            var dependency = Pin("Length", owner);
            var library = GiveModule.CreateWithImports("Stock", [offcut], [dependency], new());
            Surface(library.Write(), "Cut", dependency);
            var app = new GivePackage([direct], warm, modules: Reopen(library.Write(), dependency.Write()), entries: [Client]);
            var reference = new GivePackage([owner, offcut, direct], entries: [Client]);
            Check(app.Model.Write().SequenceEqual(reference.Model.Write()), "Validator changed after pinning.");
            await Exercise("validator " + limit, app.Model, [-1, 0, 1, 8, 10, 11], n => n <= limit ? "Contract" : n, Client);
            warm = app;
        }
    }

    // Reopening a pure inventory cannot grant a host operation. A declaration
    // on the editable consumer contributes only when a selected call needs it.
    private void ConsumerReads(SourceText client, ImmutableArray<GiveModule> pins)
    {
        SourceText Use(string decl) =>
            new(client.Text.Replace("import Desk;", "import Desk;" + decl), client.Path);
        var clean = new GivePackage([client], modules: pins, entries: [Client]);
        const string hook = "read int Spare(int n);";
        var dormant = Use(hook);
        var declared = new GivePackage([dormant], clean, modules: pins, entries: [Client]);
        Check(clean.Model.Write().SequenceEqual(declared.Model.Write()) &&
            declared.Model.Link([Client], [])[Client] != null, "Unused caller declaration needed a grant.");
        Reject(() => GiveModule.CreateWithImports("Counter", [dormant], pins, new()), "GV2130");
        Reject(() => new GivePackage([Use("ordered ledger int Save(int n);")], declared,
            modules: pins, entries: [Client]), "GV2130");
        Reject(() => new GivePackage([dormant, new SourceText(
            "namespace Counter;ordered ledger int Save(int n);private int Other(int n){return Save(n);}", "B.gv")],
            declared, modules: pins, entries: [Client]), "GV2130");

        const string name = "host.Counter.Spare";
        var choose = new SourceText(dormant.Text.Replace("return Lookup(slot);",
            "return if (slot < 0) { Spare(slot) } else { Lookup(slot) };"), client.Path);
        var service = new GivePackage([choose], declared, modules: pins, entries: [Client]);
        Reject(() => service.Model.Link([Client], []), name);
        HostBinding grant = new(new(name, ["int"], "int", Effect.Read));
        var calls = new List<int>();
        var runner = new EntryRunner(service.Model.Link([Client], [grant])[Client], (_, args) =>
        {
            calls.Add((int)args[0]);
            return 2;
        });
        Check(runner.RunChecked([1]).Equals(0) && calls.Count == 0 && runner.Run([-1]).Equals(2) &&
            calls.SequenceEqual([-1]), "Conditional caller read not isolated.");
        var back = new GivePackage([client], service, modules: pins, entries: [Client]);
        Check(back.Model.Write().SequenceEqual(clean.Model.Write()), "Stale read after deleting hook.");
    }

    private void ModuleBoundaries(GiveModule units, GiveModule pages, GiveModule library, GiveModule desk,
        SourceText client, SourceText lib)
    {
        void Deny(string source, string code, string? token = null) =>
            Reject(() => GiveModule.CreateWithImports("Stock", [Caller(source)], [pages, units], new()), code, token);
        Deny(lib.Text.Replace("Inches(12)", "Millimetres(12)"), "MS5108", "Millimetres(12)");
        Deny(lib.Text + "public Page<Inches> Leak(){return Cuts;}", "GV4011");
        var spare = GiveModule.CreateWithImports("Stock",
            [Caller(lib.Text + "private int Unused(int[] items){return 2;}")], [pages, units], new());
        Reject(() => Reopen(Change(spare.Write(), "give.module.v38", "give.module.v37"), units.Write(), pages.Write()),
            "GV2084");
        Deny(lib.Text + "public record PublicPair{int x;}", "GV2130");
        Deny(lib.Text + "private int Wrong(){return At<Inches>(Cuts, 0, Millimetres(1)).amount;}", "MS3058");
        Deny(lib.Text.Replace("import Length;", "import Length; read int Spare(int n);"), "GV2084");
        var rule = Pin("Length", Rule("amount>0"));
        Reject(() => GiveModule.CreateWithImports("Stock", [lib], [pages, rule], new()), "GV2015");
        var peer = new SourceText("namespace Stock;public int Value(){return At(Cuts,0,Inches(1)).amount;}", "Peer.gv");
        Reject(() => GiveModule.CreateWithImports("Stock", [lib, peer], [pages, units], new()), "GV2084");
        ImmutableArray<GiveModule> closure = [library, pages, units, desk];
        ConsumerReads(client, closure);
        Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [client], modules: closure, entries: [Client]),
            "GV2130");
        var impure = new SourceText("namespace Stops;import Desk;read int Rate(int n);" +
            "public int Value(int n){return Lookup(n);}", "Stops.gv");
        Reject(() => GiveModule.CreateWithImports("Stops", [impure], closure, new()), "GV2130");

        // Reading a batch is not composing an app. The disconnected read
        // library keeps its own pin and authority requirements. Neither
        // mixed application nor a mixed dependency chain is admitted.
        var carrier = Pin("Carrier", new SourceText("namespace Carrier;read int Rate(int n);" +
            "public int Quote(int n){return Rate(n);}", "Carrier.gv"));
        var batch = Reopen(library.Write(), carrier.Write(), desk.Write(), units.Write(), pages.Write());
        Check(batch[1].Write().SequenceEqual(carrier.Write()), "Disconnected read library changed.");
        Reject(() => new GivePackage([client], modules: batch, entries: [Client]), "GV2130");
        var crossed = new SourceText("namespace Crossed;import Desk;import Carrier;" +
            "public int Used(int n){return Lookup(n);}", "Crossed.gv");
        Reject(() => GiveModule.CreateWithImports("Crossed", [crossed], batch, new()), "GV2130");
        var isolated = new GivePackage([client], modules: [.. batch.Where(m => m.Name != "Carrier")],
            entries: [Client]);
        Check(isolated.Model.Link([Client], [])[Client] != null, "Disconnected read required a grant.");
        SharedUnit(units, pages, library, desk, client);
    }

    // A shared dependency is not an edge between its consumers. Check their
    // different authority requirements and the single validation budget.
    private void SharedUnit(GiveModule units, GiveModule pages, GiveModule stockModule, GiveModule desk, SourceText client)
    {
        const string provider = "host.Charge.Rate";
        var reader = new SourceText("""
            namespace Charge;
            import Length;
            read int Rate(int tenths);
            private const int Base = ToTenths(Inches(1));
            public int Fee(int n) {
                return if (n == 0) { Base } else { Rate(ToTenths(Inches(n))) };
            }
            """, "Charge.gv");
        var consumer = new SourceText("namespace Cart;import Charge;public int main(int n){return Fee(n);}", "Cart.gv");
        var charged = GiveModule.CreateWithImports("Charge", [reader], [units], new());
        var documents = new[] { desk, charged, units, pages, stockModule }.Select(m => m.Write()).ToArray();
        using (var doc = JsonDocument.Parse(documents[1]))
            Check(doc.RootElement.GetProperty("schema").GetString() == "give.module.v36", "Read pin lost its profile.");
        var complete = Reopen(documents);
        foreach (var (i, bytes) in documents.Index())
            Check(complete[i].Write().SequenceEqual(bytes), "Unrelated branch changed a module.");
        var reversed = Reopen([.. documents.Reverse()]);
        Check(complete.Select(m => Hash(m.Write())).SequenceEqual(reversed.Reverse().Select(m => Hash(m.Write()))),
            "Input order changed the shared owner.");
        var app = new GivePackage([client], modules: [.. complete.Where(m => m.Name != "Charge")], entries: [Client]);
        Check(app.Model.Link([Client], [])[Client] != null, "The pure branch inherited a grant.");
        const string cart = "Cart.main";
        var order = new GivePackage([consumer], modules: [complete[1], complete[2]], entries: [cart]);
        Check(order.Model.Write().SequenceEqual(new GivePackage([consumer, length, reader], entries: [cart]).Model.Write()),
            "The read branch changed after reopening.");
        Reject(() => order.Model.Link([cart], []), provider);
        HostBinding grant = new(new(provider, ["int"], "int", Effect.Read));
        var requests = new List<int>();
        var runner = new EntryRunner(order.Model.Link([cart], [grant])[cart], (_, args) =>
        {
            requests.Add((int)args[0]);
            return 17;
        });
        Check(runner.RunChecked([0]).Equals(254) && runner.Run([0]).Equals(254) && requests.Count == 0 &&
            runner.RunChecked([12]).Equals(17) && runner.Run([12]).Equals(17) &&
            requests.SequenceEqual([3048, 3048]), "Read branch demand or conversion changed.");
        Reject(() => new GivePackage([client, consumer], modules: complete, entries: [cart, Client]), "GV2130");

        // Derive a limit sufficient for either branch on its own, so a
        // future change in the number of constant slots cannot mask the test.
        static long Needed(params byte[][] branch)
        {
            var pins = branch.Select(Saved).ToArray();
            long low = 0, high = 1024;
            GiveModule.ReadMany(pins, new(Slots: high));
            while (low < high)
            {
                long middle = (low + high) / 2;
                try { GiveModule.ReadMany(pins, new(Slots: middle)); high = middle; }
                catch (InvalidDataException error) when (error.Message.Contains("GV2080", StringComparison.Ordinal))
                { low = middle + 1; }
            }
            return low;
        }
        long pageSlots = Needed(documents[0], documents[2], documents[3], documents[4]);
        long readSlots = Needed(documents[1], documents[2]);
        var budget = new GiveConstantLimits(Slots: Math.Max(pageSlots, readSlots));
        Reject(() => GiveModule.ReadMany(documents.Select(Saved), budget), "GV2080");
        Reject(() => GiveModule.ReadMany(documents.Reverse().Select(Saved), budget), "GV2080");
        Check(GiveModule.ReadMany(documents.Select(Saved), new(Slots: pageSlots + readSlots)).Length == 5,
            "Shared validation failed within the combined budget.");
    }
}
