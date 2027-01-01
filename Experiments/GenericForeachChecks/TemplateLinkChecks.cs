// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplateLinkChecks
{
    public static void Run()
    {
        const string fold = "public T Last<T>(T[] xs,T seed){T result=seed;T[] alias=xs;foreach(T item in alias){result=item;}return result;}";
        const string series = """
            public record Series<T>{T[] items;}
            public Series<T> Start<T>(){return Series<T>(T[]());}
            public Series<T> Push<T>(Series<T> xs,T value){return Series<T>(Append(xs.items,value));}
            public T[] Items<T>(Series<T> xs){return xs.items;}
            """;
        const string collisions = """
            private record T{int value;}
            private int xs(int x){return x;}
            private int alias(int x){return x;}
            private int result(int x){return x;}
            private int seed(int x){return x;}
            private int item(int x){return x;}
            """;
        const string last = "public int main(int n){return Last<int>(Append(int[](),n),0);}";
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        static SourceText File(string name, string body) => new($"namespace {name};" + body, name + ".gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        GiveModule Restore(GiveModule module)
        {
            var bytes = module.Write();
            var restored = GiveModule.Read(bytes, Pin(bytes));
            Check(restored.Write().SequenceEqual(bytes), "Module replay changed bytes.");
            return restored;
        }
        static GiveModule Make(string name, string body) => GiveModule.Create(name, [File(name, body)]);
        var lists = Restore(Make("Lists", fold));
        var data = Restore(Make("Data", series));
        var ops = Restore(Make("Ops", "private int Hidden(int x){return x+2;}public int Bump(int x){return Hidden(x);}"));
        var identity = Restore(Make("Identity", "public T Id<T>(T x){return x;}"));

        string Expect(string body, ImmutableArray<GiveModule> modules, int expected)
        {
            var app = File("App", body);
            var tree = SyntaxTree.ParseGiveText(app);
            var package = new GivePackage([app], modules: modules);
            var runner = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
            Check(runner.RunChecked([9]) is int n && n == expected, "Package disagreement.");
            string Plan(GiveBinding binding)
            {
                var analysis = binding.Plan();
                var scalar = analysis.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", analysis.Diagnostics));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
                Check(ScalarRunner.RunChecked(plan, 9).Equals(expected) && ScalarRunner.Run(plan, 9).Equals(expected), body);
                return plan.Write();
            }
            var model = Plan(GiveModule.Link(tree, modules));
            Check(model == Plan(GiveModule.Link(package.SourceTree(app.Path)!, [.. modules.Reverse()])), "Order or parse changed plan.");
            if (modules is [var single]) Check(model == Plan(single.Link(tree)), "Instance mismatch.");
            return model;
        }

        Expect("import Lists;" + last + collisions, [lists], 9);
        Expect("import Identity;public int main(int n){return Id<int>(n);}", [identity], 9);
        Expect("import Data;import Lists;" + collisions + """
            private record Row{int x;int y;}
            public int main(int n){
                var s=Push<Row>(Start<Row>(),Row(n,2));
                return Last<Row>(Items<Row>(s),Row(0,0)).x;
            }
            """, [lists, data], 9);
        Expect("import Ops;import Lists;public int main(int n){return Last<int>(Append(int[](),Bump(n)),0);}",
            [lists, ops], 11);
        var names = Make("Names", "public int item(int n){return n+1;}public int GiveLocal1(int n){return n;}");
        Expect("import Names;import Lists;public int main(int n){return Last<int>(Append(int[](),item(n)),0);}",
            [lists, names], 10);

        // An unrelated, never-written nominal array must keep its original
        // columns when a caller shadows an intrinsic used inside the library.
        const string shadow = """
            import Lists;import Data;
            private int Append(int x){return x;}
            private record Row{int x;int y;}
            public int main(int n){
                var s=Push<int>(Start<int>(),n);
                return Last<Row>(Row[](),Row(n,2)).x+Count(Items<int>(s));
            }
            """;
        Check(Expect(shadow, [lists, data], 10) == Expect(shadow.Replace("Append", "Unused"), [lists, data], 10),
            "A shadow changed the nominal row layout.");

        const string pair = """
            public record Pair<A,B>{private A key;private B value;}
            public Pair<X,Y> Wrap<X,Y>(X x,Y y){return Pair<X,Y>(x,y);}
            public Y Unwrap<X,Y>(Pair<X,Y> p){return p.value;}
            """;
        var pairs = Restore(Make("Pairs", pair));
        const string usePair = """
            import Pairs;
            private record X{int n;}
            private record Y{int n;}
            private int p(int x){return x;}
            public int main(int n){return Unwrap<char,int>(Wrap<char,int>('q',n));}
            """;
        Expect(usePair, [pairs], 9);

        void Reject(Action action, string why)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(why, StringComparison.Ordinal)) { checks++; return; }
            throw new Exception("Expected rejection: " + why);
        }

        void Invalid(SyntaxTree client, ImmutableArray<GiveModule> modules, string reason)
        {
            Reject(() =>
            {
                var binding = GiveModule.Link(client, modules);
                if (!binding.Diagnostics.IsEmpty)
                    throw new InvalidDataException(string.Join("\n", binding.Diagnostics.Select(d => d.Code + ": " + d.Message)));
            }, reason);
        }
        static SyntaxTree Tree(string body) => SyntaxTree.ParseGiveText(File("App", body));
        const string inspector = "import Pairs;public int main(int n){var x=Wrap<char,int>('a',n);return x.value;}";
        var open = Make("Pairs", pair.Replace("private ", ""));
        var oldTree = new GivePackage([File("App", inspector)], modules: [open]).SourceTree("App.gv")!;
        Check(ScalarRunner.Run(open.Link(oldTree).Plan().Scalar!, 9) is 9, "Original pin denied access.");
        Invalid(oldTree, [pairs], "GV2090");
        Invalid(Tree(inspector), [pairs], "GV2090");
        Invalid(Tree(usePair.Replace("Wrap<char,int>", "Pair<char,int>")), [pairs], "GV2090");
        Invalid(Tree(usePair.Replace("Wrap<char,int>", "Wrap<int>")), [pairs], "GV2084");
        Invalid(Tree(usePair + "private X More<X,Y>(X x,Y y){return x;}"), [pairs], "GV2085");
        Expect(usePair + "private K More<K,V>(K x,V y){return x;}", [pairs], 9);
        Reject(() => GiveModule.Read(open.Write(), Pin(pairs.Write())), "pin");

        const string idle = "public int main(int n){return n;}";
        var appLists = Tree("import Lists;" + last);
        var canceled = new CancellationToken(true);
        try { lists.Link(appLists, GiveTextMode.Inline, new(), canceled); throw new Exception("Ignored cancellation."); }
        catch (OperationCanceledException e) when (e.CancellationToken == canceled) { checks++; }
        Reject(() => lists.Link(appLists, GiveTextMode.LegacyExpansion), "GV2123");
        Reject(() => identity.Link(Tree("import Identity;" + idle), GiveTextMode.LegacyExpansion), "package");
        Invalid(Tree("import Lists;" + idle), [lists, data], "one import");
        Invalid(Tree("import Lists;import Missing;" + idle), [lists], "one import");
        Invalid(Tree("import Lists;" + idle), [lists, lists], "distinct");
        Invalid(SyntaxTree.ParseGiveText(File("Lists", idle)), [lists], "sealed");
        Invalid(Tree("import Lists;read int External();" + idle), [lists], "pure");
        Invalid(Tree("import Lists;private void Add(mut int n){n=n+1;}" + idle), [lists], "package");
        Invalid(Tree("import Lists;private int Last(int k){return k;}" + idle), [lists], "GV2086");
        Invalid(Tree("import Lists;import More;" + idle), [lists, Make("More", fold)], "GV2086");
        var conflict = Make("Conflict", "public int Last(int n){return n;}");
        Invalid(Tree("import Lists;import Conflict;" + idle), [lists, conflict], "Ambiguous");
        var foreign = Make("Foreign", "public record Row{int x;}public int Get(Row r){return r.x;}");
        Invalid(Tree("import Identity;import Foreign;public int main(int n){return Id<Row>(Row(n)).x;}"),
            [identity, foreign], "package");
        var via = GiveModule.CreateWithImports("Via", [File("Via", "import Ops;public int Next(int x){return Bump(x);}")],
            [ops], new());
        Expect("import Lists;import Via;public int main(int n){return Last<int>(Append(int[](),Next(n)),0);}",
            [lists, via, ops], 11);
        Invalid(Tree("import Lists;import Via;public int main(int n){return Bump(n);}"), [lists, via, ops], "MS5106");
        Invalid(Tree("import Ops;import Lists;public int main(int n){return Hidden(n);}"), [lists, ops], "MS5106");
        Reject(() => Make("Bad", fold.Replace("result=item", "result=item.value")), "GV2082");

        const string pure = "public T Keep<T>(T x){return x;}";
        var legacy = Restore(Make("Pure", pure));
        Expect("import Pure;public int main(int n){return Keep<int>(n);}", [legacy], 9);
        Check(Pin(legacy.Write()) == "3812b11f8a1487e4db00bf6bc57bc0409bfa4529fdf5966b442a1c0e5ea28b87", "Changed v12 pin.");
        var shelf = Restore(Make("Storage", "public record Shelf<T>{T[] items;}public int Size<T>(Shelf<T> s){return Count(s.items);}"));
        Expect("import Storage;public int main(int n){return Size<int>(Shelf<int>(Append(int[](),n)));}", [shelf], 1);
        Check(Pin(shelf.Write()) == "7842d68d755d2faa84a453c988c169d2cbd58ec87ad57fa14bb610e8bcfed5fa", "Changed v14 pin.");

        Invalid(Tree("import Lists;public int[] main(){return int[]();}"), [lists], "GV4011");
        Invalid(Tree("import Lists;" + idle + "//\ud800"), [lists], "MS5114");
        Invalid(Tree("import Lists;private bool Filter<T>(T[] xs,bool(int) test){return true;}" + idle), [lists], "GV2114");
        Invalid(Tree("import Lists;" + idle + """
            theorem OrdinalRead(int[] c,int i) proves c[i] == i {
                requires ForAll(c,j,c[j] == j);
                requires InBounds(c,i);
                by Instantiate(0,i,1);
                rewrite forward;
            }
            """), [lists], "GV2114");

        // The validator belongs to the caller, even if an ordinary pin has
        // a private helper with the same spelling.
        var hidden = Make("Helpers", "private bool Valid(int n){return true;}public int Keep(int n){return n;}");
        var validated = Tree("""
            import Lists;import Helpers;
            private bool Valid(int cents){return cents>0;}
            private record Money{int cents;requires Valid;}
            public int main(int n){return Last<Money>(Append(Money[](),Money(n)),Money(1)).cents;}
            """);
        var money = GiveModule.Link(validated, [lists, hidden]).Plan().Scalar!;
        Check(ScalarRunner.RunChecked(money, 5) is 5, "Failed local nominal construction.");
        try { ScalarRunner.Run(money, -1); throw new Exception("Lost nominal validation."); }
        catch (ContractException) { checks++; }
        Console.WriteLine($"PASS {checks} pinned template links");
    }
}
