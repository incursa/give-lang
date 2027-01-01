// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class UnaryPrivacyChecks
{
    public static void Run()
    {
        const string storage = """
            public record Rows<T>{private int[] keys;private T[] values;}
            public Rows<T> Pack<T>(int k,T v){return Rows<T>(Append(int[](),k),Append(T[](),v));}
            public int KeyOf<T>(Rows<T> r){return r.keys[0];}
            public T Get<T>(Rows<T> r){return r.values[0];}
            public Rows<T> CopyRows<T>(Rows<T> r){
                var dst=Rows<T>(int[](),T[]());
                foreach(T item in r.values){
                    if(Count(dst.keys)<1){dst=Rows<T>(Append(dst.keys,r.keys[0]),Append(dst.values,item));}
                }
                return dst;
            }
            """;
        const string main = "public int main(int n){return n;}";
        const string read = "public int main(int n){var row=Pack<int>(7,n);return row.values[0];}";
        const string ctor = "Rows<int>(Append(int[](),7),Append(int[](),n))";
        int checks = 0;
        void Check(bool pass, string message)
        {
            if (!pass) throw new Exception(message);
            checks++;
        }
        void Reject(Action action, string code = "GV2090")
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { checks++; return; }
            throw new Exception("Expected rejection " + code);
        }
        static SourceText File(string ns, string body, string? path = null) => new("namespace " + ns + ";" + body, path ?? ns + ".gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        GiveModule Reload(GiveModule module)
        {
            var wire = module.Write();
            var pin = GiveModule.Read(wire, Pin(wire));
            Check(pin.Write().SequenceEqual(wire), "Module bytes changed on replay.");
            return pin;
        }
        void Package(GivePackage package, int expected)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
            Check(runner.RunChecked([9]).Equals(expected) && runner.Run([9]).Equals(expected), "Wrong retained result.");
        }
        void Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var restored = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
            Check(ScalarRunner.RunChecked(restored, 9).Equals(expected) && ScalarRunner.Run(restored, 9).Equals(expected),
                "Wrong scalar result.");
        }
        void Expect(SourceText app, int expected, params GiveModule[] modules)
        {
            var package = new GivePackage([app], modules: [.. modules]);
            Package(package, expected);
            Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(app), [.. modules]), expected);
            Scalar(GiveModule.Link(package.SourceTree(app.Path)!, [.. modules.Reverse()]), expected);
        }
        void DenyLink(SyntaxTree tree, params GiveModule[] modules)
        {
            Reject(() =>
            {
                var binding = GiveModule.Link(tree, [.. modules]);
                if (!binding.Diagnostics.IsEmpty)
                    throw new InvalidDataException(string.Join("\n", binding.Diagnostics.Select(d => d.Code)));
            });
        }

        var source = File("Store", storage);
        var store = Reload(GiveModule.Create("Store", [source]));
        static SourceText App(string body) => File("App", "import Store;" + body);
        var use = App("""
            private record T{int y;}
            private record Data{int a;int b;}
            private int keys(int x){return x;}
            private int item(int x){return x;}
            private int dst(int x){return x;}
            public int main(int n){
                var row=CopyRows<Data>(Pack<Data>(7,Data(n,1)));
                return KeyOf<Data>(row)+Get<Data>(row).a;
            }
            """);
        Expect(use, 16, store);
        Package(new GivePackage([source, use]), 16);
        void Deny(string body)
        {
            var app = App(body);
            Reject(() => new GivePackage([app, source]));
            Reject(() => new GivePackage([app], modules: [store]));
            DenyLink(SyntaxTree.ParseGiveText(app), store);
        }
        Deny(read);
        Deny("public int main(int n){return Pack<int>(n,1).keys[0];}");
        Deny($"public int main(int n){{return Get<int>({ctor});}}");
        Deny("private int Idle(Rows<int> r){return r.keys[0];}" + main);
        Deny("private T Idle<T>(Rows<T> r){return r.values[0];}" + main);
        Deny("private T Idle<T>(T x){return Pack<T>(1,x).values[0];}" + main);
        Deny("private Rows<T> Idle<T>(T x){return Rows<T>(int[](),T[]());}" + main);
        Deny("private T Idle<T>(Rows<T> r,T seed){foreach(T v in r.values){return v;}return seed;}" + main);
        Deny("private T Idle<T>(Rows<T> r,T[] xs,T seed){var a=seed;foreach(T x in xs){if(Count(r.keys)>0){a=x;}}return a;}" + main);

        // Changing privacy alone must invalidate the old consumer's permissions.
        var visible = File("Store", storage.Replace("private ", ""));
        var open = Reload(GiveModule.Create("Store", [visible]));
        var inspect = App(read);
        var original = new GivePackage([inspect], modules: [open]);
        var tree = original.SourceTree(inspect.Path)!;
        Scalar(open.Link(tree), 9);
        DenyLink(tree, store);
        Reject(() => new GivePackage([inspect], original, modules: [store]));
        Reject(() => new GivePackage([source, inspect], new GivePackage([visible, inspect])));
        Reject(() => GiveModule.Read(store.Write(), Pin(open.Write())), "pin");
        Package(original, 9);
        Scalar(open.Link(tree), 9);
        var partial = Reload(GiveModule.Create("Store", [File("Store", storage.Replace("private T[]", "T[]"))]));
        Expect(inspect, 9, partial);
        DenyLink(SyntaxTree.ParseGiveText(App($"public int main(int n){{return Get<int>({ctor});}}")), partial);

        // A peer may call a private helper whose argument is an imported
        // product. It can only observe the public API of the product.
        var peer = File("App", "import Store;private T Via<T>(Rows<T> r){return Get<T>(r);}", "Peer.gv");
        var caller = File("App", "public int main(int n){return Via<int>(Pack<int>(1,n));}");
        var good = new GivePackage([caller, peer], modules: [store]);
        Package(good, 9);
        var violation = File("App", "import Store;private T Via<T>(Rows<T> r){return r.values[0];}", "Peer.gv");
        Reject(() => new GivePackage([violation, caller], good, modules: [store]));
        Reject(() => GiveModule.CreateWithImports("App", [violation, File("App", "public int Use(int n){return n;}")],
            [store], new()));
        var own = File("App", "private record Cell<E>{private E data;}private Cell<T> Box<T>(T x){return Cell<T>(x);}" +
            "private T Inside<T>(Cell<T> c){return c.data;}", "Cell.gv");
        var escape = File("App", "public int main(int n){return Inside<int>(Box<int>(n));}");
        Reject(() => new GivePackage([own, escape]), "GV2084");
        var local = new SourceText(own.Text + "public int main(int n){return Box<int>(n).data;}", "App.gv");
        Package(new GivePackage([local]), 9);

        // Identically named records behind unrelated wrappers remain
        // independent, including when the client sees one template directly.
        GiveModule Wrapper(string ns, string method, GiveModule owner)
        {
            var api = File(ns, $"import {owner.Name};public int {method}(int n){{return KeyOf<int>(Pack<int>(n,n));}}");
            var bytes = GiveModule.CreateWithImports(ns, [api], [owner], new()).Write();
            var dep = owner.Write();
            return GiveModule.ReadMany([(bytes, Pin(bytes)), (dep, Pin(dep))], new())[0];
        }
        var other = Reload(GiveModule.Create("Other",
            [File("Other", storage.Replace("Append(int[](),k)", "Append(int[](),57)").Replace("private T[]", "T[]"))]));
        var left = Wrapper("Left", "ReadLeft", store);
        var right = Wrapper("Right", "ReadRight", other);
        Expect(File("App", "import Left;import Right;public int main(int n){return ReadLeft(n)+ReadRight(n+1);}"),
            66, left, right, other, store);
        Expect(App("import Right;public int main(int n){return ReadRight(n)+Get<int>(Pack<int>(1,n));}"),
            66, right, other, store);
        DenyLink(SyntaxTree.ParseGiveText(App("import Right;" + read)), right, other, store);

        // Scalar-only templates do not need any array or guarded-loop
        // syntax to enforce field and constructor permissions.
        var cell = Reload(GiveModule.Create("Cells", [File("Cells", """
            public record Cell<E>{private E value;}
            public Cell<T> Box<T>(T x){return Cell<T>(x);}
            public T Unbox<T>(Cell<T> c){return c.value;}
            """)]));
        Expect(File("App", "import Cells;public int main(int n){return Unbox<int>(Box<int>(n));}"), 9, cell);
        foreach (var expr in new[] { "Box<int>(n).value", "Unbox<int>(Cell<int>(n))" })
        {
            var foreign = File("App", $"import Cells;public int main(int n){{return {expr};}}");
            Reject(() => new GivePackage([foreign], modules: [cell]));
            DenyLink(SyntaxTree.ParseGiveText(foreign), cell);
        }
        var keyed = Reload(GiveModule.Create("Keys", [File("Keys", """
            public record Item<E>{private int key;E value;}
            public Item<T> Make<T>(T x){return Item<T>(5,x);}
            public int ReadKey<T>(Item<T> item){return item.key;}
            """)]));
        Expect(File("App", "import Keys;public int main(int n){return ReadKey<int>(Make<int>(n))+Make<int>(n).value;}"),
            14, keyed);
        DenyLink(SyntaxTree.ParseGiveText(File("App", "import Keys;public int main(int n){return Make<int>(n).key;}")), keyed);

        // The scalar cell has no other reason to use the new schema.
        // Public unary fields retain their prior shape, without an access bit.
        using (var doc = JsonDocument.Parse(cell.Write()))
            Check(doc.RootElement.GetProperty("schema").GetString() == "give.module.v29", "Missing privacy marker.");
        using (var doc = JsonDocument.Parse(keyed.Write()))
        {
            var fields = doc.RootElement.GetProperty("types")[0].GetProperty("fields");
            Check(fields[0].GetProperty("isPrivate").GetBoolean() && !fields[1].TryGetProperty("isPrivate", out _),
                "Mixed visibility metadata.");
        }
        void Tamper(string oldText, string replacement, string error)
        {
            string originalText = Encoding.UTF8.GetString(cell.Write());
            string modified = originalText.Replace(oldText, replacement, StringComparison.Ordinal);
            Check(modified != originalText, "Missing test mutation.");
            var bytes = Encoding.UTF8.GetBytes(modified);
            Reject(() => GiveModule.Read(bytes, Pin(bytes)), error);
        }
        Tamper("give.module.v29", "give.module.v12", "GV2126");
        Tamper(",\"isPrivate\":true", "", "metadata");
        Tamper("\"isPrivate\":true", "\"isPrivate\":false", "metadata");
        Reject(() => cell.Link(SyntaxTree.ParseGiveText(File("App", "import Cells;" + main)), GiveTextMode.LegacyExpansion), "GV2126");

        // Keep the contextual spelling as a field label and a type
        // parameter. Ordinary record fields still share record visibility.
        var spelling = File("Words", "private record Label<private>{private private;}" + main);
        var words = SyntaxTree.ParseGiveText(spelling);
        Check(words.Diagnostics.IsEmpty && words.Root.Types.Single().Fields is [{ IsPrivate: false }],
            "Changed an existing identifier to a modifier.");
        Check(SyntaxTree.ParseGiveText(File("Words", "public record Plain{private int key;}"))
            .Diagnostics.Any(d => d.Code == "GV4013"), "Changed a non-generic field.");

        var pair = File("Lists", "public record Rows<K,T>{private int[] keys;private T[] values;}");
        var pairBytes = GiveModule.Create("Lists", [pair]).Write();
        Check(Pin(pairBytes) == "c5aca9576539ff191ab8ab856b0ede35c5a3eeccc4353d96d9abbc6c9b186a5e", "Private pair pin changed.");

        Console.WriteLine($"PASS {checks} unary field privacy checks");
    }
}
