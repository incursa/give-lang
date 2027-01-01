// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PeerArrayChecks
{
    private const string Make = "private int[] Make(){return Append(int[](),7);}";
    private const string Numbers = "private const int[] C=Append(int[](),7);";
    private const string Row = "private record Row{int value;}";
    private const string Rows = Row + "private Row[] Make(){return Append(Row[](),Row(7));}";
    private const string First = "private T First<T>(T[] xs){return xs[0];}";
    private const string Box = "private record Box<T>{T item;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            ++checks;
        }
        void Reject(Action action, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Unexpected acceptance " + code);
        }
        static SourceText Help(string source) => new("namespace Kit;" + source, "Help.gv");
        static SourceText Use(string expression, string extra = "") =>
            new("namespace Kit;" + extra + "public int Read(){return " + expression + ";}", "Use.gv");
        static SourceText Client(string expression) => new("namespace App;import Kit;public int main(){return " +
            expression + ";}", "App.gv");
        static string Hash(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
        static GiveModule Reload(byte[] wire) => GiveModule.Read(wire, Hash(wire));
        void Retained(GivePackage package, int expected)
        {
            var bytes = package.Model.Write();
            var model = EntryPackage.Read(bytes);
            Check(model.Write().SequenceEqual(bytes), "Retained replay changed.");
            var entry = model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host call."));
            Check(runner.Run([]).Equals(expected) && runner.RunChecked([]).Equals(expected), "Retained value.");
        }
        void Scalar(GiveBinding binding, int expected)
        {
            var result = binding.Plan();
            var program = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(program.Write()));
            Check(plan.Write() == program.Write(), "Scalar replay changed.");
            Check(ScalarRunner.Run(plan).Equals(expected) && ScalarRunner.RunChecked(plan).Equals(expected),
                "Scalar value.");
        }

        var app = Client("Read()");
        var tree = SyntaxTree.ParseGiveText(app);
        GiveModule Compare(string body, string result, int expected = 7, string extra = "")
        {
            var owner = Help(body);
            var peer = Use(result, extra);
            var direct = new GivePackage([owner, peer, app], entries: ["App.main"]);
            var reverse = new GivePackage([app, peer, owner], direct, entries: ["App.main"]);
            Check(direct.Model.Write().SequenceEqual(reverse.Model.Write()), "Order changed source binding.");
            Retained(reverse, expected);
            var wire = GiveModule.Create("Kit", [owner, peer]).Write();
            Check(wire.SequenceEqual(GiveModule.Create("Kit", [peer, owner]).Write()), "Order changed pin.");
            var module = Reload(wire);
            using var doc = JsonDocument.Parse(wire);
            var exports = doc.RootElement.GetProperty("exports").EnumerateArray().ToArray();
            Check(doc.RootElement.GetProperty("types").GetArrayLength() == 0 && exports.Length == 1 &&
                exports[0].GetProperty("name").GetString() == "Read" &&
                exports[0].GetProperty("result").GetString() == "int", "Private storage reached the surface.");
            var package = new GivePackage([app], modules: [module]);
            Check(package.Model.Write().SequenceEqual(direct.Model.Write()), "Pin changed compiled entries.");
            Check(package.VisibleFrom(app.Path).Single().Declaration is FunctionSyntax { Name.Text: "Read" },
                "Private storage reached lookup.");
            Retained(package, expected);
            Scalar(module.Link(tree), expected);
            return module;
        }
        var numbers = Compare(Make, "Make()[0]");
        Compare("private int Get(int[] a){return a[0];}", "Get(Append(int[](),7))");
        Compare(Numbers, "C[0]");
        Compare(Make, "First<int>(Make())", extra: First);
        Compare(First, "First(C)", extra: Numbers);
        Compare("private T[] Keep<T>(T[] a){return a;}", "Keep<int>(C)[0]", extra: Numbers);
        Compare("private T[] Keep<T>(T[] a){return a;}", "Keep(C)[0]", extra: Numbers);
        var rows = Compare(Rows, "Make()[0].value");
        Compare(Row + "private int Get(Row[] a){return a[0].value;}", "Get(Append(Row[](),Row(7)))");
        Compare(Row + "private const Row[] Saved=Append(Row[](),Row(7));", "Saved[0].value");
        Compare("private record Leaf{int value;}private record Row{Leaf leaf;}" +
            "private Row[] Make(){return Append(Row[](),Row(Leaf(7)));}", "Make()[0].leaf.value");
        Compare("private record byte{int v;}private byte[] Make(){return Append(byte[](),byte(7));}", "Make()[0].v");
        Compare("private record Box<T>{T[] items;}private int[] Expose(){return Box<int>(Append(int[](),7)).items;}",
            "Expose()[0]");

        // A read can skip an independent column. Publishing an array constant must check all of them.
        const string pair = "private record Pair{int value;int other;}";
        Compare(pair + "private Pair[] Make(){return Append(Pair[](),Pair(7,1/0));}", "Make()[0].value");

        // Closing a private product in the owner can create an array of Box<int> even
        // though peers cannot spell that type. Keep both the row and its container local.
        const string nested = Box + "private record Batch<E>{E[] rows;}" +
            "private E[] Single<E>(E x){return Append(E[](),x);}" +
            "private Batch<Box<int>> Pack(){return Batch<Box<int>>(Single<Box<int>>(Box<int>(7)));}";
        Compare(nested + "private int Get(){return Pack().rows[0].item;}", "Get()");
        void Deny(string body, string expression, string code, string extra = "")
        {
            var origin = Help(body);
            var caller = Use(expression, extra);
            Reject(() => new GivePackage([app, origin, caller]), code);
            Reject(() => GiveModule.Create("Kit", [caller, origin]), code);
        }
        Deny(pair + "private const Pair[] Saved=Append(Pair[](),Pair(7,1/0));", "Saved[0].value", "GV2015");
        Deny(Row + "private int Get(Row[] xs){return xs[0].value;}", "Get(Append(Other[](),Other(7)))",
            "MS3058", "private record Other{int value;}");
        Deny(nested, "Pack().rows[0].item", "GV2084");
        Deny(nested, "if(false){Pack().rows[0].item}else{7}", "GV2084");
        Deny(nested, "7", "GV2084", "private int Dormant(){var ignored=Pack();return 1;}");
        Deny(Box + "private Box<int> Mix(int[] a){return Box<int>(a[0]);}", "Mix(Append(int[](),7)).item", "GV2084");
        Deny("private record Box<T>{T[] items;}private const Box<int> K=Box<int>(int[]());",
            "Count(K.items)", "GV2084");
        Deny(Make, "7", "MS5100", "private int Bad(){var raw=Make().c0;return 1;}");
        Deny(Rows, "Make().length", "MS5100");
        foreach (string access in new[] { "public", "internal" })
        {
            Deny(access + " int[] Bad(){return int[]();}", "7", "GV4011");
            Deny(access + " int Bad(int[] a){return Count(a);}", "7", "GV4011");
            Deny(access + " const int[] Bad=int[]();", "7", "GV4011");
        }
        Deny("internal record Bag{int[] items;}", "7", "GV4011");
        var bag = Help("public record Bag{int[] items;}");
        var reader = Use("Bag(Append(int[](),7)).items[0]");
        var bagModule = Reload(GiveModule.Create("Kit", [reader, bag]).Write());
        Retained(new GivePackage([app, bag, reader], entries: ["App.main"]), 7);
        Retained(new GivePackage([app], modules: [bagModule], entries: ["App.main"]), 7);
        Reject(() => GiveModule.Link(tree, [bagModule]), "GV2130");

        // Reusing the same identifiers across three physical owners cannot transfer access.
        var foreign = Client("Make()[0]");
        Reject(() => new GivePackage([foreign], modules: [numbers]), "MS5106");
        Check(numbers.Link(SyntaxTree.ParseGiveText(foreign)).Diagnostics.Any(d => d.Code == "MS5106"),
            "Consumer called a private array producer.");
        var other = GiveModule.Create("Other", [new SourceText("namespace Other;private record Row{int y;}" +
            "private Row[] Make(){return Append(Row[](),Row(5));}public int Get(){return Make()[0].y;}", "Other.gv")]);
        var client = new SourceText("namespace App;import Kit;import Other;private record Row{int z;}" +
            "private Row[] Make(){return Append(Row[](),Row(11));}" +
            "public int main(){return Read()+Get()+Make()[0].z;}", "App.gv");
        Retained(new GivePackage([client], modules: [other, rows]), 23);
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), [rows, other]), 23);
        var catalog = GiveModule.Create("Catalog", [new SourceText("namespace Catalog;public record Cell{int x;}", "Cell.gv")]);
        var borrower = Use("Count(Bad())", "import Catalog;private Cell[] Bad(){return Cell[]();}");
        Retained(new GivePackage([borrower, app], modules: [catalog], entries: ["App.main"]), 0);
        var holder = GiveModule.CreateWithImports("Kit", [borrower], [catalog], new());
        Retained(new GivePackage([app], modules: [holder, catalog], entries: ["App.main"]), 0);
        Reject(() => GiveModule.Link(tree, [holder, catalog]), "GV2130");

        // Check old same-file v14 calls against digests captured before the namespace correction.
        void Historical(string body, string digest)
        {
            var wire = GiveModule.Create("Kit", [Help(body), Use("ReadC()")]).Write();
            var pin = Reload(wire);
            Check(Hash(wire) == digest && pin.Write().SequenceEqual(wire), "Historical pin changed.");
            Scalar(pin.Link(tree), 7);
        }
        Historical(Numbers + "private int ReadC(){return C[0];}",
            "0224003844ce6d3d341c2b8374ee92cdbc8f70632abac7d17f3b74885b3893aa");
        Historical("private int[] O(){return Append(int[](),7);}private int ReadC(){return O()[0];}",
            "ef17f65ae1c336094c837808cb0ff53cc6e2c2843c8c96ec92016d136da37ef7");
        var explicitPin = Compare(Numbers, "First<int>(C)", extra: First);
        var inferredPin = Compare(Numbers, "First(C)", extra: First);
        byte[] Retag(byte[] bytes, string current, string stale)
        {
            using var doc = JsonDocument.Parse(bytes);
            Check(doc.RootElement.GetProperty("schema").GetString() == current, "Wrong array marker.");
            return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes)
                .Replace(current, stale, StringComparison.Ordinal));
        }
        foreach (var pin in new[] { numbers, explicitPin })
            Reject(() => Reload(Retag(pin.Write(), "give.module.v14", "give.module.v31")), "GV2127");
        Reject(() => Reload(Retag(inferredPin.Write(), "give.module.v31", "give.module.v14")), "GV2127");
        Reject(() => GiveModule.Read(inferredPin.Write(), Hash(explicitPin.Write())));

        // A directly imported operation changes the module family. The private array stays in Kit.
        var source = new SourceText("namespace Base;public int Seed(){return 7;}", "Base.gv");
        var basis = GiveModule.Create("Base", [source]);
        var dependency = basis.Write();
        var producer = Help("import Base;private const int[] C=Append(int[](),Seed());");
        foreach (bool infer in new[] { false, true })
        {
            var caller = Use(infer ? "First(C)" : "First<int>(C)", First);
            var wire = GiveModule.CreateWithImports("Kit", [caller, producer], [basis], new()).Write();
            var pins = GiveModule.ReadMany([(wire, Hash(wire)), (dependency, Hash(dependency))], new());
            var expected = infer ? "give.module.v32" : "give.module.v22";
            var stale = infer ? "give.module.v22" : "give.module.v32";
            var altered = Retag(wire, expected, stale);
            Reject(() => GiveModule.ReadMany([(altered, Hash(altered)), (dependency, Hash(dependency))], new()), "GV2127");
            Retained(new GivePackage([app], modules: pins), 7);
            Scalar(GiveModule.Link(tree, pins), 7);
        }
        Console.WriteLine($"Peer arrays passed {checks} checks.");
    }
}
