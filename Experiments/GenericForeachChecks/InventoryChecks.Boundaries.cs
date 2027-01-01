// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    // The same call must keep its meaning with and without a page declaration.
    // Inferred arguments, unlike explicit ones, obtain their evidence at the call.
    private async Task ArgumentOwnership()
    {
        const string id = "private T Id<T>(T v){return v;}";
        var helper = new SourceText("namespace Stock;" + id, "Generic.gv");
        var layout = new SourceText("namespace Stock;private record Box<T>{T item;}", "Layout.gv");
        var unused = new SourceText("namespace Stock;import Give.Collections;private int Hint(){return 99;}", "Hint.gv");
        var effectful = new SourceText("namespace Rates;read int Get(int n);public int Read(int n){return Get(n);}", "Rates.gv");
        foreach (bool peer in new[] { false, true })
        foreach (bool inferred in new[] { false, true })
        {
            string function = inferred ? "Id" : "Id<Inches>";
            var client = Offcut(peer ? "" : id, $"var p={function}(Inches(n));return p.amount;");
            var wrong = Caller(client.Text.Replace("Inches(n)", "Millimetres(n)").Replace("return p.amount;", "return ToTenths(p);"));
            GivePackage? prior = null;
            foreach (int limit in new[] { 0, 10, 0 })
            {
                var unit = Rule("amount>" + limit);
                var pin = Pin("Length", unit);
                byte[]? expected = null;
                foreach (var extra in new SourceText[][] { [], [layout], [page, unused], [] })
                {
                    SourceText[] peers = peer ? [helper, .. extra] : extra;
                    var warm = new GivePackage([client, unit, .. peers], prior, entries: [Entry]);
                    var cold = new GivePackage([client, .. peers], modules: [pin], entries: [Entry]);
                    expected ??= warm.Model.Write();
                    Check(warm.Model.Version == "give.entries.v3" && expected.SequenceEqual(warm.Model.Write()) &&
                        expected.SequenceEqual(cold.Model.Write()), "An unrelated declaration changed Id.");
                    Reject(() => new GivePackage([wrong, unit, .. peers], warm, entries: [Entry]),
                        "MS3058", inferred ? "p" : "Millimetres(n)");
                    Reject(() => new GivePackage([client, unit, effectful, .. peers], warm, entries: [Entry]), "GV2084");
                    prior = warm;
                }
                await Exercise(function, prior!.Model, [0, 8, 10, 11], n => n > limit ? n : "Contract");
            }
        }

        foreach (string name in new[] { "Money", "byte", "char", "uint", "string" })
        {
            var provider = new SourceText("namespace Retail;public record " + name +
                "{int v;requires Valid;}private bool Valid(int n){return n>0;}", "Retail.gv");
            var client = Caller("namespace Stock;import Give.Collections;import Retail;" + LocalPredicate +
                $"private const Page<{name}> Shelf=Page<{name}>(" + string.Join(",", Enumerable.Repeat(name + "(10)", 8)) +
                $");public int main(int n){{return At(With(Shelf,5,{name}(7)),n,{name}(0)).v;}}");
            var compiled = new GivePackage([client, provider, page], entries: [Entry]);
            var pinned = new GivePackage([client], modules: [Pin("Give.Collections", page), Pin("Retail", provider)],
                entries: [Entry]);
            Check(compiled.Model.Write().SequenceEqual(pinned.Model.Write()), name + " changed identity.");
            await Exercise(name, pinned.Model, [-1, 0, 5, 7, 8], n => n is < 0 or > 7 ? "Contract" : n == 5 ? 7 : 10);
        }
    }

    private void Boundaries()
    {
        var units = Pin("Length", length);
        var pages = Pin("Give.Collections", page);
        var project = new GivePackage([stock, page, length], entries: [Entry]);
        void Deny(string source, string code, string? token = null)
        {
            var bad = Caller(source);
            Reject(() => new GivePackage([bad, page, length], project, entries: [Entry]), code, token);
            Reject(() => new GivePackage([bad], modules: [pages, units], entries: [Entry]), code, token);
        }
        Deny(stock.Text.Replace("Inches(12)", "Millimetres(12)"), "MS5108", "Millimetres(12)");
        Deny(stock.Text.Replace("At(Cuts", "At(With<Inches>(Cuts,0,Millimetres(1))"), "MS3058", "Millimetres(1)");
        Deny(stock.Text.Replace("Inches(-1)", "Millimetres(-1)"), "GV2084", "At");
        Deny(stock.Text + "private int Bad(){return At<Inches>(Cuts,1,Millimetres(1)).amount;}", "MS3058");
        Deny(stock.Text + "public Page<Inches> Expose(){return Cuts;}", "GV4011");
        Deny(stock.Text + "public record Leak {Page<Inches> items;}", "GV4011");
        Deny(stock.Text + "public Inches Expose(){return At(Cuts,1,Inches(-1));}", "GV4011");
        Deny(stock.Text.Replace("import Length;", "import Length; read int Spare(int n);"), "GV2084");
        Deny(stock.Text + "public int Bad(Inches[] vals){return 0;}", "GV4011");
        var concrete = Offcut(Wrapper, "return ToTenths(Offcut(Inches(n),42).length);");
        foreach (string scope in new[] { "public", "internal" })
        {
            Deny(concrete.Text.Replace("private record", scope + " record"), "GV4004", "Inches");
            Deny(concrete.Text + scope + " Offcut Leak(int n){return Offcut(Inches(n),0);}", "GV4011");
        }
        Deny(concrete.Text + "private int Other(int n){return Offcut(Millimetres(n),2).tag;}", "MS5108");
        Deny(concrete.Text + "private record Inches { int amount; }", "Ambiguous record 'Inches'");
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(stock), [pages, units]), "GV2084");
        Reject(() => units.Link(SyntaxTree.ParseGiveText(concrete)), "GV4004");
        var conflict = new SourceText("namespace Survey;public record Inches{int amount;}", "Survey.gv");
        var both = Caller(stock.Text.Replace("import Length;", "import Length;import Survey;"));
        Reject(() => new GivePackage([both, length, page, conflict], entries: [Entry]), "Ambiguous record 'Inches'");
        Reject(() => new GivePackage([both], modules: [Pin("Survey", conflict), pages, units], entries: [Entry]),
            "Ambiguous record 'Inches'");

        // Freezing the whole page must check even an unused element.
        var strict = Rule("amount>=0 && amount!=13");
        var sealedUnit = Pin("Length", strict);
        foreach (int amount in Cuts)
        {
            var bad = Caller(stock.Text.Split("public int main")[0].Replace($"Inches({amount})", "Inches(13)") +
                "public int main(int n){return 3;}");
            Reject(() => new GivePackage([bad, page, strict], entries: [Entry]), "GV2015");
            Reject(() => new GivePackage([bad], modules: [pages, sealedUnit], entries: [Entry]), "GV2015");
        }

        var store = new SourceText(stock.Text.Split("public int main")[0], "Maker.gv");
        var peer = Caller("namespace Stock;public int main(int n){return ToTenths(At(Cuts,n,Inches(-1)));}");
        Reject(() => new GivePackage([length, page, store, peer], entries: [Entry]), "GV2084");
        var seller = new SourceText(stock.Text.Replace("public int main(", "private int Lookup("), "Maker.gv");
        var buyer = Caller("namespace Stock;public int main(int n){return Lookup(n);}");
        var shared = new GivePackage([length, page, seller, buyer], entries: [Entry]);
        Check(new EntryRunner(shared.Model.Link([Entry], [])[Entry], (_, _) => throw new Exception("Host."))
            .RunChecked([0]).Equals(3048), "A scalar lookup was hidden from a peer.");
    }

    private async Task Specialization()
    {
        // Both nominal names and both physical layouts coincide. One field of
        // each item is live, and they are different fields.
        const string left = "record.Item.a.int.b.int@unit.Left.Units";
        const string right = "record.Item.a.int.b.int@unit.Right.Units";
        const string original = "record.Pair.skip.int.left.(Item.a.int.b.int:Left.Units).right.(Item.a.int.b.int:Right.Units)@unit.Store.USA";
        const string reduced = "record.Pair.left.(Item.a.int:Left.Units).right.(Item.b.int:Right.Units)@unit.Store.USA";
        static Activity Op(int id, string name, string type, params int[] xs) =>
            new(id, Form.Apply, name, type, [.. xs], [], []);
        EntryPackage Pair(bool wrongInput = false, bool wrongOutput = false) => new([new(Entry, Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
            Op(3, "Record", left, 1, 2), Op(4, "Record", right, 1, 2),
            Op(5, "Record", original, 1, wrongInput ? 4 : 3, 4),
            Op(6, "Field.1", left, 5), Op(7, "Field.3", wrongOutput ? left : right, 5),
            Op(8, "Field.0", "int", 6), Op(9, "Field.1", "int", 7), Op(10, "Sub", "int", 8, 9)
        ], 10))], [Entry]);
        var both = Pair();
        var tiny = GiveSpecialization.Apply(both);
        Check(tiny.Definitions.Single().Plan.Steps.Any(s => s.Activity.Type == reduced),
            "Specialization conflated layouts or lost their owners.");
        Reject(() => Pair(wrongInput: true), "Record' at Stock.main slot 5");
        Reject(() => Pair(wrongOutput: true), "Field.3' at Stock.main slot 7");
        foreach (var plan in new[] { both, tiny })
        {
            var model = EntryPackage.Read(plan.Write());
            Check(GiveSpecialization.Apply(model).Write().SequenceEqual(tiny.Write()), "Unstable record pruning.");
            var link = model.Link([Entry], [])[Entry];
            var sync = new EntryRunner(link, (_, _) => throw new Exception("Host."));
            var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Host."));
            foreach (var (x, y) in new[] { (3, 17), (-4, 0), (17, 3) })
            {
                Check(sync.RunChecked([x, y]).Equals(x - y) && sync.Run([x, y]).Equals(x - y) &&
                    (await asyncRunner.RunCheckedAsync([x, y])).Equals(x - y) &&
                    (await asyncRunner.RunAsync([x, y])).Equals(x - y), "Reordered nominal operands.");
                outcomes += 4;
            }
        }
        var plain = new NamedPlan("Stock.Identity", Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)
        ], 1));
        var dormant = new EntryPackage([.. both.Definitions, plain], [plain.Name]);
        var removed = GiveSpecialization.Apply(dormant);
        Check(removed.Version == "give.entries.v1" && !removed.UsesForeignFields, "Upgraded an empty layout set.");
    }
}
