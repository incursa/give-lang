// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class RelinkChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        void Reject(Action work, string reason = "")
        {
            try { work(); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected rejection " + reason);
        }
        static EntryEffectContract Read(string text) => EntryEffectContract.Read(Encoding.UTF8.GetBytes(text));
        static EntryEffectContract Review(EntryPackage p, string name) =>
            EntryEffectContract.Read(EntryEffects.Infer(p, name).Write());

        // Relink the same client to a changed private implementation. The
        // ignored read is present at link time even when it never runs.
        const string shop = """
            namespace Shop;
            import Rates;
            read int Backup(int n);
            ordered journal(post,audit) int Log(int n);
            public int Pay(int n) { return Price(n,Backup(n)); }
            public int Report(int n) { var ignored=Log(n); return n; }
            public int Clean(int n) { return n; }
            """;
        const string rates = """
            namespace Rates;
            private int Adjust(int n, int extra) { return n+1; }
            public int Price(int n, int spare) { return Adjust(n,spare); }
            """;
        static GivePackage Build(string api, string library, GivePackage? prior = null) =>
            new([new(api, "Shop.gv"), new(library, "Rates.gv")], prior);
        const string pay = "Shop.Pay", report = "Shop.Report", clean = "Shop.Clean";
        var old = Build(shop, rates);
        var before = EntryEffects.Infer(old.Model, pay);
        Check(before.Operations is [{ Requirement.Name: "host.Shop.Backup", Possible: false }], "Dormant read");
        byte[] bytes = before.Write();
        var cold = EntryEffectContract.Read(bytes);
        Array.Clear(bytes);
        var log = Review(old.Model, report);
        var plain = Review(old.Model, clean);
        var backup = new HostBinding(new("host.Shop.Backup", ["int"], "int", Effect.Read));
        var journal = new HostBinding(new("host.Shop.Log", ["int"], "int", Effect.Ordered,
            "journal", ["post", "audit"]), "audit-instance");
        var changed = Build(shop, rates.Replace("n+1", "n+4"), old);
        var actual = EntryEffects.Infer(changed.Model, pay);
        Check(actual.PackageSha256 != before.PackageSha256 && actual.ContractSha256 == before.ContractSha256,
            "Changed imported implementation");
        var links = EntryEffectContract.Link(changed.Model, [log, cold], [journal, backup]);
        Check(links.Count == 2 && links[pay].Bindings.Count == 1 && links[report].Bindings.Count == 1 &&
            links[report].Bindings[journal.Contract.Name] == journal && !links.ContainsKey(clean) &&
            links[report].Application == links[pay].Application, "Joint link or least authority");
        var runner = new EntryRunner(links[pay], (_, _) => throw new Exception("Demanded ignored callback"));
        Check(runner.RunChecked([8]).Equals(12) && runner.Run([8]).Equals(12), "Stale implementation");
        int calls = 0;
        var logger = new EntryRunner(links[report], (binding, args) =>
        {
            if (binding != journal) throw new Exception("Wrong explicit binding");
            calls++;
            return args[0];
        });
        Check(logger.RunChecked([8]).Equals(8) && calls == 1, "Unused ordered log");

        var active = Build(shop, rates.Replace("n+1", "n+extra"), old).Model;
        var hot = Review(active, pay);
        Reject(() => cold.Check(EntryEffects.Infer(active, pay)), "Previously dormant");
        Reject(() => EntryEffectContract.Link(active, [cold], [backup]), "Previously dormant");
        // The second root must be checked before attempting to resolve the first.
        Reject(() => EntryEffectContract.Link(active, [log, cold], []), "Previously dormant");
        hot.Check(before);
        var reduced = Build(shop.Replace("Backup(n)", "0"), rates, old).Model;
        Check(EntryEffectContract.Link(reduced, [cold], [backup])[pay].Bindings.IsEmpty,
            "A removed requirement retained an unused grant");
        var added = Build(shop.Replace("Clean(int n) {", "Clean(int n) { var x=Log(n);"), rates, old).Model;
        Reject(() => EntryEffectContract.Link(added, [plain], [journal]), "host.Shop.Log");
        Reject(() => EntryEffectContract.Link(old.Model, [cold], []), "host.Shop.Backup");
        Reject(() => EntryEffectContract.Link(old.Model, [log], [journal with { Scope = null }]), "receiver");
        Reject(() => EntryEffectContract.Link(old.Model, [log], [journal with
            { Contract = journal.Contract with { Groups = ["post"] } }]), "incompatible");
        Reject(() => EntryEffectContract.Link(old.Model, [plain], default), "bindings");
        Reject(() => EntryEffectContract.Link(old.Model, [plain], [backup, backup]), "duplicate");
        Reject(() => EntryEffectContract.Link(old.Model, [], []));
        Reject(() => EntryEffectContract.Link(old.Model, default, []));
        Reject(() => EntryEffectContract.Link(old.Model, [null!], []));
        Reject(() => EntryEffectContract.Link(old.Model, [cold, Review(old.Model, pay)], [backup]), "distinct");
        Reject(() => EntryEffectContract.Link(old.Model, [.. Enumerable.Repeat(plain, 1025)], []));
        Reject(() => plain.Check(before), "signature");

        string plainText = Encoding.UTF8.GetString(EntryEffects.Infer(old.Model, clean).Write());
        var hidden = Read(plainText.Replace(clean, "Rates.Adjust"));
        Reject(() => EntryEffectContract.Link(old.Model, [hidden], []), "private");
        var otherInput = Read(plainText.Replace("[\"int\"]", "[\"long\"]"));
        Reject(() => EntryEffectContract.Link(old.Model, [otherInput], []), "signature");

        // Pure host operations still require a provider. Width alone
        // cannot establish identity when two argument types are exchanged.
        const string pair = "Api.Join";
        static EntryPackage Callback(bool reverse = false, string name = "host.Join", Effect mode = Effect.Pure)
        {
            var body = Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Argument, "Parameter", "uint", [], [], [], Literal: 1),
                new(3, Form.Apply, name, "int", reverse ? [2, 1] : [1, 2], [], [], mode)
            ], 3);
            return new([new(pair, body)], [pair]);
        }
        var callback = Callback();
        var join = Review(callback, pair);
        var provider = new HostBinding(new("host.Join", ["int", "uint"], "int", Effect.Pure));
        Check(EntryEffectContract.Link(callback, [join], [provider])[pair].Bindings.Count == 1, "Pure callback");
        Reject(() => EntryEffectContract.Link(callback, [join], []), "incompatible");
        foreach (var change in new[] { Callback(true), Callback(name: "host.join"), Callback(mode: Effect.Read) })
            Reject(() => EntryEffectContract.Link(change, [join], [provider]), "Outside ceiling");
        const string reordered = """
            { "output":"int", "export":"Api.Join", "operations":[
              {"possible":true,"resource":null,"groups":null,"effect":"pure","output":"int",
               "inputs":["int","uint"],"name":"host.Join"}],
              "inputs":["int","uint"],"schema":"give.effects.v1" }
            """;
        var effect = EntryEffects.Infer(callback, pair);
        Read(reordered).Check(effect);
        checks++;
        Reject(() => Read(reordered.Replace("\"inputs\":[\"int\",\"uint\"],\"schema\"",
            "\"inputs\":[\"uint\",\"int\"],\"schema\"")).Check(effect), "signature");
        Reject(() => Read(reordered.Replace("\"int\"", "\"long\"")).Check(effect), "signature");
        string grouped = Encoding.UTF8.GetString(EntryEffects.Infer(old.Model, report).Write());
        var ordered = EntryEffects.Infer(old.Model, report);
        var dormantLog = Read(grouped.Replace(":true", ":false"));
        Reject(() => EntryEffectContract.Link(old.Model, [dormantLog], [journal]), "Previously dormant");
        Read(grouped.Replace("\"audit\",\"post\"", "\"post\",\"audit\"")).Check(ordered);
        checks++;
        Reject(() => Read(grouped.Replace("\"journal\"", "\"Journal\"")).Check(ordered), "Outside ceiling");
        Reject(() => Read(grouped.Replace("\"post\"", "\"other\"")).Check(ordered), "Outside ceiling");

        // Public record ports carry exact nominal name, layout and owner.
        const string record = """
            namespace Shop.Api;
            public record Pair { int first; int second; }
            public Pair Make(int a, int b) { return Pair(a,b); }
            """;
        const string make = "Shop.Api.Make";
        static EntryPackage Product(string source) =>
            new GivePackage([new(source, "Record.gv")], recordEntries: [make]).Model;
        var product = Product(record);
        var contract = Review(product, make);
        var linked = EntryEffectContract.Link(EntryPackage.Read(product.Write()), [contract], [])[make];
        Check(new EntryRunner(linked, (_, _) => throw new Exception()).RunChecked([2, 3]) is PublishedRecord
            { Type: "Pair" } value && value.Fields["first"].Equals(2), "Record link lost publication rights");
        Reject(() => EntryEffectContract.Link(Product(record.Replace("first", "third")), [contract], []), "signature");
        Reject(() => EntryEffectContract.Link(Product(record.Replace("Pair", "Row")), [contract], []), "signature");
        string nominal = Encoding.UTF8.GetString(EntryEffects.Infer(product, make).Write());
        Reject(() => Read(nominal.Replace("@unit.Shop.Api", "@unit.Shop.Other")));
        Reject(() => Read(nominal.Replace("@unit.Shop.Api", "")));

        // Validate the entire prior document at admission, even allowances
        // which this particular package will never exercise.
        foreach (string bad in new[]
        {
            "null", "{}", reordered + "{}", reordered.Replace("effects.v1", "effects.v2"),
            reordered.Replace("\"export\":", "\"export\":\"Api.Join\",\"export\":"),
            reordered.Replace("\"possible\":true,", ""), reordered.Replace("\"groups\":null,", ""),
            reordered.Replace("\"resource\":null,", ""), reordered.Replace("\"resource\":null", "\"resource\":\"r\""),
            reordered.Replace("\"possible\":true", "\"possible\":null"), reordered.Replace("pure", "Pure"),
            reordered.Replace("\"uint\"", "null"), reordered.Replace("host.Join", "other.Join"),
            grouped.Replace("\"post\"", "\"audit\""), grouped.Replace("\"post\"", "null"),
            grouped.Replace("\"audit\"", "\"bad.id\""), grouped.Replace("\"journal\"", "null"),
            grouped.Replace("\"effect\":", "\"scope\":\"instance\",\"effect\":"),
            plainText.Replace("Shop.Clean", "Clean"), plainText.Replace("\"int\"", "null"),
            plainText.Replace("\"int\"", "\"view\""), plainText.Replace("[]", "[null]"),
            plainText.Replace("[\"int\"]", "[" + string.Join(',', Enumerable.Repeat("\"int\"", 256)) + ",\"view\"]")
        }) Reject(() => Read(bad));
        Reject(() => EntryEffectContract.Read([0xff]), "Malformed give.effects.v1 contract");
        _ = Read(plainText.PadRight((16 << 20) + 1));
        _ = Read(plainText.Replace("[\"int\"]", "[" + string.Join(',', Enumerable.Repeat("\"int\"", 257)) + "]"));
        Reject(() => EntryEffectContract.Read(new byte[(16 << 20) + 1]), "Malformed");
        const string extra = """
            {"name":"host.Other","inputs":[],"output":"int","effect":"pure","resource":null,"groups":null,"possible":false}
            """;
        var allowance = Read(plainText.Replace("[]", "[" + extra + "]"));
        Check(EntryEffectContract.Link(old.Model, [allowance], [])[clean].Bindings.IsEmpty, "Invented extra binding");
        Reject(() => Read(plainText.Replace("[]", "[" + extra.Replace("int", "view") + "]")));
        Reject(() => Read(plainText.Replace("[]", "[" + extra + "," + extra + "]")), "duplicate");
        Reject(() => Read(plainText.Replace("[]", "[" + string.Join(',', Enumerable.Repeat(extra, 1025)) + "]")), "duplicate");
        _ = Read(plainText.Replace("[]", "[" + string.Join(',', Enumerable.Range(0, 1025)
            .Select(i => extra.Replace("host.Other", $"host.Other{i}"))) + "]"));

        return checks;
    }
}
