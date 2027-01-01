// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FixedArgumentChecks
{
    // Small, self-contained version of the dictionary example. Only K is compared,
    // through a call from Add to Find. Both columns are private.
    private const string Library = """
        namespace Collections;
        public record Dictionary<K,V>{private K[] keys;private V[] values;}
        public Dictionary<K,V> Empty<K,V>(){return Dictionary<K,V>(K[](),V[]());}
        public int Find<K,V>(Dictionary<K,V> d,K key){
            var found=-1;
            for(var i=0;i<Count(d.keys);i++){
                if(d.keys[i]==key){found=i;break;}
            }
            return found;
        }
        public Dictionary<K,V> Add<K,V>(Dictionary<K,V> d,K key,V item){
            return if(Require(Find<K,V>(d,key)<0,true)){
                Dictionary<K,V>(Append(d.keys,key),Append(d.values,item))
            }else{d};
        }
        public V GetOr<K,V>(Dictionary<K,V> d,K key,V fallback){
            var i=Find<K,V>(d,key);
            return if(i<0){fallback}else{d.values[i]};
        }
        public int Size<K,V>(Dictionary<K,V> d){return Count(d.keys);}
        """;
    private const string Tariff = "private record Tariff<V>{Dictionary<string,V> charges;}";
    private const string Rate = "private Tariff<V> WithRate<V>(Tariff<V> data,string method,V rate){" +
        "return Tariff<V>(Add<string,V>(data.charges,method,rate));}";
    private const string Air = """
        var x=Tariff<int>(Empty<string,int>());
        var y=WithRate<int>(x,"air",7);
        return GetOr<string,int>(y.charges,"air",0);
        """;
    private const string Table = "private record Table<K>{Dictionary<K,int> counts;}";
    private const string Put = "private Table<K> Put<K>(Table<K> t,K key,int n){" +
        "return Table<K>(Add<K,int>(t.counts,key,n));}";
    private const string Ticket = "private record Ticket{int n;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
            ++checks;
        }
        void Reject(Action action, string code)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Expected " + code);
        }
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText App(string definitions, string body) =>
            new("namespace App;import Collections;" + definitions + "public int main(){" + body + "}", "App.gv");
        var lib = new SourceText(Library, "Collections.gv");
        var bytes = GiveModule.Create("Collections", [lib]).Write();
        var module = GiveModule.Read(bytes, Hash(bytes));

        void Result(GivePackage package)
        {
            var entry = EntryPackage.Read(package.Model.Write()).Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
            Check(runner.Run([]).Equals(7) && runner.RunChecked([]).Equals(7), "Wrong retained result.");
        }
        void Scalar(GiveBinding binding)
        {
            var result = binding.Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.Run(plan).Equals(7) && ScalarRunner.RunChecked(plan).Equals(7), "Wrong scalar result.");
        }
        GivePackage Compare(string declarations, string code)
        {
            var app = App(declarations, code);
            var source = new GivePackage([app, lib], entries: ["App.main"]);
            var pinned = new GivePackage([app], modules: [module]);
            Check(source.Model.Write().SequenceEqual(pinned.Model.Write()), "Pin changed compiled entry.");
            Result(pinned);
            Scalar(module.Link(SyntaxTree.ParseGiveText(app)));
            return pinned;
        }
        void Invalid(string declarations, string diagnostic, string code = "return 7;")
        {
            var app = App(declarations, code);
            Reject(() => new GivePackage([app, lib]), diagnostic);
            Reject(() => new GivePackage([app], modules: [module]), diagnostic);
            Check(module.Link(SyntaxTree.ParseGiveText(app)).Diagnostics.Any(d => d.Code == diagnostic),
                "Missing " + diagnostic + " for " + app.Text);
        }

        var original = Compare(Tariff + Rate, Air);
        Compare((Tariff + Rate).Replace("string", "text"), Air.Replace("string", "text"));
        Compare((Tariff + Rate).Replace("string", "bool"), Air.Replace("string", "bool").Replace("\"air\"", "true"));
        Compare((Tariff + Rate).Replace("string", "int"), Air.Replace("string", "int").Replace("\"air\"", "3"));
        foreach (var (kind, key) in new[] { ("int", "3"), ("string", "\"air\""), ("text", "\"air\""), ("bool", "true") })
            Compare(Table + Put, $"var x=Table<{kind}>(Empty<{kind},int>());var y=Put<{kind}>(x,{key},7);" +
                $"return GetOr<{kind},int>(y.counts,{key},0);");

        // A conversion used only on the fixed slot must be checked once
        // even in an uncalled helper. It imposes no conversion on the payload.
        const string convert = "private record Bound<A,B>{A k;B v;}" +
            "private int AsInt<A,B>(A k,B v){return (int)k;}" +
            "private int Read<T>(Bound<int,T> d){return AsInt<int,T>(d.k,d.v);}";
        Compare(Ticket + convert, "return Read(Bound<int,Ticket>(7,Ticket(0)));");
        foreach (string type in new[] { "text", "bool" })
            Invalid(convert.Replace("int,T", type + ",T"), "GV2091");

        // One helper can instantiate the same pair with different fixed
        // arguments at different call sites. Distinguish the site's slot.
        const string mixed = "private record Bound<K,V>{K k;V v;}" +
            "private V Read<K,V>(Bound<K,V> d){return d.v;}" +
            "private T Both<T>(T x){return Read<bool,T>(Bound<bool,T>(true," +
            "Read<string,T>(Bound<string,T>(\"label\",x))));}";
        Compare(mixed, "return Both(7);");
        Invalid(mixed.Replace("\"label\"", "true"), "GV2082");
        Invalid(mixed.Replace("\"label\"", "'a'"), "GV2082");

        // The free value is allowed to be a record. For a free key, storage alone
        // imposes no equality requirement, but even an unused call to Put does.
        Compare(Ticket + Tariff + Rate, """
            var x=Tariff<Ticket>(Empty<string,Ticket>());
            var y=WithRate<Ticket>(x,"air",Ticket(7));
            return GetOr<string,Ticket>(y.charges,"air",Ticket(0)).n;
            """);
        const string empty = "var x=Table<Ticket>(Empty<Ticket,int>());";
        Compare(Ticket + Table + Put, empty + "return Size<Ticket,int>(x.counts)+7;");
        Invalid(Ticket + Table + Put, "GV2089", empty + "var ignored=Put<Ticket>(x,Ticket(3),7);return 7;");
        Invalid(Ticket + Table + Put + "private Table<A> Forward<A>(Table<A> d,A k,int v){return Put<A>(d,k,v);}",
            "GV2089", empty + "var ignored=Forward(x,Ticket(3),7);return 7;");
        Invalid(Ticket + Table + Put + "private int Dead(){" + empty +
            "var ignored=Put<Ticket>(x,Ticket(3),7);return 0;}", "GV2089");

        const string putText = "var x=Table<int>(Empty<int,text>());var y=Put<int>(x,3,\"express\");" +
            "return Length(GetOr<int,text>(y.counts,3,\"\"));";
        Compare((Table + Put).Replace("K,int", "K,string").Replace("int n", "string n"), putText);
        Compare((Table + Put).Replace("K,int", "K,bool").Replace("int n", "bool n"),
            "var x=Table<int>(Empty<int,bool>());var y=Put<int>(x,3,true);" +
            "return if(GetOr<int,bool>(y.counts,3,false)){7}else{0};");

        // Empty storage also has to close the right pair without an element to inspect.
        Compare(Tariff + Rate + "private Tariff<V> Start<V>(){return Tariff<V>(Empty<string,V>());}",
            Air.Replace("Tariff<int>(Empty<string,int>())", "Start<int>()"));

        // Check both inferred sites on the unmodified token tape. Key aliases
        // normalize to text even if the explicit caller wrote string.
        var inferredBody = Air.Replace("WithRate<int>", "WithRate").Replace("GetOr<string,int>", "GetOr");
        var inferred = Compare(Tariff + Rate, inferredBody);
        var user = App(Tariff + Rate, inferredBody);
        var linked = module.Link(SyntaxTree.ParseGiveText(user));
        foreach (var (name, expected) in new[] { ("WithRate", "int"), ("GetOr", "text,int") })
        {
            var span = new TextSpan(user.Text.IndexOf(name + "(", StringComparison.Ordinal), name.Length);
            Check(inferred.InferredArgumentAt(user.Path, span) == expected &&
                linked.InferredArguments.GetValueOrDefault(span) == expected, "Wrong arguments for " + name);
        }
        Invalid(Tariff + Rate, "GV2084", inferredBody.Replace("\"air\",7", "3,7"));
        Invalid(Tariff + Rate, "GV2084", inferredBody.Replace("\"air\",7", "\"air\",true"));
        Invalid(Tariff + Rate + "private record string{int n;}", "GV2085");
        Compare(Tariff + Rate + "private int string(int n){return n;}", inferredBody);

        Compare(Tariff + "private string Key<V>(Tariff<V> x,string s){return s;}",
            "var x=Tariff<int>(Empty<text,int>());return Length(Key(x,\"express\"));");
        const string measure = "private int Measure<V>(Dictionary<string,V> d){return Size<string,V>(d);}";
        Compare(measure, "return Measure(Empty<text,bool>())+7;");
        Invalid(measure, "GV2084", "return Measure(Empty<int,bool>())+7;");
        const string get = "private V Get<V>(Dictionary<string,V> d,string k,V v){return GetOr<string,V>(d,k,v);}";
        Compare(get, "var x=Add(Empty<string,text>(),\"air\",\"express\");return Length(Get(x,\"air\",\"none\"));");
        Invalid(get, "GV2084", "var x=Add(Empty<int,int>(),3,7);return Get(x,\"air\",0);");

        foreach (string args in new[] { "V,V", "string,int", "string,W", "V", "Missing,V" })
            Invalid(Tariff.Replace("string,V", args), "GV2085");
        foreach (string args in new[] { "V,K", "K,K", "K,int" })
            Invalid($"private record Both<K,V>{{Dictionary<{args}> d;}}", "GV2085");
        Invalid(Tariff + Rate.Replace("Add<string,V>", "Add<int,V>"), "GV2082");
        Invalid(Tariff + Rate.Replace("Add<string,V>", "Add<V,string>"), "GV2082");
        const string expose = "private int Bad<V>(Tariff<V> d){return Count(d.charges.keys);}";
        Invalid(Tariff + expose, "GV2090");
        Invalid(Tariff + "private Tariff<V> Bad<V>(){return Tariff<V>(Dictionary<string,V>(string[](),V[]()));}",
            "GV2090");

        // Losing access to keys must invalidate a warm binding even when the
        // user file and module name have not changed.
        var visible = new SourceText(Library.Replace("private K[]", "K[]"), lib.Path);
        var publicBytes = GiveModule.Create("Collections", [visible]).Write();
        var open = GiveModule.Read(publicBytes, Hash(publicBytes));
        var inspect = App(Tariff + expose, "var x=Tariff<int>(Empty<string,int>());return 7+Bad<int>(x);");
        var before = new GivePackage([inspect], modules: [open]);
        Result(before);
        Reject(() => new GivePackage([inspect], before, modules: [module]), "GV2090");
        Reject(() => GiveModule.Read(bytes, Hash(publicBytes)), "pin");
        var changed = App(Table + Put, "var x=Table<int>(Empty<int,int>());return Size<int,int>(x.counts)+7;");
        var warm = new GivePackage([changed], original, modules: [module]);
        Check(warm.Model.Write().SequenceEqual(new GivePackage([changed], modules: [module]).Model.Write()),
            "Stale fixed argument after changing the free slot.");
        Result(original);

        var wrapper = new SourceText("namespace Shipping;import Collections;" + Tariff + Rate +
            "public int Charge(){" + Air + "}", "Shipping.gv");
        var wire = GiveModule.CreateWithImports("Shipping", [wrapper], [module], new()).Write();
        var old = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace("give.module.v34", "give.module.v32"));
        Reject(() => GiveModule.ReadMany([(old, Hash(old)), (bytes, Hash(bytes))], new()), "GV2128");
        var pins = GiveModule.ReadMany([(wire, Hash(wire)), (bytes, Hash(bytes))], new());
        var client = new SourceText("namespace App;import Shipping;private record string{int n;}" +
            "public int main(){return string(Charge()).n;}", "App.gv");
        Result(new GivePackage([client], modules: pins));
        Scalar(GiveModule.Link(SyntaxTree.ParseGiveText(client), pins));
        Console.WriteLine($"Fixed arguments passed {checks} checks.");
    }
}
