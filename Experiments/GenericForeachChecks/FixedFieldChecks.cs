// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FixedFieldChecks
{
    public static void Run()
    {
        const string entry = "record Entry<T>{int key;T value;}";
        const string rows = "record Rows<T>{int[] keys;T[] values;}";
        const string key = "int KeyOf<T>(Entry<T> e){return e.key;}";
        const string at = "int KeyAt<T>(Rows<T> r,int i){return r.keys[i];}";
        const string start = "Rows<T> EmptyRows<T>(){return Rows<T>(int[](),T[]());}";
        const string add = "Rows<T> AddRow<T>(Rows<T> r,int k,T v){return Rows<T>(Append(r.keys,k),Append(r.values,v));}";
        const string change = "Rows<T> Rekey<T>(Rows<T> r,int k){return Rows<T>(ReplaceAt(r.keys,0,k),r.values);}";
        const string size = "int RowCount<T>(Rows<T> r){return Count(r.keys);}";
        const string payload = "private record Payload{int x;int y;}";
        const string shadow = "private record T{int key;}private int k(int n){return n;}" +
            "private int keys(int n){return n;}private int v(int n){return n;}" +
            "private int Append(int n){return n;}private int ReplaceAt(int n){return n;}";
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }
        void Reject(Action action, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException e) when (code == null || e.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Unexpected acceptance, expected " + code);
        }
        static SourceText Library(params string[] declarations) =>
            new("namespace Lists;public " + string.Join("public ", declarations), "Lists.gv");
        static SourceText App(string expression, params string[] declarations) => new("namespace App;" +
            (declarations.Length == 0 ? "import Lists;" + shadow : "private " + string.Join("private ", declarations)) +
            payload + $"public int main(int n){{return {expression};}}", "App.gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static string Schema(byte[] bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.GetProperty("schema").GetString()!;
        }
        static byte[] Tag(byte[] bytes, int version) => Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(bytes).Replace(Schema(bytes), $"give.module.v{version}", StringComparison.Ordinal));

        // Baseline pins predate fixed unary fields. The pair already
        // supports both integer forms and must not opt into the new grammar.
        void Prior(string declaration, int version, string hash)
        {
            var file = Library(declaration);
            var bytes = GiveModule.Create("Lists", [file]).Write();
            Check(Pin(bytes) == hash && Schema(bytes) == $"give.module.v{version}", "Old pin changed: " + declaration);
            Check(GiveModule.Read(bytes, hash).Write().SequenceEqual(bytes), "Old replay.");
            var forged = Tag(bytes, 29);
            Reject(() => GiveModule.Read(forged, Pin(forged)), "GV2126");
        }
        Prior("record Entry<K,V>{int key;K code;V value;int[] keys;}", 15,
            "b71ae417e328b1f4c628e44047bf2d97ddba411a85a0465742aa25a188435207");
        Prior("record Plain<T>{T value;}", 12, "1b8f744a926239010155d6a2851497ffe2fd97852bd7db211b7e34caf5062d8a");
        Prior("record Plain<T>{T[] values;}", 13, "ccfa0f9a57af070d271209c164b1fa386ff7a5a71297e860c320cf2378598d76");

        void Scalar(GiveBinding binding, int expected)
        {
            var result = binding.Plan();
            var scalar = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            Check(ScalarRunner.RunChecked(plan, 7).Equals(expected) && ScalarRunner.Run(plan, 7).Equals(expected),
                "Wrong scalar value, expected " + expected);
        }
        void Retained(GivePackage package, int expected)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
            Check(runner.RunChecked([7]).Equals(expected) && runner.Run([7]).Equals(expected),
                "Wrong retained value, expected " + expected);
        }
        GiveModule Pack(params string[] declarations)
        {
            var bytes = GiveModule.Create("Lists", [Library(declarations)]).Write();
            Check(Schema(bytes) == "give.module.v29", "Unmarked fixed field.");
            var pin = GiveModule.Read(bytes, Pin(bytes));
            Check(pin.Write().SequenceEqual(bytes), "Noncanonical replay.");
            foreach (int old in new[] { 12, 13, 15, 25, 27 })
            {
                var forged = Tag(bytes, old);
                Reject(() => GiveModule.Read(forged, Pin(forged)), "GV2126");
            }
            return pin;
        }
        void Test(string expression, int expected, params string[] declarations)
        {
            var pin = Pack(declarations);
            var local = App(expression, declarations);
            var consumer = App(expression);
            Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)), expected);
            Scalar(pin.Link(SyntaxTree.ParseGiveText(consumer)), expected);
            Retained(new GivePackage([local]), expected);
            Retained(new GivePackage([consumer, Library(declarations)]), expected);
            Retained(new GivePackage([consumer], modules: [pin]), expected);
        }

        Pack(entry);
        Pack(rows);
        Test("KeyOf<Payload>(Entry<Payload>(n+2,Payload(n,3)))", 9, entry, key);
        Test("KeyOf<int>(Entry<int>(n,42))+Entry<int>(n,42).value", 49, entry, key);
        const string one = "AddRow<Payload>(EmptyRows<Payload>(),n,Payload(n,3))";
        const string two = "AddRow<Payload>(" + one + ",n+1,Payload(11,5))";
        Test("KeyAt<Payload>(" + two + ",1)", 8, rows, start, add, at);
        Test("Keys<Payload>(Of<Payload>(Keys<Payload>(" + one + "),Payload[]()))[0]", 7, rows, start, add,
            "Rows<T> Of<T>(int[] keys,T[] values){return Rows<T>(keys,values);}",
            "int[] Keys<T>(Rows<T> r){return r.keys;}");
        Test("if(Found<Payload>(Hit<Payload>(Payload(n,3)))){n}else{0}", 7,
            "record Lookup<T>{bool found;T value;}",
            "Lookup<T> Hit<T>(T value){return Lookup<T>(true,value);}",
            "bool Found<T>(Lookup<T> item){return item.found;}");
        Test("RowCount<Payload>(" + two + ")", 2, rows, start, add, size);
        Test("KeyAt<Payload>(Rekey<Payload>(" + one + ",19),0)", 19, rows, start, add, at, change);
        Test("Rekey<Payload>(" + two + ",19).values[1].y", 5, rows, start, add, change);

        // Fixed arrays inside the helper select v29 even without an open record.
        Test("Scratch<Payload>(Payload[]())", 1,
            "int Scratch<T>(T[] xs){return Count(Append(int[](),7));}");
        const string prefix = "Rows<T> Prefix<T>(Rows<T> r,int limit){var dst=EmptyRows<T>();" +
            "foreach(T v in r.values){if(Count(dst.keys)<limit){dst=AddRow<T>(dst,r.keys[Count(dst.keys)],v);}}return dst;}";
        Test("KeyAt<Payload>(Prefix<Payload>(" + two + ",2),1)", 8, rows, start, add, at, prefix);
        Test("Prefix<Payload>(" + two + ",1).values[0].y", 3, rows, start, add, prefix);
        Test("KeyAt<int>(AddRow<int>(EmptyRows<int>(),12,99),0)", 12, rows, start, add, at);

        // The call site is unchanged across swaps of the library.
        var original = Pack(entry, key);
        var revised = Pack(entry, key.Replace("e.key", "41"));
        Reject(() => GiveModule.Read(revised.Write(), Pin(original.Write())));
        var app = App("KeyOf<Payload>(Entry<Payload>(n,Payload(2,3)))");
        var before = new GivePackage([app], modules: [original]);
        var after = new GivePackage([app], before, modules: [revised]);
        var tree = before.SourceTree(app.Path)!;
        Retained(before, 7);
        Retained(after, 41);
        Scalar(revised.Link(tree), 41);
        Scalar(original.Link(tree), 7);

        // Every failure here must be found before the first specialization.
        void Invalid(string record, string helper, string code = "GV2082")
        {
            var local = App("n", record, helper);
            var tree = SyntaxTree.ParseGiveText(local);
            Check(tree.Diagnostics.IsEmpty, "Invalid fixture syntax: " + helper);
            var diagnostics = DataCompiler.BindGive(tree).Diagnostics;
            Check(diagnostics.Any(d => d.Code == code), helper + " " + string.Join(" ", diagnostics));
            Reject(() => new GivePackage([local]), code);
            Reject(() => GiveModule.Create("Lists", [Library(record, helper)]), code);
        }
        Invalid(entry, "T Bad<T>(Entry<T> e){return e.key;}");
        Invalid(entry, "int Bad<T>(Entry<T> e){return e.value;}");
        Invalid(entry, "Entry<T> Bad<T>(T v){return Entry<T>(v,v);}");
        Invalid(entry, "Entry<T> Bad<T>(T v){return Entry<T>(1,2);}");
        Invalid(entry, key.Replace("e.key", "e.Key"));
        Invalid(rows, "T Bad<T>(Rows<T> r){return r.keys[0];}");
        Invalid(rows, "int Bad<T>(Rows<T> r){return r.values[0];}");
        Invalid(rows, "T[] Bad<T>(Rows<T> r){return r.keys;}");
        Invalid(rows, "Rows<T> Bad<T>(Rows<T> r){return Rows<T>(r.values,r.keys);}");
        Invalid(rows, add.Replace("r.keys,k", "r.keys,v"));
        Invalid(rows, add.Replace("r.values,v", "r.values,k"));
        Invalid(rows, "Rows<T> Bad<T>(Rows<T> r,T x){return Rows<T>(ReplaceAt(r.keys,0,x),r.values);}");
        Invalid(rows, "Rows<T> Bad<T>(Rows<T> r,T x){return Rows<T>(ReplaceAt(r.keys,x,1),r.values);}");
        Invalid(rows, "T Bad<T>(Rows<T> r,T seed){var a=seed;foreach(T x in r.keys){a=x;}return a;}");
        Invalid(rows, "T Bad<T>(Rows<T> r,T seed){var src=r.keys;var a=seed;foreach(T x in src){a=x;}return a;}");
        Invalid("record Entry<T>{int key;}", key, "GV2085");
        Invalid("record Rows<T>{int[] keys;}", at, "GV2085");
        Invalid(rows, "int[] Bad<T>(Rows<T> r){return r.values;}");
        Invalid(rows, "Rows<T> Bad<T>(Rows<T> r,int[] a){return Rows<T>(r.keys,a);}");
        Invalid(rows, "int[] Bad<T>(int[] a){return a;}", "GV2085");
        Invalid(rows, "T[] Bad<T>(Rows<T> r){return int[]();}");
        Invalid(entry.Replace("int key", "bool key"), key);
        Invalid(entry.Replace("int key", "bool[] key"), key, "GV2085");
        Invalid(entry.Replace("int key", "long key"), key, "GV2085");
        Invalid(entry.Replace("T value", "T key"), key, "GV2085");

        // A dependency by itself never upgrades the enclosing module.
        var dep = original.Write();
        var wrapper = new SourceText("namespace Wrap;import Lists;" +
            "public int ReadKey(int n){return KeyOf<int>(Entry<int>(n,42));}", "Wrap.gv");
        var wrapped = GiveModule.CreateWithImports("Wrap", [wrapper], [original], new()).Write();
        Check(Schema(wrapped) == "give.module.v22", "A dependency relabeled the importer.");
        var upgraded = Tag(wrapped, 30);
        Reject(() => GiveModule.ReadMany([(upgraded, Pin(upgraded)), (dep, Pin(dep))], new()), "GV2126");
        var stale = revised.Write();
        Reject(() => GiveModule.ReadMany([(wrapped, Pin(wrapped)), (stale, Pin(stale))], new()), "Stale pin");

        var own = new SourceText("namespace Wrap;import Lists;private " + rows +
            "public int ReadKey(int n){return KeyOf<int>(Entry<int>(n,42));}", "Own.gv");
        var current = GiveModule.CreateWithImports("Wrap", [own], [original], new()).Write();
        Check(Schema(current) == "give.module.v30", "Dormant field was not marked.");
        var pins = GiveModule.ReadMany([(current, Pin(current)), (dep, Pin(dep))], new());
        Check(pins[0].Write().SequenceEqual(current), "Changed dependency pin.");
        var downgraded = Tag(current, 22);
        Reject(() => GiveModule.ReadMany([(downgraded, Pin(downgraded)), (dep, Pin(dep))], new()), "GV2126");

        Console.WriteLine($"PASS {checks} fixed generic field checks");
    }
}
