// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class OpenProductArrayChecks
{
    private const string Unary =
        "public record Box<E>{E value;}" +
        "public record Log<U>{Box<U>[] items;}" +
        "public Box<T>[] Start<T>(T item){return Append(Box<T>[](),Box<T>(item));}" +
        "public T First<T>(Box<T>[] xs){return xs[0].value;}" +
        "public Log<T> Change<T>(Log<T> log,T item){return Log<T>(ReplaceAt(log.items,0,Box<T>(item)));}";
    private const string Pair =
        "public record Entry<A,B>{A key;B value;}" +
        "public record Ledger<K,V>{Entry<K,V>[] rows;}" +
        "public Entry<X,Y>[] Row<X,Y>(X k,Y v){return Append(Entry<X,Y>[](),Entry<X,Y>(k,v));}" +
        "public Y Last<X,Y>(Entry<X,Y>[] xs){return xs[Count(xs)-1].value;}";
    private const string Fixed =
        "private record Record<A,B>{A key;B value;}" +
        "private record Table<V>{Record<string,V>[] rows;}" +
        "private Record<string,T>[] Line<T>(T x){return Append(Record<string,T>[](),Record<string,T>(\"k\",x));}" +
        "private T Item<T>(Record<string,T>[] xs){return xs[0].value;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }
        void Reject(Action action, string code)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected " + code);
        }
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText Kit(string body) => new("namespace Kit;" + body, "Kit.gv");
        static SourceText App(string body, string extra = "") =>
            new("namespace App;import Kit;" + extra + "public int main(){" + body + "}", "App.gv");

        GiveModule Pack(SourceText source)
        {
            byte[] wire = GiveModule.Create("Kit", [source]).Write();
            var module = GiveModule.Read(wire, Hash(wire));
            Check(module.Write().SequenceEqual(wire), "Changed module after reload.");
            string json = Encoding.UTF8.GetString(wire);
            Check(json.Contains("give.module.v33"), "Open array in source must select v33.");
            var stale = Encoding.UTF8.GetBytes(json.Replace("give.module.v33", "give.module.v31"));
            Reject(() => GiveModule.Read(stale, Hash(stale)), "GV2128");
            return module;
        }

        byte[] Scalar(GiveModule pin, SourceText consumer)
        {
            var result = pin.Link(SyntaxTree.ParseGiveText(consumer)).Plan();
            var original = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            var wire = Encoding.UTF8.GetBytes(original.Write());
            var plan = ScalarPlan.Read(wire);
            Check(ScalarRunner.Run(plan).Equals(7) && ScalarRunner.RunChecked(plan).Equals(7), "Scalar array value.");
            return wire;
        }
        static byte[] Source(SourceText source, SourceText use) =>
            new GivePackage([use, source], entries: ["App.main"]).Model.Write();
        void Compare(string body, SourceText use, SourceText? spelled = null)
        {
            var source = Kit(body);
            var pin = Pack(source);
            var direct = Source(source, use);
            var linked = Scalar(pin, use);
            var retained = new GivePackage([use], modules: [pin]).Model.Write();
            Check(retained.SequenceEqual(direct), "Retained entry changed across module import.");
            var entry = EntryPackage.Read(retained).Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.Run([]).Equals(7) && runner.RunChecked([]).Equals(7), "Retained array value.");
            if (spelled == null) return;
            Check(direct.SequenceEqual(Source(source, spelled)), "Inferred entry changed.");
            Check(linked.SequenceEqual(Scalar(pin, spelled)), "Inferred plan changed.");
        }

        // Two specializations of Start share source offsets, never a layout.
        var use = App("var xs=Start(3);var a=Log<int>(xs);var b=Change(a,4);" +
            "var s=First(Start(\"\"));return First(a.items)+First(b.items)+Length(s);");
        var spelled = new SourceText(use.Text.Replace("Start(3)", "Start<int>(3)")
            .Replace("Change(", "Change<int>(").Replace("First(Start(", "First<string>(Start<string>(")
            .Replace("First(a.", "First<int>(a.").Replace("First(b.", "First<int>(b."), "App.gv");
        Compare(Unary, use, spelled);
        Compare(Unary, App("return First(Start(Line(7))).amount;", "private record Line{int amount;}"));
        Compare(Unary.Replace("E value;", "private E value;"),
            App("return First(Start(7));"));
        Compare(Pair, App("var a=Ledger<string,int>(Row(\"s\",7));return Last(a.rows);"),
            App("var a=Ledger<string,int>(Row<string,int>(\"s\",7));return Last<string,int>(a.rows);"));
        Compare(Pair, App("var a=Ledger<int,int>(Row(1,7));return Last(a.rows);"),
            App("var a=Ledger<int,int>(Row<int,int>(1,7));return Last<int,int>(a.rows);"));
        Compare(Pair, App("return Last(Row(0,Tag(7))).value;", "private record Tag{int value;}"));
        Compare(Fixed + "public int Read(){var t=Table<int>(Line(7));return Item(t.rows);}", App("return Read();"));
        Compare(Fixed.Replace("string", "text") +
            "public int Read(){return Item(Line(7));}", App("return Read();", "private record string{int value;}"));
        Compare("private record Box<T>{T value;}" +
            "private int Zero<T>(T[] xs){return Count(Box<T>[]());}" +
            "public int Read(){return 7+Zero(int[]());}", App("return Read();"));

        // A loop step must resolve T, its fields and empty constructors against
        // the original helper even when the step is a separate lifted method.
        void Loop(string body, int expected, int visits = 1, string? previousHash = null)
        {
            var file = new SourceText("namespace Loop; " + body, "Loop.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            var scalar = result.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", result.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            byte[] image = new GivePackage([file], entries: ["Loop.main"]).Model.Write();
            if (previousHash != null)
                Check(Hash(image) == previousHash, "Changed a previously valid loop image: " + body);
            var entry = EntryPackage.Read(image).Link(["Loop.main"], [])["Loop.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Test(o => ScalarRunner.RunChecked(plan, null, default, o));
            Test(o => ScalarRunner.Run(plan, null, default, o));
            Test(o => runner.RunChecked([], default, o));
            Test(o => runner.Run([], default, o));

            void Test(Func<IterationOptions, object> run)
            {
                int seen = 0;
                var options = new IterationOptions(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                Check(run(options).Equals(expected) && seen == visits, body);
                if (visits == 0) return;
                try { run(new(visits - 1)); }
                catch (IterationLimitException e) when (e.Limit == visits - 1) { checks++; return; }
                throw new Exception("Missing iteration limit for " + body);
            }
        }
        const string size = "private int Size<T>(T[] src){var n=0;foreach(var x in src){n=n+Count(T[]());}" +
            "return n;}public int main(){return Size<int>(Append(int[](),7));}";
        const string copy = "private T[] Copy<T>(T[] src){var ys=T[]();foreach(var x in src){ys=Append(T[](),x);}" +
            "return ys;}public int main(){return Copy<int>(Append(int[](),7))[0];}";
        Loop(size, 0, previousHash: "b240e8a9d44ba4e0bffdc4d8c88b25ec619515d90fb76c2237a9fc289ae1d34a");
        Loop(size.Replace("n=n+Count(T[]());", "if(1){n=n+Count(T[]());}"), 0,
            previousHash: "76c50552f69d3dbf50093709a2466c4feca5bacf208e131561c3e53ae9195074");
        Loop(copy, 7, previousHash: "db4dd88023261dd742803be17ee9c162e4cf889fb09190eb72bc77aeb583da12");
        Loop(copy.Replace("ys=Append(T[](),x);", "if(1){ys=Append(T[](),x);}"), 7,
            previousHash: "0f5d36c51b9e66f009ef6b5ae336fc3ed32dfaf1ea260c3e03380831c480fdea");
        const string box = "private record Box<E>{E value;}";
        const string pair = "private record Entry<K,V>{K key;V value;}";
        Loop(box + "private Box<T>[] Build<T>(T[] src){var ys=Box<T>[]();" +
            "foreach(var x in src){ys=Append(Box<T>[](),Box<T>(x));}return ys;}" +
            "public int main(){return Build<int>(Append(int[](),7))[0].value;}", 7);
        const string head = box + "private T Head<T>(Box<T>[] src,T d){var alias=src;" +
            "foreach(var row in alias){return row.value;}return d;}";
        Loop(head + "public int main(){return Head(Box<int>[](),-1);}", -1, 0);
        Loop(head + "public int main(){return Head(Append(Append(Box<int>[](),Box<int>(7)),Box<int>(9)),0);}", 7);
        Loop(pair + "private Entry<int,T> Last<T>(T[] src,T seed){var y=Entry<int,T>(0,seed);" +
            "foreach(var x in src){y=Entry<int,T>(1,x);}return y;}" +
            "public int main(){return Last<int>(Append(int[](),7),0).value;}", 7);
        Loop(pair + "private int Compute<A,B>(Entry<A,B>[] src){var n=0;" +
            "for(var i=0;i<Count(src);i++){n=n+Count(Entry<A,B>[]());}return n;}" +
            "public int main(){return Compute<int,int>(Append(Entry<int,int>[](),Entry<int,int>(1,7)));}", 0);

        // A signature alone selects the source profile, even if there
        // are no array fields, calls or empty constructors.
        Pack(Kit("public record Box<T>{T value;}public Box<T>[] Pass<T>(Box<T>[] xs){return xs;}"));
        void Invalid(string library, string code) => Reject(() => GiveModule.Create("Kit", [Kit(library)]), code);
        Invalid(Unary + "public T Field<T>(Box<T>[] xs){return xs.value;}", "GV2082");
        Invalid(Unary + "public Box<T>[] Bad<T>(T x){return Append(Box<T>[](),x);}", "GV2082");
        Invalid(Unary + "public T Bad<T>(Log<T> l){return l.items.value;}", "GV2082");
        Invalid(Unary.Replace("Box<U>[]", "Box<int>[]"), "GV2085");
        Invalid(Unary.Replace("Box<T>[]()", "Box<int>[]()"), "GV2082");
        // Start still supplies an E when the new field asks for E[].
        Invalid(Unary.Replace("E value;", "E[] value;"), "GV2082");
        // A signature, an empty constructor and a record field each
        // independently expose nesting, even with no closed application.
        const string bag = "public record Bag<T>{T[] items;}";
        foreach (string body in new[] {
            bag + "public Bag<T>[] SameBags<T>(Bag<T>[] items){return items;}",
            bag + "public int Initial<T>(T[] xs){return Count(Bag<T>[]());}",
            bag + "public record Shelf<T>{Bag<T>[] items;}"
        })
        {
            var nested = Pack(Kit(body));
            string json = Encoding.UTF8.GetString(nested.Write());
            Check(json.Contains("\"privateCollections\""), "Lost open collection evidence.");
            var wrong = Encoding.UTF8.GetBytes(json.Replace("privateCollections", "cursorLoops"));
            Reject(() => GiveModule.Read(wrong, Hash(wrong)), "GV2133");
        }

        const string groups = bag +
            "public Bag<T>[] Single<T>(T x){return Append(Bag<T>[](),Bag<T>(Append(T[](),x)));}" +
            "public T Head<T>(Bag<T>[] xs){foreach(var row in xs){return row.items[0];}return xs[0].items[0];}";
        Compare(groups, App("return Head(Single(7));"), App("return Head<int>(Single<int>(7));"));
        Compare(groups, App("return Head(Single(Part(Append(int[](),7)))).tags[0];",
            "private record Part{int[] tags;}"));
        Compare("public record Bag<K,V>{K key; V[] values;}" +
            "public Bag<K,V>[] One<K,V>(K k,V v){return Append(Bag<K,V>[](),Bag<K,V>(k,Append(V[](),v)));}" +
            "public V Get<K,V>(Bag<K,V>[] rows){return rows[0].values[0];}",
            App("return Get(One(\"A\",7));"), App("return Get<string,int>(One<string,int>(\"A\",7));"));
        Invalid(bag + "public Bag<T>[] Bad<T>(T x){return Append(Bag<T>[](),x);}", "GV2082");
        Invalid("public record Header<T>{T[] items; Item<T>[] rows;}" +
                "public record Item<T>{Header<T>[] parent;}", "GV2085");
        Invalid("public record Link<T>{Link<T>[] items;}", "GV2085");
        Invalid(Pair.Replace("Entry<K,V>[]", "Entry<V,K>[]"), "GV2085");
        Invalid(Pair.Replace("Entry<X,Y>(k,v)", "Entry<X,Y>(v,k)"), "GV2082");
        Invalid(Pair + "public V Bad<K,V>(Entry<K,V>[] a){return a.value;}", "GV2082");
        Invalid(Fixed + "private record string{int id;}public int Read(){return 7;}", "GV2085");

        var data = Kit(Unary);
        var hidden = Kit(Unary.Replace("E value;", "private E value;"));
        var open = App("var a=Start(7);return a[0].value;");
        var previous = new GivePackage([open, data], entries: ["App.main"]);
        byte[] stable = previous.Model.Write();
        var imported = Pack(hidden);
        Reject(() => new GivePackage([open, hidden], previous, entries: ["App.main"]), "GV2090");
        Reject(() => new GivePackage([open], modules: [imported]), "GV2090");
        Reject(() => new GivePackage([App("return First(Append(Box<int>[](),Box<int>(7)));")],
            modules: [imported]), "GV2090");
        Check(previous.Model.Write().SequenceEqual(stable), "Editing a library changed the previous image.");
        Reject(() => Source(data, App("return First(Box<int>(7));")), "GV2084");
        Reject(() => Source(data, App("return First<int>(Box<int>(7));")), "MS3058");
        // The template still owns only Box<T>. The consumer closes T
        // over its own record and supplies the nested collection layout.
        Compare(Unary, App("return First(Start(Nest(Append(int[](),7)))).items[0];",
            "private record Nest{int[] items;}"));
        Reject(() => Source(data, App("return First(Start(Nest(Nest[](),7))).items[0].n;",
            "private record Nest{Nest[] items; int n;}")), "GV2087");
        Console.WriteLine($"Open product arrays passed {checks} checks.");
    }
}
