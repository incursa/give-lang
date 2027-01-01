// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ArrayLinkIsolationChecks
{
    private const string Root = "Client.main";
    private const string Row = "private record Row{int hidden;int key;}";
    private const string Count = "var rows=Append(Row[](),Row(10/n,7));return Count(rows);";
    private const string Source = "namespace Lib;" + Row + "public int Inspect(int n){" + Count + "}";
    private const string Archived = "d8873d63442d69e640def5205dae275eab85b74c490fca0a47ca8f6cdb86ee32";

    public static void Run()
    {
        var current = Library("Lib", Source);
        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(current.Write())
            .Replace("give.module.v21", "give.module.v14", StringComparison.Ordinal));
        var old = GiveModule.Read(bytes, Archived);
        var client = Client("return Inspect(n);");
        Compare(client, [old], [ScalarFailure.DivisionByZero, 1], "give.scalar.v17");
        Compare(client, [current], [1, 1], "give.scalar.v19");

        // Three independent Row layouts. At zero only the fresh lengths are
        // needed. At one the archived count must read its first column.
        var now = Library("Now", Source.Replace("namespace Lib", "namespace Now").Replace("Inspect", "Observe"));
        var mixed = Client("""
            var rows=Append(Row[](),Row(10/n,11));
            if(n==0){return Count(rows)+Observe(n);}
            return Count(rows)+Observe(n)+Inspect(n-1);
            """, Row, "import Lib;import Now;");
        foreach (var order in new[] { new[] { old, now }, new[] { now, old } })
            Compare(mixed, [.. order], [2, ScalarFailure.DivisionByZero, 3]);

        // A fresh wrapper keeps the exact archived dependency it imported.
        var via = new SourceText("namespace Via;import Lib;" + Row +
            "public int Read(int n){if(n==1){return Inspect(n-1);}" + Count + "}", "Via.gv");
        byte[] wrapper = GiveModule.CreateWithImports("Via", [via], [old], new()).Write();
        var modules = GiveModule.ReadMany([(wrapper, Convert.ToHexStringLower(SHA256.HashData(wrapper))),
            (bytes, Archived)], new());
        var indirect = Client("return Read(n);", "", "import Via;");
        Compare(indirect, modules, [1, ScalarFailure.DivisionByZero, 1]);
        RejectSubstitution(indirect, modules[0], current);

        // A sibling owns its exported Append and contextual byte/string names.
        // None can change the array operations bound inside the other library.
        var names = Library("Names", """
            namespace Names;
            public record byte{int v;}
            public record string{int v;}
            public int Append(int x){return x+3;}
            """);
        var cells = Library("Cells", """
            namespace Cells;
            public int Size(int n){
                var a=Append(byte[](),(byte)n);
                var b=Append(string[](),"ab");
                return (int)a[0]+Length(b[0]);
            }
            """);
        Compare(Client("return Append(n)+Size(n)+byte(n).v+string(n).v;", "", "import Cells;import Names;"),
            [cells, names], [5, 9, 13]);

        // A nested constructor belongs to its own path. Reusing the selected
        // row owes its validator and its index, even when no payload is read.
        var nested = Library("Lib", """
            namespace Lib;
            private record Inner{int unused;int key;requires Valid;}
            private bool Valid(int unused,int key){return key>0;}
            private record Pair{int prefix;Inner left;Inner right;}
            public int Inspect(int n){
                var p=Pair(1/0,Inner(1/0,n),Inner(1/0,1-n));
                var pairs=Append(Pair[](),p);
                var selected=pairs[n/2];
                return Count(Append(Inner[](),selected.right));
            }
            """);
        Compare(client, [nested], [1, ScalarFailure.Contract, ScalarFailure.Bounds]);

        // In a scalar link, interning Row[] in a library cannot authorize a client
        // to build an array of the imported type, even in an unused binding.
        var visible = Library("Lib", Source.Replace("private record", "public record"));
        Reject(visible, Client("var a=Row[]();return Inspect(n);"), "GV2084");
        Reject(visible, Client("return Count(Box[]());", "private record Box{Row r;}"), "GV2087");
        Reject(current, new("namespace Client;import Lib;private record Bag{int[] xs;}" +
            "public int main(Bag b){return Count(b.xs);}", "Client.gv"), "GV4011");
        ClosedStorage();
        Composition();
        Console.WriteLine("PASS scalar array links, archived demand, lexical ownership, composition and nested validation");
    }

    private static void ClosedStorage()
    {
        var store = Library("Lib", """
            namespace Lib;
            private record Row{int hidden;int key;}
            private record Cart<T>{T[] items;}
            private Cart<T> Add<T>(Cart<T> xs,T item){return Cart<T>(Append(xs.items,item));}
            private Cart<T> Empty<T>(){return Cart<T>(T[]());}
            public int Inspect(int n){
                Cart< Row > basket=Add<Row>(Empty<Row>(),Row(1/0,n));
                return basket.items[^1].key;
            }
            """);
        const string scope = """
            private record T{int count;}
            private record Row{int other;}
            private record GivePrivate1{int key;}
            private record Array_int{int item;}
            private int xs(int x){return x*5;}
            private int Append(int x){return x+3;}
            """;
        Compare(Client("return xs(Inspect(n))+Append(n)+Array_int(1).item;", scope),
            [store], [4, 10, 16]);
        var carts = Library("Lib", """
            namespace Lib;
            private record Cart<T>{T[] xs;}
            private Cart<T> Single<T>(T item){return Cart<T>(Append(T[](),item));}
            public int Inspect(int n){
                Cart< string > a=Cart< string >(Append(string[](),"ok"));
                var b=Cart<byte>(Append(byte[](),(byte)n));
                var c=Single<char>('A');
                return Length(a.xs[0])+(int)b.xs[0]+(int)c.xs[0];
            }
            """);
        Compare(Client("return Inspect(n);", "private record string{int x;}" +
            "private record byte{int x;}private record char{int x;}"), [carts], [67, 68, 69]);

        // Source names retain their ordinary meaning. Guessing a generated
        // layout cannot turn it into a source-visible record.
        var ints = Library("Lib", "namespace Lib;public int Inspect(int n){return Count(Append(int[](),n));}");
        Reject(ints, Client("var r=Array_int(n);return Inspect(n);"), "MS5106");
        Reject(store, Client("var r=GivePrivate1(n,n);return Inspect(n);"), "MS5106");
    }

    private static void Composition()
    {
        const string source = """
            namespace Lib;
            public record Ticket{int code;}
            private record Row{int key;}
            public int Inspect(int n){var a=Append(Row[](),Row(n+2));return a[0].key;}
            """;
        var lib = Library("Lib", source);
        ScalarPart Part(GiveModule module, string name, string client)
        {
            var tree = SyntaxTree.ParseGiveText(new SourceText("namespace Client;import Lib;" + client, "Client.gv"));
            var result = module.Link(tree).Plan();
            return module.DescribePart(name, result.Scalar ?? throw new Exception(string.Join(" ", result.Diagnostics)));
        }
        var make = Part(lib, "Desk.Make", "public Ticket main(int n){return Ticket(Inspect(n));}");
        const string use = "public int main(Ticket t){return Inspect(t.code);}";
        var read = Part(lib, "Desk.Read", use);
        var local = Part(lib, "Desk.Local", "private record Row{int key;}public Row main(int n){return Row(Inspect(n));}");
        var digest = Convert.ToHexStringLower(SHA256.HashData(lib.Write()));
        if (make.OutputModule != digest || read.InputModule != digest || local.OutputModule != null)
            throw new Exception("Wrong module origin at scalar boundary");
        ScalarComposition Compose(ScalarPart last) => ScalarComposition.Create([make, last],
            [new("Desk.Run", [make.Name, last.Name])]);
        var model = ScalarComposition.Read(Encoding.UTF8.GetBytes(Compose(read).Write()));
        if (!CompositionRunner.RunChecked(model, "Desk.Run", 7).Equals(11) ||
            !CompositionRunner.Run(model, "Desk.Run", 7).Equals(11))
            throw new Exception("Wrong private-array composition");
        var other = Library("Lib", source.Replace("n+2", "n+3", StringComparison.Ordinal));
        try { _ = Compose(Part(other, "Desk.Read", use)); }
        catch (InvalidDataException e) when (e.Message.Contains("module identity", StringComparison.Ordinal)) { return; }
        throw new Exception("Accepted a substituted record origin");
    }

    private static SourceText Client(string body, string declarations = "", string imports = "import Lib;") =>
        new("namespace Client;" + imports + declarations + "public int main(int n){" + body + "}", "Client.gv");

    private static GiveModule Library(string name, string source)
    {
        byte[] bytes = GiveModule.Create(name, [new SourceText(source, name + ".gv")]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static void RejectSubstitution(SourceText client, GiveModule wrapper, GiveModule current)
    {
        try { GiveModule.Link(SyntaxTree.ParseGiveText(client), [wrapper, current]); }
        catch (InvalidDataException e) when (e.Message.Contains(Archived, StringComparison.Ordinal)) { return; }
        throw new Exception("Accepted a different dependency with the same source");
    }

    private static void Reject(GiveModule module, SourceText client, string code)
    {
        var plan = module.Link(SyntaxTree.ParseGiveText(client)).Plan();
        if (plan.Scalar != null || !plan.Diagnostics.Any(d => d.Code == code))
            throw new Exception($"Expected {code} for {client.Text}");
    }

    private static void Compare(SourceText client, ImmutableArray<GiveModule> modules,
        object[] expected, string? version = null)
    {
        var binding = GiveModule.Link(SyntaxTree.ParseGiveText(client), modules).Plan();
        var plan = binding.Scalar ?? throw new Exception(string.Join(" ", binding.Diagnostics));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        if (version != null && scalar.Version != version) throw new Exception("Unexpected " + scalar.Version);
        var model = new GivePackage([client], modules: modules, entries: [Root]).Model;
        var app = EntryPackage.Read(model.Write());
        var runner = new EntryRunner(app.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"));
        foreach (var (n, answer) in expected.Index())
        {
            Check(() => ScalarRunner.RunChecked(scalar, n));
            Check(() => ScalarRunner.Run(scalar, n));
            Check(() => runner.RunChecked([n]));
            Check(() => runner.Run([n]));

            void Check(Func<object> run)
            {
                object value;
                try { value = run(); }
                catch (Exception e) when (answer is ScalarFailure failure && ScalarRunner.Classify(e) == failure) { return; }
                if (!answer.Equals(value)) throw new Exception($"{client.Text} at {n} expected {answer}, got {value}");
            }
        }
    }
}
