// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FixedStorageChecks
{
    public static void Run()
    {
        const string lookup = "public record Lookup<T>{bool found;T value;}";
        const string flags = lookup + """
            public Lookup<T> Miss<T>(T fallback){return Lookup<T>(false,fallback);}
            public Lookup<T> Hit<T>(T value){return Lookup<T>(true,value);}
            public bool Found<T>(Lookup<T> item){return item.found;}
            public T Read<T>(Lookup<T> item,T fallback){return if(item.found){item.value}else{fallback};}
            """;
        const string rows = "public record Rows<T>{private int[] keys;private T[] values;}";
        const string keys = rows + """
            public Rows<T> Of<T>(int[] keys,T[] values){return Rows<T>(keys,values);}
            public int[] Keys<T>(Rows<T> r){return r.keys;}
            public T[] Values<T>(Rows<T> r){return r.values;}
            """;
        const string payload = "private record Row{int a;int b;}";
        const string shadow = "private record T{int z;}private int found(int n){return n;}" +
            "private int item(int n){return n;}private int keys(int n){return n;}private int values(int n){return n;}";
        int checks = 0;
        void Check(bool pass, string reason)
        {
            if (!pass) throw new Exception(reason);
            checks++;
        }
        void Reject(Action action, string code)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Expected rejection " + code);
        }
        static string Pin(byte[] image) => Convert.ToHexStringLower(SHA256.HashData(image));
        static string Schema(byte[] image)
        {
            using var json = JsonDocument.Parse(image);
            return json.RootElement.GetProperty("schema").GetString()!;
        }
        static SourceText Library(string body) => new("namespace Labels;" + body, "Labels.gv");
        static SourceText Client(string expression, string? definitions = null) => new("namespace App;" +
            (definitions == null ? "import Labels;" + shadow : definitions.Replace("public ", "private ")) +
            payload + $"public int main(int n){{return {expression};}}", "App.gv");
        static byte[] Image(string body) => GiveModule.Create("Labels", [Library(body)]).Write();

        void Relabel(byte[] image, int version)
        {
            var text = Encoding.UTF8.GetString(image);
            var changed = Encoding.UTF8.GetBytes(text.Replace(Schema(image), $"give.module.v{version}", StringComparison.Ordinal));
            Reject(() => GiveModule.Read(changed, Pin(changed)), "GV2126");
        }
        void Old(string body, int version, string hash)
        {
            var bytes = Image(body);
            Check(Schema(bytes) == $"give.module.v{version}" && Pin(bytes) == hash, "Changed old module.");
            Check(GiveModule.Read(bytes, hash).Write().SequenceEqual(bytes), "Changed old replay.");
            Relabel(bytes, 29);
        }
        Old("public record Duo<A,B>{private int[] keys;A a;B b;}public int[] Keys<A,B>(Duo<A,B> d){return d.keys;}", 15,
            "664a29d2dc9e245a271dd61518d3bf5c6e6261a3db39860ce9d36cb2e992b603");
        Old("public record Legacy<T>{T value;}public T Get<T>(Legacy<T> r){return r.value;}", 12,
            "95dcf62c00c9283ba69c13b2b81433e349b657dde6aebba1f2d248c0a639ca0b");

        foreach (string op in new[] { "+", "-" })
        {
            // This helper has no arrays, fixed storage fields or foreach to select the profile for it.
            Pack("public T Choose<T>(T a, T b, int n){return if(n" + op + "1==0){a}else{b};}");
        }

        GiveModule Pack(string body)
        {
            var bytes = Image(body);
            Check(Schema(bytes) == "give.module.v29", "Unmarked syntax: " + body);
            var pin = GiveModule.Read(bytes, Pin(bytes));
            Check(pin.Write().SequenceEqual(bytes), "Changed pin.");
            Relabel(bytes, 12);
            Relabel(bytes, 13);
            return pin;
        }
        void Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var model = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(model.Write()));
            Check(ScalarRunner.RunChecked(plan, 7).Equals(expected) && ScalarRunner.Run(plan, 7).Equals(expected),
                "Scalar disagreement, expected " + expected);
        }
        void Package(GivePackage package, int expected)
        {
            var model = EntryPackage.Read(package.Model.Write());
            var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
            Check(runner.RunChecked([7]).Equals(expected) && runner.Run([7]).Equals(expected),
                "Retained disagreement, expected " + expected);
        }
        void Test(string body, string expression, int expected)
        {
            var pin = Pack(body);
            var local = Client(expression, body);
            var client = Client(expression);
            Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)), expected);
            Scalar(pin.Link(SyntaxTree.ParseGiveText(client)), expected);
            Package(new GivePackage([local]), expected);
            Package(new GivePackage([client, Library(body)]), expected);
            Package(new GivePackage([client], modules: [pin]), expected);
        }

        Pack(lookup);
        Test(flags, "Read<Row>(Hit<Row>(Row(n,3)),Row(0,4)).b", 3);
        Test(flags, "Read<int>(Miss<int>(99),n)", 7);
        const string combine = "public bool Accept<T>(Lookup<T> x,Lookup<T> y){return !x.found&&(y.found||false);}";
        Test(flags + combine, "if(Accept<int>(Miss<int>(n),Hit<int>(n))){1}else{0}", 1);
        Test(flags + combine, "if(Accept<int>(Hit<int>(n),Hit<int>(n))){1}else{0}", 0);

        const string data = "Of<Row>(Append(int[](),41),Append(Row[](),Row(n,2)))";
        Test(keys, $"Keys<Row>({data})[0]+Values<Row>({data})[0].a", 48);
        Test(keys, "Keys<int>(Of<int>(Append(int[](),n),Append(int[](),99)))[0]", 7);
        // No fixed record field or int[] constructor supplies a second marker.
        Test("public T Ignore<T>(int[] keys,T seed){return seed;}", "Ignore<Row>(int[](),Row(n,2)).a", 7);
        Test("public int[] EchoKeys<T>(int[] keys,T seed){return keys;}", "EchoKeys<Row>(Append(int[](),12),Row(n,2))[0]", 12);
        const string add = "public int[] AddKey<T>(T seed,int[] keys,int k){return Append(keys,k);}";
        const string call = "AddKey<Row>(Row(n,2),int[](),n+2)[0]";
        Test(add, call, 9);
        var collision = new SourceText(Client(call).Text.Replace("public int main",
            "private int Append(int n){return 0;}public int main"), "Collision.gv");
        var builder = Pack(add);
        Scalar(builder.Link(SyntaxTree.ParseGiveText(collision)), 9);
        Package(new GivePackage([collision], modules: [builder]), 9);

        // Short-circuiting must skip an out-of-bounds access.
        Test(flags + "public bool Short<T>(Lookup<T> x,int[] empty){return x.found||empty[0]>0;}",
            "if(Short<int>(Hit<int>(n),int[]())){n}else{0}", 7);
        Test(flags + "public bool FalseArm<T>(Lookup<T> x,int[] empty){return x.found&&empty[0]>0;}",
            "if(FalseArm<int>(Miss<int>(n),int[]())){0}else{n}", 7);

        // Keep distinct semantics when the two formal types happen to
        // close to the same storage type.
        Test(flags, "if(Read<bool>(Hit<bool>(false),true)){0}else{n}", 7);
        Test("public int[] SetKey<T>(T x,int[] a,int k){return ReplaceAt(a,0,k);}",
            "SetKey<Row>(Row(1,2),Append(int[](),3),n)[0]", 7);

        void Invalid(string body, string code = "GV2082")
        {
            var source = Client("n", body);
            var tree = SyntaxTree.ParseGiveText(source);
            Check(tree.Diagnostics.IsEmpty, "Invalid fixture syntax: " + body);
            var diagnostics = DataCompiler.BindGive(tree).Diagnostics;
            Check(diagnostics.Any(d => d.Code == code), body + " " + string.Join(" ", diagnostics));
            Reject(() => new GivePackage([source]), code);
            Reject(() => Image(body), code);
        }
        Invalid(lookup + "public T Bad<T>(Lookup<T> x){return x.found;}");
        Invalid(lookup + "public bool Bad<T>(Lookup<T> x){return x.value;}");
        Invalid(lookup + "public Lookup<T> Bad<T>(T x){return Lookup<T>(1,x);}");
        Invalid(lookup + "public Lookup<T> Bad<T>(T x){return Lookup<T>(x,true);}");
        Invalid(lookup + "public bool Bad<T>(Lookup<T> x){return !x.value;}");
        Invalid(lookup + "public bool Bad<T>(Lookup<T> x){return true||x.value;}");
        Invalid(lookup + "public bool Bad<T>(Lookup<T> x){return false&&1;}");
        Invalid(lookup + "public bool Bad<T>(Lookup<T> true){return true;}", "GV2085");
        Invalid("public record Fixed<T>{bool done;}", "GV2085");
        Invalid("public record Fixed<T>{bool[] flags;T value;}", "GV2085");
        Invalid("public int[] Bad<T>(int[] a){return a;}", "GV2085");
        Invalid("public int Bad<T>(int[] a){return Count(a);}", "GV2085");
        Invalid("public int[] Bad<T>(T[] xs){return xs;}");
        Invalid("public T[] Bad<T>(int[] xs){return xs;}");
        Invalid("public T Bad<T>(T x,int[] keys){return keys[0];}");
        Invalid("public int[] Bad<T>(T x,int[] keys){return Append(keys,x);}");
        Invalid("public int[] Bad<T>(T x,int[] keys){return ReplaceAt(keys,0,x);}");
        Invalid(keys + "public T[] Bad<T>(Rows<T> r){return Keys<T>(r);}");
        Invalid(keys + "public Rows<T> Bad<T>(T[] xs,int[] a){return Of<T>(xs,a);}");
        Test(lookup + "public T Bad<T>(T x){return if(true){x}else{x};}", "Bad<int>(n)", 7);
        Invalid(lookup + "public T Bad<T>(T x){return if(x){x}else{x};}");
        Invalid("public int[] Bad<T>(T x){return T[]();}");
        Test("public bool Bad<T>(T x,int[] xs){return false;}", "if(Bad<int>(n,int[]())){0}else{n}", 7);
        Invalid("public bool Bad<T>(T x,int[] xs){return x;}");
        Invalid("public int[] Bad<T>(T[] ys,int[] xs){return if(1<2){xs}else{ys};}");

        // Field layout is independent of ordinary Boolean expressions.
        Reject(() => Image("public record Pair<X,Y>{bool found;X a;Y b;}"), "GV2085");
        Test(lookup + "public T Bad<T>(T x){return if(!false){x}else{x};}", "Bad<int>(n)", 7);
        Invalid(lookup + "public T Bad<T>(T x){return if(!x){x}else{x};}");

        // Existing T[] predicates still need the retained package path.
        const string safe = flags + "public bool Safe<T>(Lookup<T> x,T[] a){return x.found||Count(a)>0;}";
        var predicate = Pack(safe);
        var predClient = Client("if(Safe<Row>(Hit<Row>(Row(n,1)),Row[]())){n}else{0}");
        Reject(() => predicate.Link(SyntaxTree.ParseGiveText(predClient)), "GV2114");
        Package(new GivePackage([predClient], modules: [predicate]), 7);

        // A client with a previously validated tree cannot retain access
        // after an otherwise identical pin hides the flag.
        var open = Pack(flags);
        var hidden = Pack(flags.Replace("bool found", "private bool found"));
        var direct = Client("if(Hit<int>(n).found){n}else{0}");
        var prior = new GivePackage([direct], modules: [open]);
        var tree = prior.SourceTree(direct.Path)!;
        Reject(() => GiveModule.Read(hidden.Write(), Pin(open.Write())), "pin");
        Reject(() => new GivePackage([direct], prior, modules: [hidden]), "GV2090");
        void Denied(SyntaxTree syntax, GiveModule module)
        {
            Reject(() =>
            {
                var binding = module.Link(syntax);
                if (!binding.Diagnostics.IsEmpty)
                    throw new InvalidDataException(string.Join("\n", binding.Diagnostics.Select(d => d.Code)));
            }, "GV2090");
        }
        Denied(tree, hidden);
        Scalar(open.Link(tree), 7);
        Package(prior, 7);
        var getter = Client("if(Found<int>(Hit<int>(n))){n}else{0}");
        Scalar(hidden.Link(SyntaxTree.ParseGiveText(getter)), 7);

        var keyPin = Pack(keys);
        var leak = Client($"{data}.keys[0]");
        Denied(SyntaxTree.ParseGiveText(leak), keyPin);
        Reject(() => new GivePackage([leak], modules: [keyPin]), "GV2090");
        var via = Client($"Keys<Row>({data})[0]");
        var before = new GivePackage([via], modules: [keyPin]);
        var revised = Pack(keys.Replace("return r.keys;", "return ReplaceAt(r.keys,0,17);"));
        var after = new GivePackage([via], before, modules: [revised]);
        Check(after.Model.Write().SequenceEqual(new GivePackage([via], modules: [revised]).Model.Write()), "Stale package model.");
        Package(after, 17);
        Package(before, 41);
        Scalar(revised.Link(before.SourceTree(via.Path)!), 17);

        // Only the result type in this wrapper is new. Its dependency's
        // private fields and the ordinary caller's array do not select v30.
        const string wrapper = "namespace Wrap;import Labels;" +
            "private int[] Forward<T>(Rows<T> r){return Keys<T>(r);}" +
            "public int Run(int n){return Forward<int>(Of<int>(Append(int[](),n),int[]()))[0];}";
        var wrapped = GiveModule.CreateWithImports("Wrap", [new SourceText(wrapper, "Wrap.gv")], [keyPin], new()).Write();
        Check(Schema(wrapped) == "give.module.v30", "Missing fixed result marker.");
        var dep = keyPin.Write();
        var pins = GiveModule.ReadMany([(wrapped, Pin(wrapped)), (dep, Pin(dep))], new());
        var client = new SourceText("namespace App;import Wrap;public int main(int n){return Run(n);}", "App.gv");
        Package(new GivePackage([client], modules: pins), 7);
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), pins), 7);
        var old = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wrapped).Replace("give.module.v30", "give.module.v22"));
        Reject(() => GiveModule.ReadMany([(old, Pin(old)), (dep, Pin(dep))], new()), "GV2126");

        Console.WriteLine($"PASS {checks} fixed storage checks");
    }
}
