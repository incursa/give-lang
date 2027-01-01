// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
const string prefix = "namespace Test; public record Rows<X,Y>{ X[] keys; Y[] values; } ";
void Declaration(string name, string body, string? rejection = null)
{
    var source = new SourceText(prefix + body, "Test.gv");
    try
    {
        byte[] wire = GiveModule.Create("Test", [source]).Write();
        var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        if (rejection != null || !wire.SequenceEqual(module.Write()))
            throw new Exception($"Unexpected acceptance or changed bytes for {name}");
    }
    catch (InvalidDataException error) when (rejection != null &&
        error.Message.Contains(rejection, StringComparison.Ordinal)) { }
    checks++;
}

// Every declaration is checked without requiring a caller. Position, rather
// than the spelling of a variable in a record, determines the element type.
Declaration("early", "public int Find<K,V>(Rows<K,V> d,K k){for(var i=0;i<Count(d.keys);i++){if(d.keys[i]==k){return i;}}return -1;}");
Declaration("break", "public int Find<K,V>(Rows<K,V> d,K k){var n=-1;for(var i=0;i<Count(d.keys);i++){if(d.keys[i]==k){n=i;break;}}return n;}");
Declaration("last", "public int Find<K,V>(Rows<K,V> d,K k){var n=-1;for(var i=0;i<Count(d.keys);i++){n=if(d.keys[i]==k){i}else{n};}return n;}");
Declaration("empty", "public Rows<A,B> Empty<A,B>(){return Rows<A,B>(A[](),B[]());}");
Declaration("count", "public int Size<K,V>(Rows<K,V> d){return Count(d.keys);}");
Declaration("alpha", "public A First<A,B>(Rows<A,B> d){return d.keys[0];}");
Declaration("reverse", "public X Last<Y,X>(Rows<Y,X> d){return d.values[0];}");
Declaration("compare", "public bool Same<A,B>(Rows<A,B> d,A k){return d.keys[0]==k;}");
Declaration("first", "public bool Same<K,V>(K a,K b){return a!=b;}");
Declaration("second", "public bool Same<K,V>(V a,V b){return a==b;}");
Declaration("different variables", "public bool Wrong<K,V>(K a,V b){return a==b;}", "GV2082");
Declaration("different inequality", "public bool Wrong<K,V>(K a,V b){return a!=b;}", "GV2082");
Declaration("append", "public Rows<K,V> Wrong<K,V>(Rows<K,V> d,V v){return Rows<K,V>(Append(d.keys,v),d.values);}", "GV2082");
const string dormant = "public int Wrong<K,V>(Rows<K,V> d){var spare=1/0;return Count(d.keys);}";
Declaration("dormant", dormant);
Declaration("invalid dormant dividend", dormant.Replace("1/0", "d.keys[0]/0"), "GV2082");
Declaration("invalid dormant divisor", dormant.Replace("1/0", "1/true"), "GV2082");
Declaration("index", "public K Wrong<K,V>(Rows<K,V> d,K k){return d.values[0];}", "GV2082");
Declaration("result", "public V Wrong<K,V>(Rows<K,V> d,K k){return d.keys[0];}", "GV2082");
Declaration("constructor", "public Rows<K,V> Wrong<K,V>(Rows<K,V> d){return Rows<K,V>(d.values,d.keys);}", "GV2082");
Declaration("after statement", "public int Wrong<K,V>(Rows<K,V> d){var x=Count(d.values);return d.values[x];}", "GV2082");
Declaration("hidden return", "public int Wrong<K,V>(Rows<K,V> d){if(false){return d.values[0];}return 1;}", "GV2082");
Declaration("return after assignment", "public int Wrong<K,V>(Rows<K,V> d){var x=0;x=1;return d.keys[x];}", "GV2082");

Declaration("update loop index", "public K Wrong<K,V>(K a,V b){var t=a;for(var i=0;i<4;i++){i=1;t=a;}return t;}", "GV2082");
Declaration("capture reserved", "public K Wrong<K,V>(K a,V b){var Require=a;return Require;}", "GV2082");
Declaration("hide helper", "public K Wrong<K,V>(K a,V b){var Wrong=a;return Wrong;}", "GV2082");
Declaration("require array", "public K[] Wrong<K,V>(K a,V b){return Require(true,K[]());}", "GV2082");
Declaration("require record", "public Rows<K,V> Wrong<K,V>(K a,V b){return Require(true,Rows<K,V>(K[](),V[]()));}", "GV2082");
Declaration("block scope", "public K Pick<K,V>(K a,K b){var x=b;if(true){return x;}else{var y=a;return y;}}");

