// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericProjectionChecks
{
    public static void Run()
    {
        const string series = "record Series<E>{E[] values;E[] other;E single;}";
        const string last = "T Last<T>(Series<T> xs,T seed){T result=seed;foreach(T item in xs.values){result=item;}return result;}";
        const string first = "T First<T>(Series<T> xs,T seed){foreach(var item in xs.values){return item;}return seed;}";
        const string twice = "T[] Twice<T>(Series<T> xs){T[] a=xs.values;T[] result=a;foreach(T item in a){result=Append(result,item);}return result;}";
        const string two = "Series<int>(Append(Append(int[](),n),n+3),Append(int[](),20),1)";
        const string empty = "Series<int>(int[](),Append(int[](),20),1)";
        const string rows = "Series<Row>(Append(Append(Row[](),Row(n,1)),Row(n+3,2)),Row[](),Row(0,0))";
        const string shadow = """
            private record T{int unrelated;}
            private record E{int unrelated;}
            private int xs(int x){return x;}
            private int item(int x){return x;}
            private int values(int x){return x;}
            private int result(int x){return x;}
            private int a(int x){return x;}
            """;
        int checks = 0;
        void Check(bool pass, string message)
        {
            if (!pass) throw new Exception(message);
            checks++;
        }
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText Library(string helper, string? projection = null) =>
            new("namespace Lists;public " + series + (projection == null ? "" : "public " + projection) +
                "public " + helper, "Lists.gv");
        static SourceText App(string helper, string body, string? projection = null) =>
            new("namespace App;private " + series + (projection == null ? "" : "private " + projection) +
                "private " + helper + body, "App.gv");
        static SourceText Client(string body) => new("namespace App;import Lists;" + shadow + body, "Client.gv");

        void Test(string helper, string expression, int expected, int visits, string locals = "", string? projection = null)
        {
            string main = locals + $"public int main(int n){{return {expression};}}";
            var local = App(helper, main, projection);
            var lib = Library(helper, projection);
            var app = Client(main);
            var bytes = GiveModule.Create("Lists", [lib]).Write();
            var pin = GiveModule.Read(bytes, Pin(bytes));
            Check(pin.Write().SequenceEqual(bytes), "Changed template pin.");
            Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)));
            Scalar(pin.Link(SyntaxTree.ParseGiveText(app)));
            Package(new GivePackage([app, lib]));
            Package(new GivePackage([app], modules: [pin]));

            void Scalar(GiveBinding binding)
            {
                var analysis = binding.Plan();
                var scalar = analysis.Scalar ?? throw new Exception(helper + "\n" + string.Join("\n", analysis.Diagnostics));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
                Probe(o => ScalarRunner.RunChecked(plan, 9, default, o));
                Probe(o => ScalarRunner.Run(plan, 9, default, o));
            }
            void Package(GivePackage package)
            {
                var model = EntryPackage.Read(package.Model.Write());
                var entry = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
                Probe(o => entry.RunChecked([9], default, o));
                Probe(o => entry.Run([9], default, o));
            }
            void Probe(Func<IterationOptions, object> run)
            {
                int seen = 0;
                var result = run(new(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; }));
                Check(result.Equals(expected) && visits == seen, $"{expression} returned {result} after {seen} visits.");
                if (visits == 0) return;
                try { run(new(visits - 1)); throw new Exception("Missing iteration limit."); }
                catch (IterationLimitException e) when (e.Limit == visits - 1) { checks++; }
            }
        }

        const string row = "private record Row{int x;int y;}";
        Test(last, $"Last<int>({two},-1)", 12, 2);
        Test(last, $"Last<int>({empty},-1)", -1, 0);
        Test(first, $"First<int>({empty},-1)", -1, 0);
        Test(first.Replace("return seed", "return xs.values[99]"), $"First<int>({two},-1)", 9, 1);
        Test(last, $"Last<Row>({rows},Row(0,0)).y+Last<int>({two},0)", 14, 4, row);
        Test(twice, $"Twice<Row>({rows})[3].x", 12, 2, row);
        foreach (string declaration in new[] { "var", "T[]" })
        {
            string alias = $"{declaration} a=xs.values;";
            Test(first.Replace("foreach", alias + "foreach").Replace("in xs.values", "in a"),
                $"First<Row>({rows},Row(0,0)).x", 9, 1, row);
            Test(last.Replace("foreach", alias + "foreach").Replace("in xs.values", "in a"),
                $"Last<int>({two},-1)", 12, 2);
            Test(last.Replace("T result", alias + "T result").Replace("in xs.values", "in a"),
                $"Last<int>({two},-1)", 12, 2);
        }
        Test(first.Replace("foreach", "T[] values=xs.values;foreach").Replace("in xs.values", "in values"),
            $"First<int>({two},0)", 9, 1);
        const string items = "U[] Items<U>(Series<U> xs){return xs.values;}";
        Test(last.Replace("xs.values", "Items<T>(xs)"), $"Last<int>({two},0)", 12, 2, projection: items);
        Test(first.Replace("xs.values", "Items<T>(xs)"), $"First<int>({empty},-1)", -1, 0, projection: items);
        Test(twice.Replace("xs.values", "Items<T>(xs)"), $"Twice<Row>({rows})[3].y", 2, 2, row, items);
        // Two visits to copy the source and one to read its first item.
        // Re-evaluating the source for Count or indexing would exceed the quota.
        const string copy = "U[] Copy<U>(U[] xs){var r=U[]();foreach(U x in xs){r=Append(r,x);}return r;}";
        const string use = "T Head<T>(T[] xs,T seed){foreach(var item in Copy<T>(xs)){return item;}return seed;}";
        const string call = "Head<int>(Append(Append(int[](),n),n+3),0)";
        Test(use, call, 9, 3, projection: copy);
        Test(use.Replace("foreach", "var a=Copy<T>(xs);foreach").Replace("in Copy<T>(xs)", "in a"),
            call, 9, 3, projection: copy);

        // Even a helper with no closed calls must prove the exact field,
        // source identity and types in its own scope.
        void Reject(Action action, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Missing rejection " + code);
        }
        void Invalid(string helper, string token, string? projection = null, string code = "GV2082")
        {
            var file = App(helper, "public int main(int n){return n;}", projection);
            var tree = SyntaxTree.ParseGiveText(file);
            Check(tree.Diagnostics.IsEmpty, "Invalid syntax in " + helper);
            var issues = DataCompiler.BindGive(tree).Diagnostics;
            Check(issues.Any(d => d.Code == code && file.Text.Substring(d.Span.Start, d.Span.Length) == token),
                $"Expected {code} at {token} in {helper}, got {string.Join(", ", issues)}");
            Reject(() => new GivePackage([file]), code);
            Reject(() => GiveModule.Create("Lists", [Library(helper, projection)]), code);
        }
        Invalid(use.Replace("Copy<T>(xs)", "Copy<int>(xs)"), "Copy<int>(xs)", copy);
        Invalid(use.Replace("Copy<T>(xs)", "Copy<T>(seed)"), "seed", copy);
        // Every producer executes once. A nested copy makes two walks
        // of length two, then Head makes one visit.
        foreach (string nested in new[] { "Copy<T>(Copy<T>(xs))", "((Copy<T>((Copy<T>((xs))))))" })
            Test(use.Replace("Copy<T>(xs)", nested), call, 9, 5, projection: copy);
        Test(use.Replace("Copy<T>(xs)", "Copy<T>(Append(xs,seed))"), call, 9, 4, projection: copy);
        Test(last.Replace("xs.values", "Copy<T>(xs.values)"), $"Last<int>({two},0)", 12, 4, projection: copy);
        Test(last.Replace("xs.values", "((Copy<T>(((xs).values))))"),
            $"Last<Row>({rows},Row(0,0)).x", 12, 4, row, copy);
        Invalid(use.Replace("Copy<T>(xs)", "Copy<T>((Copy<T>((seed))))"), "(seed)", copy);
        Invalid(use.Replace("Copy<T>(xs)", "Copy<T>(xs,xs)"), "Copy", copy);
        Invalid(use, "Copy<T>(xs)", "U Copy<U>(U[] xs){return xs[0];}");
        Invalid(last.Replace("xs.values", "Items<T>(xs)"), "Items<T>(xs)",
            "U Items<U>(Series<U> xs){return xs.single;}");
        Invalid("T[] Cycle<T>(T[] xs){var r=T[]();foreach(T x in Cycle<T>(xs)){r=Append(r,x);}return r;}",
            "Cycle", code: "GV2083");
        Invalid(last.Replace("xs.values", "xs.single"), "xs.single");
        Invalid(last.Replace("xs.values", "xs.missing"), "missing");
        Invalid(first.Replace("xs.values", "seed.values"), "values");
        Invalid(last.Replace("T item", "int item"), "int");
        Invalid(last.Replace("T item", "T xs"), "xs");
        Invalid(last.Replace("result=item", "xs=item"), "xs");
        Invalid(last.Replace("result=item", "item=seed"), "item");
        Test(last.Replace("xs.values", "Append(xs.values,seed)"), $"Last<int>({two},42)", 42, 3);
        Invalid(last.Replace("T result=seed", "var result=xs").Replace("xs.values", "result.values"), "result.values");
        Invalid(first.Replace("xs.values", "xs.values[0]"), "xs.values[0]");
        Invalid(first.Replace("return seed", "return item"), "item");
        Invalid(twice.Replace("a=xs.values", "a=xs.single"), "T[]");
        Invalid(twice.Replace("T[] a=xs.values", "var a=xs.single").Replace("result=a;", "result=xs.values;"), "a");
        Invalid(twice.Replace("a=xs.values", "a=other.values"), "other.values");
        Invalid(twice.Replace("T[] a", "T a"), "T");
        Invalid(twice.Replace("T[] a", "int[] a"), "int[]");
        Test(twice.Replace("in a", "in xs.other"), $"Twice<int>({two})[2]", 20, 1);
        Invalid(twice.Replace("in a", "in result"), "result");
        Invalid(twice.Replace("result=Append", "a=Append"), "a");
        Invalid(twice.Replace("result=Append", "xs=Append"), "xs");
        Invalid(twice.Replace("T item", "T a"), "a");
        Test(twice.Replace("T[] a=xs.values", "T[] a=Append(xs.values,xs.single)"),
            $"Twice<int>({two})[5]", 1, 3);
        Invalid(twice.Replace("in a", "in Copy<T>((result))"), "Copy<T>((result))", copy);
        // The owner may iterate a private backing array. A caller may no longer
        // use an earlier public constructor after the field becomes private.
        var hidden = GiveModule.Create("Lists", [new SourceText(
            Library(last).Text.Replace("E[] values", "private E[] values"), "Private.gv")]).Write();
        var sealedLists = GiveModule.Read(hidden, Pin(hidden));
        Check(sealedLists.Write().SequenceEqual(hidden), "Private projection surface changed.");

        // A pin change that only selects another array field is observable.
        var before = GiveModule.Create("Lists", [Library(last)]).Write();
        var after = GiveModule.Create("Lists", [Library(last.Replace("xs.values", "xs.other"))]).Write();
        Reject(() => GiveModule.Read(after, Pin(before)));
        var client = Client($"public int main(int n){{return Last<int>({two},0);}}");
        var original = GiveModule.Read(before, Pin(before));
        var revised = GiveModule.Read(after, Pin(after));
        var snapshot = new GivePackage([client], modules: [original]).SourceTree(client.Path)!;
        Check(sealedLists.Link(snapshot).Diagnostics.Any(d => d.Code == "GV2090"),
            "A private backing array still allowed the old constructor.");
        Reject(() => new GivePackage([client], modules: [sealedLists]), "GV2090");
        foreach (var (module, expected) in new[] { (original, 12), (revised, 20), (original, 12) })
            Check(ScalarRunner.RunChecked(module.Link(snapshot).Plan().Scalar!, 9) is int n && n == expected,
                "Stale field selection on a pinned template.");

        // The public wrapper is the only import. Its hidden template's
        // formal and field names must not bind to client declarations.
        var wrapper = GiveModule.CreateWithImports("Wrap", [new SourceText(
            $"namespace Wrap;import Lists;public int Choose(int n){{return Last<int>({two},0);}}", "Wrap.gv")],
            [original], new());
        var wire = wrapper.Write();
        var pins = GiveModule.ReadMany([(wire, Pin(wire)), (before, Pin(before))], new());
        var consumer = SyntaxTree.ParseGiveText(new SourceText("namespace Use;import Wrap;" + shadow +
            "private int Last(int n){return n;}public int main(int n){return Last(Choose(n));}", "Use.gv"));
        Check(ScalarRunner.Run(GiveModule.Link(consumer, pins).Plan().Scalar!, 9) is 12, "Hidden projection captured.");
        Reject(() => GiveModule.ReadMany([(wire, Pin(wire)), (after, Pin(after))], new()));
        // A projected initializer does not change the grammar of an
        // existing foreach that still walks a bare array parameter alias.
        const string oldBody = "private record Series<E>{E[] values;}" +
            "private T[] Build<T>(Series<T> xs,T[] items){T[] a=items;T[] state=xs.values;foreach(T x in a){state=Append(state,x);}return state;}";
        var old = GiveModule.Create("Idle", [new SourceText("namespace Idle;" + oldBody +
            "public int Keep(int n){return n;}", "Idle.gv")]).Write();
        var basis = GiveModule.Create("Base", [new SourceText("namespace Base;public int Next(int n){return n+1;}", "Base.gv")]);
        var via = GiveModule.CreateWithImports("Via", [new SourceText("namespace Via;import Base;" + oldBody +
            "public int Keep(int n){return Next(n);}", "Via.gv")], [basis], new()).Write();
        Check(Pin(old) == "f13a27f5e4bd04e7ce0b6c6042a0ce53c603eaf27963cb530556afa2bdc6904a", "Changed v23 pin.");
        Check(Pin(via) == "61632032492c51e3229274f5bfbcca05acf532dec068d6b42330a5109305a3a4", "Changed v24 pin.");
        Console.WriteLine($"PASS {checks} generic foreach projections");
    }
}
