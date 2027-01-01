// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Source visibility, module interfaces and executable routes are separate.
internal static class AccessChecks
{
    const string prices = """
        namespace Prices;
        private record Units { int value; }
        internal record Credit { int cents; }
        public record Tag {
            int cents;
            private operation Units Raw(){return Units(self.cents);}
            internal operation Credit Saving(){return Credit(self.Raw().value/10);}
            public operation int Sale(){return self.Raw().value-self.Saving().cents;}
            operation int Original(){return self.cents;}
        }
        """;
    const string functions = """
        namespace Prices;
        private int Price(int n){return Tag(n).Sale();}
        internal int Tax(int n){return n/20;}
        public int Quote(int n){return Price(n)+Tax(n);}
        """;
    const string local = """
        namespace Shop;
        import Prices;
        public int main(int n){return Tag(n).Saving().cents+Tax(n);}
        """;
    const string client = """
        namespace Shop;
        import Prices;
        public int main(int n){return Quote(n)+Tag(n).Original();}
        """;

    static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception("Visibility: " + reason);
    }

    static void Reject(Action test, string message)
    {
        try { test(); }
        catch (InvalidDataException e) when (e.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new Exception("Expected rejection: " + message);
    }

    static SourceText File(string code, string name = "Shop") => new(code, name + ".gv");
    static SyntaxTree Tree(string code) => SyntaxTree.ParseGiveText(File(code));
    static GivePackage Source(string shop = local, string types = prices, string helpers = functions,
        GivePackage? previous = null) => new([File(shop), File(helpers, "Api"), File(types, "Tag")], previous);

    static void Execute(EntryPackage packed, int expected)
    {
        var package = EntryPackage.Read(packed.Write());
        Require(package.Exports.SequenceEqual(["Shop.main"]), "unexpected entry");
        var linked = package.Link(["Shop.main"], [])["Shop.main"];
        var runner = new EntryRunner(linked, (_, _) => throw new Exception("unexpected authority"));
        Require(Equals(runner.Run([100]), expected) && Equals(runner.RunChecked([100]), expected), "package result");
    }

    static void Standalone(GiveBinding bound, int expected)
    {
        var result = bound.Plan();
        var plan = result.Scalar ?? throw new Exception("Expected scalar: " + string.Join(" ", result.Diagnostics));
        Require(Equals(ScalarRunner.RunChecked(plan, 100), expected) && Equals(ScalarRunner.Run(plan, 100), expected),
            "standalone result");
    }

    public static void Run()
    {
        // File order, file names and the position of a namespace-private helper
        // do not change the visible surface or add a route for an internal method.
        var source = Source();
        Require(source.Model.Exports.Order().SequenceEqual(["Prices.Quote", "Shop.main"]), "public roots");
        var one = new GivePackage([File(local), File(functions, "Api"), File(prices, "Tag")], source, entries: ["Shop.main"]);
        Require(one.Rebound.IsEmpty, "selection rebound");
        Execute(one.Model, 15);
        var moved = new GivePackage([File(prices + functions["namespace Prices;".Length..], "One"), File(local)],
            entries: ["Shop.main"]);
        Require(one.Model.Write().SequenceEqual(moved.Model.Write()), "moving a helper changed the plan");
        var visible = one.VisibleFrom("Shop.gv").Select(x => x.Declaration).ToArray();
        Require(visible.OfType<FunctionSyntax>().Select(f => f.Name.Text).Order().SequenceEqual(["Quote", "Tax"]) &&
            visible.OfType<TypeDeclarationSyntax>().Select(t => t.Name.Text).Order().SequenceEqual(["Credit", "Tag"]),
            "package lookup");
        var tag = visible.OfType<TypeDeclarationSyntax>().Single(t => t.Name.Text == "Tag");
        Require(tag.Members.Select(m => m.Name.Text).SequenceEqual(["Saving", "Sale", "Original"]), "private selector");
        Require(one.VisibleFrom("Tag.gv").Any(x => x.Declaration is FunctionSyntax { Name.Text: "Price" }),
            "same namespace private navigation");

        foreach (string route in new[] { "Prices.Price", "Prices.Tax", "Prices.Tag.Raw", "Prices.Tag.Sale" })
            Reject(() => new GivePackage([File(local), File(prices, "Tag"), File(functions, "Api")], entries: [route]),
                "inaccessible application entry");
        Reject(() => Source(helpers: functions.Replace("Tag(n).Sale()", "Tag(n).Raw().value")), "GV4014");
        Reject(() => Source(local.Replace("Tax(n)", "Price(n)")), "MS5106");
        Reject(() => Source(types: prices.Replace("internal operation", "public operation")), "GV4011");
        Reject(() => Source(types: prices.Replace("Credit Saving()", "Units Saving()").Replace("Credit(self.", "Units(self.")
            .Replace("Saving().cents", "Saving().value")), "GV4011");
        Reject(() => Source(types: prices.Replace("internal operation", "private operation"), previous: source), "GV2011");
        Reject(() => Source(helpers: functions.Replace("internal int Tax", "private int Tax"), previous: source), "MS5106");
        Reject(() => Source(types: prices.Replace("internal record", "private record")), "GV4011");

        var bytes = GiveModule.Create("Prices", [File(functions, "Api"), File(prices, "Tag")]).Write();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var module = GiveModule.Read(bytes, hash);
        Require(bytes.SequenceEqual(module.Write()), "module bytes");
        var api = JsonElement.Parse(bytes);
        Require(api.GetProperty("exports").EnumerateArray().Single().GetProperty("name").GetString() == "Quote",
            "module functions");
        Require(api.GetProperty("types").EnumerateArray().Single().GetProperty("members").EnumerateArray()
            .Select(m => m.GetProperty("name").GetString()).SequenceEqual(["Sale", "Original"]), "module members");
        Standalone(GiveModule.Link(Tree(client), [module]), 195);
        var imported = new GivePackage([File(client)], modules: [module]);
        Execute(imported.Model, 195);
        var foreign = imported.VisibleFrom("Shop.gv").ToArray();
        Require(foreign.Length == 2 && foreign.Any(x => x.Declaration is TypeDeclarationSyntax { Members.Length: 2 }),
            "sealed module navigation");
        Reject(() => new GivePackage([File(local)], modules: [module]), "GV2011");
        Reject(() => new GivePackage([File(client), File("namespace Prices; public int Bad(int n){return Tax(n);}", "Bad")],
            modules: [module]), "sealed namespace");
        Reject(() => new GivePackage([File(client)], modules: [module], entries: ["Prices.Quote"]), "inaccessible");
        Require(GiveModule.Link(Tree(local), [module]).Diagnostics.Any(d => d.Code == "GV4014"), "linked internal");
        Require(GiveModule.Link(Tree(client.Replace("Original()", "Raw().value")), [module])
            .Diagnostics.Any(d => d.Code == "GV4014"), "linked private");
        Require(GiveModule.Link(Tree(client.Replace("Quote(n)", "Tax(n)")), [module])
            .Diagnostics.Any(d => d.Code == "MS5106"), "hidden top-level");
        Reject(() => GiveModule.Create("Prices", [File(prices.Replace("internal operation", "public operation"), "Tag")]),
            "GV4011");

        const string classes = """
            namespace Shop;
            static class Amount {
                private int Offset(int n){return n+1;}
                public int Twice(int n){
                    var result=n;
                    for(var i=0;i<2;i++){result=Amount.Offset(result);}
                    return result;
                }
            }
            public int main(int n){return Amount.Twice(n);}
            """;
        Standalone(DataCompiler.BindGive(Tree(classes)), 102);
        Execute(new GivePackage([File(classes)]).Model, 102);
        Require(DataCompiler.BindGive(Tree(classes.Replace("Amount.Twice(n)", "Amount.Offset(n)")))
            .Diagnostics.Any(d => d.Code == "GV4014"), "static helper");
        foreach (string word in new[] { "public", "private", "internal" })
            Require(Tree(prices.Replace("int cents;", word + " int cents;")).Diagnostics.Any(d => d.Code == "GV4013"),
                "field modifier " + word);
        const string old = """
            namespace Shop;
            record internal { int value; }
            record Wrapper { internal item; }
            internal Make(int n){return internal(n);}
            public int main(int n){return Wrapper(Make(n)).item.value;}
            """;
        Standalone(DataCompiler.BindGive(Tree(old)), 100);
        Execute(new GivePackage([File(old)]).Model, 100);
        Console.WriteLine("PASS private operations, internal imports, signature visibility, sealed pins, roots and member scope");
    }
}