// Binding checks both initializers. Only a demanded division can fail at run time.
foreach (bool demanded in new[] { false, true })
{
    string body = demanded ? dormant.Replace("return Count(d.keys)", "return spare") : dormant;
    var source = new SourceText(prefix + body, "Test.gv");
    var bytes = GiveModule.Create("Test", [source]).Write();
    var packed = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    var client = new SourceText("namespace User;import Test;public int Main(int n){" +
        "return Wrong(Rows<int,bool>(Append(int[](),n),bool[]()));}", "User.gv");
    foreach (bool pinned in new[] { false, true })
    {
        var package = pinned ? new GivePackage([client], modules: [packed]) : new GivePackage([client, source]);
        var model = EntryPackage.Read(package.Model.Write());
        var runner = new EntryRunner(model.Link(["User.Main"], [])["User.Main"], (_, _) => throw new Exception());
        foreach (bool guided in new[] { false, true })
        {
            try
            {
                var count = guided ? runner.Run([7]) : runner.RunChecked([7]);
                if (demanded || !count.Equals(1)) throw new Exception("Incorrect demand for dormant division");
            }
            catch (DivideByZeroException) when (demanded) { }
            checks++;
        }
    }
}

// Compare both substitutions with the same concrete types. Moving an equality
// operation to the other variable must move its obligation through Relay.
foreach (string variable in new[] { "K", "V" })
{
    var source = new SourceText(prefix +
        $"public bool Check<K,V>(K a,V b){{return {(variable == "K" ? "a==a" : "b!=b")};}}" +
        "public bool Relay<A,B>(A a,B b){return Check<A,B>(a,b);}", "Test.gv");
    var bytes = GiveModule.Create("Test", [source]).Write();
    var packed = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    foreach (bool first in new[] { false, true })
    {
        bool comparable = (variable == "K") == first;
        var call = first ? "Relay<int,Row>(n,Row(n))" : "Relay<Row,int>(Row(n),n)";
        var client = new SourceText("namespace User;import Test;private record Row{int n;}" +
            $"public bool Main(int n){{return {call};}}", "User.gv");
        foreach (bool pinned in new[] { false, true })
        {
            try
            {
                _ = pinned ? new GivePackage([client], modules: [packed]) : new GivePackage([client, source]);
                if (!comparable) throw new Exception($"Missing equality obligation for {variable}");
            }
            catch (InvalidDataException e) when (!comparable && e.Message.Contains("GV2089", StringComparison.Ordinal)) { }
            checks++;
        }
    }
}
// A concrete condition keeps its own width, even in an unused template.
// The payload, independently, still imposes a scalar obligation on V.
const string guarded = "public V Choose<K,V>(K key,V item,long flag){return Require(flag,item);}";
Declaration("long condition", guarded);
foreach (string type in new[] { "bool", "int", "byte", "uint", "ulong" })
    Declaration(type + " condition", guarded.Replace("long flag", type + " flag"));
foreach (string type in new[] { "char", "bit", "K", "int[]" })
    Declaration(type + " is not a condition", guarded.Replace("long flag", type + " flag"), "GV2082");

{
    var source = new SourceText(prefix + guarded, "Test.gv");
    var bytes = GiveModule.Create("Test", [source]).Write();
    var packed = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    var client = new SourceText("namespace User;import Test;private record Row{int id;}" +
        "public int Main(long n){return Choose<Row,int>(Row(1),7,n);}", "User.gv");
    foreach (bool pinned in new[] { false, true })
    {
        var package = pinned ? new GivePackage([client], modules: [packed]) : new GivePackage([client, source]);
        var model = EntryPackage.Read(package.Model.Write());
        var runner = new EntryRunner(model.Link(["User.Main"], [])["User.Main"], (_, _) => throw new Exception());
        foreach (bool guided in new[] { false, true })
        foreach (long flag in new[] { 0L, 1L << 32, long.MinValue, long.MaxValue })
        {
            try
            {
                var value = guided ? runner.Run([flag]) : runner.RunChecked([flag]);
                if (flag == 0 || !value.Equals(7)) throw new Exception($"Wrong Require result for {flag}");
            }
            catch (ContractException) when (flag == 0) { }
            checks++;
        }
    }
}

var require = new SourceText(prefix +
    "public V Choose<K,V>(K key,V item){return Require(true,item);}" +
    "public B Forward<A,B>(A key,B item){return Choose<A,B>(key,item);}", "Test.gv");
foreach (var (argument, result) in new[] { ("int", "n"), ("bytes", "Utf8(\"ok\")"), ("Item", "Item(n)") })
{
    var client = new SourceText("namespace User;import Test;private record Item{int n;}" +
        $"public int Main(int n){{var x=Forward<char,{argument}>('a',{result});return n;}}", "User.gv");
    try
    {
        _ = new GivePackage([client, require]);
        if (argument == "Item") throw new Exception("Missed Require's scalar constraint");
    }
    catch (InvalidDataException e) when (argument == "Item" && e.Message.Contains("GV2084", StringComparison.Ordinal)) { }
    checks++;
}
Console.WriteLine($"PASS {checks} open pair checks");
Console.WriteLine($"PASS {RepresentationChecks.Run()} representation checks");
Console.WriteLine($"PASS {OrdinalChecks.Run()} ordinal public checks");
