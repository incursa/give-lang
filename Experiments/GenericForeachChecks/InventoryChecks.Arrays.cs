// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private readonly SourceText series = new(Read("Series.gv"), "Series.gv");
    private readonly SourceText growing = Caller(Read("grow.Stock.gv"));

    private async Task GrowingArrays()
    {
        var units = Pin("Length", length);
        var lists = Pin("Collections", series);
        Check(Hash(lists.Write()) == "d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335",
            "Series pin changed.");
        var original = new GivePackage([growing, series, length], entries: [Entry]);
        byte[] wire = original.Model.Write();
        string text = Encoding.UTF8.GetString(wire);
        Check(original.Model.Version == "give.entries.v17" && text.Contains("record.Inches.amount.int@unit.Length") &&
            !text.Contains("record.Inches.amount.int@unit.Stock") &&
            text.Contains("record.Array_Inches.c0.bytes.length.int@unit.Stock"), "Lost row or array ownership.");
        var explicitTypes = Caller(growing.Text.Replace("Push(", "Push<Inches>(").Replace("Read(", "Read<Inches>("));
        foreach (var other in new[]
        {
            new GivePackage([length, series, growing], original, entries: [Entry]),
            new GivePackage([growing, length], modules: [lists], entries: [Entry]),
            new GivePackage([growing, series], modules: [units], entries: [Entry]),
            new GivePackage([growing], modules: [units, lists], entries: [Entry]),
            new GivePackage([explicitTypes], modules: [lists, units], entries: [Entry])
        }) Check(wire.SequenceEqual(other.Model.Write()), "Series changed across inference or pin boundary.");

        int[] cuts = [.. Cuts, 13];
        object Converted(int i) => ConvertLength(i >= 0 && i < cuts.Length ? cuts[i] : -1, 254);
        using var saved = JsonDocument.Parse(Read("grow.Stock.gv.tests.json"));
        var slots = new List<int>();
        foreach (var test in saved.RootElement.GetProperty("cases").EnumerateArray())
        {
            int i = int.Parse(test.GetProperty("input").GetString()!);
            slots.Add(i);
            object want = test.TryGetProperty("failure", out var reason) ? reason.GetString()! :
                int.Parse(test.GetProperty("value").GetString()!);
            Check(want.Equals(Converted(i)), "Bad saved answer for slot " + i);
        }
        await Exercise("nine cuts", original.Model, [.. slots, int.MinValue, int.MaxValue], Converted);
        var sizes = new GivePackage([growing], modules: [lists, units], entries: ["Stock.Size"]);
        await Exercise("immutable sizes", sizes.Model, [0, 1, 0, 2, -1], n => n is 0 or 1 ? 8 + n : "Contract", "Stock.Size");

        // Compare the same inventory with a concrete row array. No fallback
        // applies to indexing. The overflowing length is a valid stored value.
        var concrete = Caller(growing.Text.Replace("import Collections;", "")
            .Replace("Series<Inches>", "Inches[]").Replace("Start<Inches>()", "Inches[]()")
            .Replace("Push(", "Append(").Replace(".values", "").Replace("Read(Extended(), slot, Inches(-1))", "Extended()[slot]"));
        var raw = new GivePackage([concrete, length], original, entries: [Entry]);
        Check(raw.Model.Write().SequenceEqual(new GivePackage([concrete], modules: [units], entries: [Entry]).Model.Write()),
            "Array pin changed the model.");
        await Exercise("direct index", raw.Model, slots, i => i is < 0 or > 8 ? "Bounds" : Converted(i));

        var revise = Caller(growing.Text.Replace("return ToTenths(Read(Extended(), slot, Inches(-1)));",
            "var today=Extended();var fixedCuts=Change(today,4,Inches(12));" +
            "return Require(Read(today,4,Inches(0)).amount==8454661,ToTenths(Read(fixedCuts,slot,Inches(-1))));"));
        var update = new GivePackage([revise], original, modules: [units, lists], entries: [Entry]);
        await Exercise("replace", update.Model, slots, i => i == 4 ? 3048 : Converted(i));
        Check(wire.SequenceEqual(original.Model.Write()), "Rebinding replaced an earlier snapshot.");

        void Deny(SourceText caller, string code, string? token = null)
        {
            Reject(() => new GivePackage([caller, length, series], original, entries: [Entry]), code, token);
            Reject(() => new GivePackage([caller], modules: [lists, units], entries: [Entry]), code, token);
        }
        Deny(Caller(revise.Text.Replace("Change(today,4,Inches(12))", "Change(today,4,Millimetres(12))")), "GV2084", "Change");
        Deny(Caller(revise.Text.Replace("Change(today,4,Inches(12))", "Change<Inches>(today,4,Millimetres(12))")),
            "MS3058", "Millimetres(12)");
        Deny(Caller(growing.Text + "private int Unused(){return Count(ReplaceAt(Saved.values,0,Millimetres(1)));}"),
            "MS5108", "Millimetres(1)");
        Deny(Caller(growing.Text + "public Inches[] Leak(){return Saved.values;}"), "GV4011");
        Deny(Caller(growing.Text + "public Series<Inches> Leak(){return Saved;}"), "GV4011");
        Deny(Caller(growing.Text.Replace("import Length;", "import Length; read int Spare(int key);")), "GV2084");
        await GrowingModules(units, lists);
        Reject(() => new GivePackage([growing], modules: [lists, Pin("Length", Rule("amount>0"))],
            entries: [Entry]), "GV2015");

        await ArrayValidation();
        await ArrayOwners();
    }

    private async Task ArrayValidation()
    {
        var variants = new (string Name, string Declarations, string Body, bool Serial)[]
        {
            ("row length", "", "return Count(Append(Inches[](),Inches(n)));", false),
            ("row value", "", "return Append(Inches[](),Inches(n))[0].amount;", false),
            ("recovery", "", "return Recover(Append(Inches[](),Inches(n))[0].amount,77);", false),
            ("guard", "", "return if(n>0){Append(Inches[](),Inches(n))[0].amount}else{77};", false),
            ("tag", Wrapper, "return Append(Offcut[](),Offcut(Inches(n),42))[0].tag;", false),
            ("outer validator", Outer, "return Append(Offcut[](),Offcut(Inches(n),42))[0].tag;", false),
            ("serial tag", Wrapper, "var a=Append(Offcut[](),Offcut(Inches(n),42));return a[0].tag;", true),
            ("lazy sibling", Wrapper, "return Append(Offcut[](),Offcut(Inches(n),1/(n-n)))[0].length.amount;", false),
            ("foreach", "", "var a=Append(Inches[](),Inches(n));var r=0;foreach(var cut in a){r=cut.amount;}return r;", false),
            ("change", "", "var a=Append(Inches[](),Inches(13));var b=ReplaceAt(a,0,Inches(n));" +
                "return Require(a[0].amount==13,b[0].amount);", false)
        };
        foreach (var variant in variants)
        {
            var file = Offcut(variant.Declarations, variant.Body, variant.Serial);
            GivePackage? previous = null;
            foreach (int limit in new[] { 0, 10, 0 })
            {
                var unit = Rule("amount>" + limit);
                var local = new GivePackage([Local(file, unit)], entries: [Entry]).Model;
                var run = new EntryRunner(local.Link([Entry], [])[Entry], (_, _) => throw new Exception("Host."));
                var warm = new GivePackage([file, unit], previous, entries: [Entry]);
                var units = Pin("Length", unit);
                var pinned = new GivePackage([file], modules: [units], entries: [Entry]);
                Check(warm.Model.Write().SequenceEqual(pinned.Model.Write()), "Stale imported array " + variant.Name);
                object Expected(int n)
                {
                    object reference;
                    try { reference = run.RunChecked([n]); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { reference = failure.ToString(); }
                    object want = variant.Name switch
                    {
                        "tag" => 42,
                        "guard" when n <= 0 => 77,
                        "recovery" when n <= limit => 77,
                        "outer validator" when n <= 2 => "Contract",
                        _ when n <= limit => "Contract",
                        "row length" => 1,
                        "outer validator" or "serial tag" => 42,
                        _ => n
                    };
                    Check(reference.Equals(want), $"Local {variant.Name}({n}) expected {want}, got {reference}.");
                    return want;
                }
                int[] inputs = [-1, 0, 1, 2, 8, 10, 11, 12, int.MaxValue];
                await Exercise(variant.Name, warm.Model, inputs, Expected);
                // Move the identical body behind a call. Only the declaring
                // unit can validate Inches, including a pure length query.
                var lib = Caller(file.Text.Replace("int main(", "int Cut("));
                var counter = new SourceText("namespace Counter;import Stock;" +
                    "public int main(int n){return Cut(n);}", "Counter.gv");
                var module = GiveModule.CreateWithImports("Stock", [lib], [units], new());
                Profile(module, Storage, units);
                var graph = new GivePackage([counter], modules: Reopen(units.Write(), module.Write()), entries: [Client]);
                var source = new GivePackage([counter, lib, unit], entries: [Client]);
                Check(graph.Model.Write().SequenceEqual(source.Model.Write()), "Saved array drift in " + variant.Name);
                await Exercise("library " + variant.Name, graph.Model, inputs, Expected, Client);
                previous = warm;
            }
        }
    }

    private async Task ArrayOwners()
    {
        // A projection from the selected row needs its own constructor
        // and a valid index. Neither the other child nor an unused payload
        // is needed to observe the length of the resulting array.
        var supplier = new SourceText("""
            namespace Length;
            public record Inner{int payload;int key;requires Valid;}
            private bool Valid(int payload,int key){return key>0;}
            public record Pair{int unused;Inner left;Inner right;}
            """, length.Path);
        const string body = """
            var pair=Pair(1/0,Inner(1/0,n),Inner(1/0,1-n));
            var rows=Append(Pair[](),pair);
            var child=rows[n/2].right;
            return Count(Append(Inner[](),child));
            """;
        var client = Offcut("", body);
        var local = new GivePackage([Local(client, supplier)], entries: [Entry]);
        var source = new GivePackage([client, supplier], entries: [Entry]);
        var pinned = new GivePackage([client], modules: [Pin("Length", supplier)], entries: [Entry]);
        Check(source.Model.Write().SequenceEqual(pinned.Model.Write()), "Nested row lost its owner.");
        foreach (var model in new[] { source.Model, local.Model })
            await Exercise("selected child", model, [-2, -1, 0, 1, 2], n => n switch
            {
                -1 or 0 => 1,
                1 => "Contract",
                _ => "Bounds"
            });

        // Resolve byte and string in the declaring namespace, even with
        // consumer records of those names. Rebinding must not change columns.
        var lexical = new SourceText("""
            namespace Length;
            public record Measure{byte number;string label;}
            public Measure Make(int n){return Measure((byte)n,"ab");}
            public int Value(Measure x){return (int)x.number+Length(x.label);}
            """, length.Path);
        const string aliases = "private record byte{int n;}private record string{int x;}";
        const string read = "var saved=Append(Measure[](),Make(n));return Value(saved[0]);";
        var start = new GivePackage([Offcut("", read), lexical], entries: [Entry]);
        var shadow = Offcut(aliases, read);
        var warm = new GivePackage([shadow, lexical], start, entries: [Entry]);
        var cold = new GivePackage([shadow], modules: [Pin("Length", lexical)], entries: [Entry]);
        Check(warm.Model.Write().SequenceEqual(cold.Model.Write()) &&
            warm.Model.Write().SequenceEqual(start.Model.Write()), "A contextual alias captured the stored primitive.");
        await Exercise("protected primitives", cold.Model, [-1, 0, 7, 255, 256],
            n => n is >= 0 and <= 255 ? n + 2 : "Overflow");

        foreach (string name in new[] { "byte", "string" })
        {
            var declared = new SourceText($"namespace Length;public record {name}{{int value;}}", length.Path);
            var nominal = Offcut("", $"return Append({name}[](),{name}(n))[0].value;");
            var aliased = new GivePackage([nominal], warm, modules: [Pin("Length", declared)], entries: [Entry]);
            Check(aliased.Model.Write().SequenceEqual(new GivePackage([nominal, declared],
                entries: [Entry]).Model.Write()), name + " nominal row changed.");
            await Exercise("nominal " + name, aliased.Model, [-1, 0, 256, int.MaxValue], n => n);
        }
    }
}
