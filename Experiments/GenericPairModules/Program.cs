// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
void Reject(Action attempt, string? reason = null)
{
    try { attempt(); }
    catch (InvalidDataException e) when (reason == null || e.Message.Contains(reason, StringComparison.Ordinal))
    {
        checks++;
        return;
    }
    throw new Exception($"Missing rejection {reason} at check {checks + 1}.");
}
static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static SyntaxTree Tree(string text) => SyntaxTree.ParseGiveText(new(text, "Unit.gv"));
static GiveModule Restore(byte[] bytes) => GiveModule.Read(bytes, Pin(bytes));
static byte[] Change(byte[] bytes, Action<JsonNode> edit)
{
    var json = JsonNode.Parse(bytes)!;
    edit(json);
    return JsonSerializer.SerializeToUtf8Bytes(json);
}

const string tag = "give.module.v15";
const string owner = "Data.Products";
const string header = "namespace Data.Products;\r\n";
const string product = "public record Pair<Z /* first */, A>{Z key;A value;}\r\n";
const string helper = "public Y Pick<X, /* second */ Y>(Pair<X,Y> p){return p.value;}\r\n";
const string single = "public Q Echo<Q>(Q x){return x;}\r\n";
const string source = header + product + helper + single;
const string arrays = header + "public record Rows<K,V>{K[] keys; V[] values;}";
static GiveModule Pack(string text) => GiveModule.Create(owner, [new SourceText(text, "Unit.gv")]);

// Capture old pins independently of the v15 reader. Neither typeParameter
// nor the ordering of older fields changes on a round trip.
foreach (var (name, text, digest) in new[]
{
    ("Flat", "int Keep(int n){return n;}",
        "ed1567bae63bc1c38adb52b1d558773d4fbb5050f4de6eb0e379094d50232f90"),
    ("Old", "namespace Old;public int Keep(int n){return n;}",
        "fd4757410003e971ee1ca9c7f30b4446415ce216ddf2bbf364e3dca4b65449a8"),
    ("Hidden", "namespace Hidden;private T Pass<T>(T x){return x;}public int Keep(int n){return Pass<int>(n);}",
        "fdc1649b947a6c47d28ffdc8694af4cf55132e96872fe4d794fc913ca63da234"),
    ("Pure", "namespace Pure;public T Keep<T>(T x){return x;}",
        "3812b11f8a1487e4db00bf6bc57bc0409bfa4529fdf5966b442a1c0e5ea28b87"),
    ("Storage", "namespace Storage;public record Shelf<T>{T[] items;}public int Size<T>(Shelf<T> s){return Count(s.items);}",
        "7842d68d755d2faa84a453c988c169d2cbd58ec87ad57fa14bb610e8bcfed5fa"),
    ("Local", "namespace Local;public int Keep(int n){var a=int[]();return n;}",
        "edd8f36c09cb6afc77ce0eac981b15044549878674ab49e84850c826fd780325")
})
{
    var old = GiveModule.Create(name, Tree(text)).Write();
    Check(Pin(old) == digest && Restore(old).Write().SequenceEqual(old), name);
    Reject(() => Restore(Change(old, d => d["schema"] = tag)));
}

// Select the reader before evaluating a mislabeled library's ordinary constants.
byte[] Labeled(string label, string text) => JsonSerializer.SerializeToUtf8Bytes(
    new { schema = label, name = owner, sources = new[] { text } });
foreach (string body in new[] { "return Crash;", "var xs=int[]();return Crash;" })
{
    var ordinary = header + "private const int Crash=1/0;public int Run(){" + body + "}";
    Reject(() => Restore(Labeled(tag, ordinary)), "schema does not match");
}
foreach (string text in new[] { source, arrays })
foreach (int older in new[] { 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 })
    Reject(() => Restore(Labeled("give.module.v" + older, text)), "schema does not match");
const string privatePair = "private X Keep<X,Y>(X x,Y y){return x;}";
// A scoped private pair can sit behind an ordinary export. The public
// template reader must never accept it as an exported pair library.
foreach (string declarations in new[]
{
    privatePair + "public int KeepInt(int n){return n;}",
    "private record Pair<K,V>{K[] keys;V[] values;}public int Run(){return 0;}"
})
{
    var bytes = Pack(header + declarations).Write();
    var shape = JsonNode.Parse(bytes)!;
    Check((string?)shape["schema"] == "give.module.v33" && shape["types"]!.AsArray().Count == 0 &&
        shape["exports"]!.AsArray().Count == 1 && Restore(bytes).Write().SequenceEqual(bytes),
        "Unexpected public surface for a private pair.");
    Reject(() => Restore(Change(bytes, d => d["schema"] = tag)));
}
Reject(() => GiveModule.Create("Flat", Tree("X Keep<X,Y>(X x,Y y){return x;}")), "standalone");
var local = GiveModule.Create("Local", Tree("namespace Local;public int Keep(int n){return n;}"));
Reject(() => local.Link(Tree("namespace App;import Local;" + privatePair + "public int main(){return 0;}")),
    "Ambiguous imported declaration 'Keep'");
var flat = GiveModule.Create("Flat", Tree("int Keep(int n){return n;}"));
Reject(() => flat.Link(Tree("X Pick<X,Y>(X x,Y y){return x;}int main(){return 0;}")), "package");
Console.WriteLine($"PASS {checks} prior pins and pre-bind version guards");

var expected = JsonSerializer.SerializeToUtf8Bytes(new
{
    schema = tag, name = owner, sources = new[] { source },
    types = new[] { new { name = "Pair", typeParameters = new[] { "Z", "A" },
        fields = new[] { new { name = "key", type = "Z", isPrivate = false },
            new { name = "value", type = "A", isPrivate = false } } } },
    exports = new[]
    {
        new { name = "Pick", typeParameters = new[] { "X", "Y" }, result = "Y",
            parameters = new[] { new { name = "p", type = "Pair<X,Y>" } } },
        new { name = "Echo", typeParameters = new[] { "Q" }, result = "Q",
            parameters = new[] { new { name = "x", type = "Q" } } }
    }
});
var wire = Pack(source).Write();
Check(wire.SequenceEqual(expected), "Ordered pair metadata, original trivia or unary declaration changed.");
var module = Restore(wire);
Check(module.Name == owner && module.Write().SequenceEqual(wire) &&
    GiveModule.Create(owner, Tree(source)).Write().SequenceEqual(wire), "Round trip");
Check(GiveModule.Create(owner, [new SourceText(source, "Moved.gv")], new(0, 0, 0, 0)).Write().SequenceEqual(wire),
    "Location or build work changed template module.");
foreach (string text in new[] { header + product, arrays, header + "public Y Last<X,Y>(X a,Y b){return b;}" })
{
    byte[] image = Pack(text).Write();
    Check(JsonElement.Parse(image).GetProperty("schema").GetString() == tag &&
        Restore(image).Write().SequenceEqual(image), "An uncalled pair must require v15.");
    Reject(() => GiveModule.ReadMany(GiveTextMode.LegacyExpansion, [(image, Pin(image))], new()), "GV2085");
    for (int i = 1; i <= 14; ++i) Reject(() => Restore(Change(image, d => d["schema"] = "give.module.v" + i)));
}
Check(GiveModule.ReadMany([(wire, Pin(wire))], new(0, 0, 0, 0)).Single().Write().SequenceEqual(wire), "Batch replay");
Reject(() => GiveModule.Read(wire, Pin(wire).ToUpperInvariant()));
Reject(() => Restore([.. wire, (byte)' ']));
Reject(() => Restore(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Insert(1, "\"name\":\"Data.Products\","))));
Reject(() => Restore(Change(wire, d => d["schema"] = "give.module.v16")));
var moved = Pack(source.Replace("/* first */", "/* same binding */")).Write();
Check(Pin(moved) != Pin(wire) && Restore(moved).Write().SequenceEqual(moved), "Source trivia lost");
Reject(() => GiveModule.Read(moved, Pin(wire)), "pin");
foreach (Action<JsonNode> edit in new Action<JsonNode>[]
{
    d => d["name"] = "Other",
    d => d["sources"]![0] = source.Replace(owner, "Other"),
    d => d["sources"]!.AsArray().Clear(),
    d => d["sources"]![0] = source.Replace("return p.value", "return p.key"),
    d => d["sources"]![0] = source.Replace("return p.value", "return Missing(p)"),
    d => d["types"]![0]!["typeParameters"] = new JsonArray("A", "Z"),
    d => d["types"]![0]!["typeParameters"] = "Z,A",
    d => d["types"]![0]!["typeParameters"] = new JsonArray("Z", "A", "B"),
    d => d["types"]![0]!["fields"]![0]!["type"] = "A",
    d => d["types"]![0]!["fields"]![1]!["isPrivate"] = true,
    d => d["types"]![0]!["fields"]![1]!.AsObject().Remove("isPrivate"),
    d => d["types"]![0]!["name"] = "Other",
    d => d["exports"]![0]!["name"] = "First",
    d => d["exports"]![0]!["parameters"]![0]!["type"] = "Pair<Y,X>",
    d => d["exports"]![0]!["parameters"]![0]!["name"] = "arg",
    d => d["exports"]![0]!["result"] = "X",
    d => d["exports"]![0]!["typeParameters"] = new JsonArray("X", "X"),
    d => d["exports"]![0]!["typeParameters"] = new JsonArray("X"),
    d => d["exports"]![0]!["constraints"] = new JsonArray(),
    d => d["exports"]![1]!["typeParameter"] = "Q",
    d => d["exports"]![1]!.AsObject().Remove("typeParameters"),
    d => d["exports"]!.AsArray().RemoveAt(0),
    d => d["source"] = source
}) Reject(() => Restore(Change(wire, edit)));
foreach (string invalid in new[]
{
    source.Replace("Z /* first */, A", "Z,Z").Replace("A value", "Z value"),
    source.Replace("public record", "internal record"),
    source.Replace("public Y Pick", "internal Y Pick"),
    source.Replace("p.value", "p.key"),
    source.Replace("Pair<X,Y>", "Pair<Y,X>"),
    source.Replace("p.value", "Private(p)"),
    source + "public int Ordinary(int x){return x;}",
    source + "private const int Bad=1/0;",
    header + "import Other;" + product,
    header + "read int External();" + product,
    header + "public record Unary<T>{T v;}public X Bad<X,Y>(Unary<X,Y> p,X x){return x;}",
    header + "public record Two<X,Y>{X x;Y y;}public T Bad<T>(Two<T> p,T x){return x;}",
    header + "public record Single<T>{private private T item;}",
    header + "public record Single<T>{private T[][] items;}",
    header + "public record Triple<X,Y,Z>{X x;Y y;Z z;}"
}) Reject(() => Pack(invalid));
Reject(() => GiveModule.Create(owner, [new SourceText(header + product), new SourceText(header + single)]));

// A unary declaration beside a pair carries its access bit in the list
// representation. Replaying an old tag or a forged public field must fail.
foreach (string member in new[] { "T item", "T[] items" })
foreach (string prefix in new[] { header, header + product })
{
    var bytes = Pack(prefix + $"public record Single<T>{{private {member};}}").Write();
    Check(Restore(bytes).Write().SequenceEqual(bytes), "Private unary export");
    int index = prefix == header ? 0 : 1;
    var json = JsonNode.Parse(bytes)!;
    Check((string?)json["schema"] == "give.module.v29" &&
        (bool)json["types"]![index]!["fields"]![0]!["isPrivate"]!, "Private field label");
    Reject(() => Restore(Change(bytes, d => d["schema"] = prefix == header ? "give.module.v13" : tag)), "GV2126");
    Reject(() => Restore(Change(bytes, d => d["types"]![index]!["fields"]![0]!["isPrivate"] = false)));
}

// Parameter names are lexical. The second field of Pair<X,Y> has type Y,
// even if the record's own two parameters happen to be called Y and X.
const string reversed = header + "public record Pair<Y,X>{Y key;X value;}";
Reject(() => Pack(reversed + "public X Bad<X,Y>(Pair<X,Y> p){return p.value;}"));
Reject(() => Pack(reversed + "public Pair<X,Y> Bad<X,Y>(X x,Y y){return Pair<X,Y>(y,x);}"));
var renamed = Restore(Pack(reversed + helper).Write());
string Boundary(string x, string y) => header + $"public record Pair<{x},{y}>{{{x} key;{y} item;}}";
string left = new('Z', 200), right = new('A', 200);
var boundary = Pack(Boundary(left, right)).Write();
Check(Restore(boundary).Write().SequenceEqual(boundary), "Two independent identifier limits");
Reject(() => Pack(Boundary(left + "Z", right)));
Reject(() => Pack(Boundary(left, right + "A")));

var client = new SourceText("""
    namespace App;import Data.Products;
    private record X{int n;}
    private record Y{int n;}
    private int p(int x){return x;}
    public int Go(int n){return Pick<char,int>(Pair<char,int>('x',n));}
    """, "App.gv");
static GivePackage Build(SourceText consumer, GiveModule library, GivePackage? previous = null) =>
    new([consumer], previous, modules: [library], entries: ["App.Go"]);
void Expect(GivePackage package, int input, int expected)
{
    var model = EntryPackage.Read(package.Model.Write());
    Check(model.Exports is ["App.Go"] && model.Definitions.All(d => d.Name.StartsWith("App.", StringComparison.Ordinal)),
        "Open declaration published as a runtime producer.");
    var entry = model.Link(["App.Go"], [])["App.Go"];
    var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host."));
    Check(runner.RunChecked([input]).Equals(expected) && runner.Run([input]).Equals(expected), "Wrong specialization");
}

// Making one open helper private now needs explicit source features.
// Preserve the old reader's refusal on v15, even with a recomputed pin.
var privateSource = source.Replace("public Y Pick", "private Y Pick");
var privateImage = Pack(privateSource).Write();
var privatePin = Restore(privateImage);
var surface = JsonElement.Parse(privateImage);
Check(surface.GetProperty("schema").GetString() == "give.module.v49" &&
    surface.GetProperty("profile").GetString() == tag &&
    surface.GetProperty("features").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["privateTemplates"]) &&
    surface.GetProperty("exports").EnumerateArray().Select(x => x.GetProperty("name").GetString()).SequenceEqual(["Echo"]),
    "Private signature appeared in public surface.");
Reject(() => Restore(Change(wire, m => m["sources"]![0] = privateSource)), "GV2133");
Reject(() => Restore(Change(privateImage, m => m["features"]![0] = "genericStatements")), "GV2133");
Reject(() => Restore(Change(privateImage, m => m["exports"] = JsonNode.Parse(wire)!["exports"]!.DeepClone())));
Reject(() => Restore(Change(privateImage, m => m["sources"]![0] = source)), "GV2133");
Reject(() => Build(client, privatePin));
Reject(() => Build(new(client.Text.Replace("Pick<char,int>", "Pick"), "Hidden.gv"), privatePin));
Reject(() => Pack(privateSource.Replace("p.value", "p.key")), "GV2082");
var forwarded = privateSource + "public V Read<K,V>(Pair<K,V> a){return Pick<K,V>(a);}";
var readPin = Restore(Pack(forwarded).Write());
var readClient = new SourceText(client.Text.Replace("Pick<char,int>", "Read"), "App.gv");
Expect(Build(readClient, readPin), 88, 88);
Expect(Build(new(readClient.Text.Replace("Read(", "Read<char,int>("), "App.gv"), readPin), 88, 88);

// Check ordinary scalar helpers independently of the indexed collection.
// The caller defines every library-private name and a generated candidate.
// A concrete integer in a template keeps its width and its original
// position, even when the surviving type parameter has the same type.
foreach (var (type, literal) in new (string,string)[]
{
    ("byte", "(byte)255"), ("sbyte", "(sbyte)(-1)"), ("short", "(short)3"),
    ("ushort", "(ushort)5"), ("uint", "4294967295U"), ("long", "9223372036854775807L"),
    ("ulong", "18446744073709551615UL"), ("char", "'𐐷'"), ("bit", "(bit)1")
})
{
    var unit = header + product + helper +
        $"public Pair<{type},T> Mark<T>({type} key,T v){{return Pair<{type},T>(key,v);}}" +
        $"public T ReadMark<T>(Pair<{type},T> item){{return Pick<{type},T>(item);}}" +
        $"public Pair<T,{type}> FlipMark<T>(T tag,{type} value){{return Pair<T,{type}>(tag,value);}}" +
        $"public {type} ReadValue<T>(Pair<T,{type}> item){{return Pick<T,{type}>(item);}}";
    var blob = Pack(unit).Write();
    var lib = Restore(blob);
    Check(JsonElement.Parse(blob).GetProperty("features").EnumerateArray().Select(x => x.GetString())
        .SequenceEqual(["fixedWords"]), "Missing fixed scalar declaration on " + type);
    Reject(() => Restore(Change(blob, d => d["features"]![0] = "scalarHelpers")), "GV2133");
    var reader = new SourceText("namespace App;import Data.Products;public int Go(int n){" +
        $"var key={literal};var id=ReadValue(FlipMark(n,key));return ReadMark(Mark(id,n));" + "}", "App.gv");
    var exact = new SourceText(reader.Text.Replace("ReadValue(", "ReadValue<int>(")
        .Replace("FlipMark(", "FlipMark<int>(").Replace("Mark(id", "Mark<int>(id").Replace("ReadMark(", "ReadMark<int>("), "App.gv");
    var a = Build(reader, lib);
    var b = Build(exact, lib, a);
    var raw = new GivePackage([reader, new SourceText(unit,"Pair.gv")], entries:["App.Go"]);
    Expect(a, 18, 18);
    Check(a.Model.Write().SequenceEqual(b.Model.Write()) && a.Model.Write().SequenceEqual(raw.Model.Write()),
        "Fixed scalar slot changed on " + type);
    Reject(() => Pack(unit.Replace($"Pick<{type},T>(item)", $"Pick<T,{type}>(item)")), "GV2082");
}

const string tags = header + """
    public record Tagged<T>{private T value;private int code;}
    private int Delta(int n){return n+7;}
    private int Place(int n){return Delta(n);}
    public Tagged<T> Label<T>(T value,int n){return Tagged<T>(value,Place(n));}
    public int Code<T>(Tagged<T> row){return row.code;}
    """;
var tagSource = new SourceText(tags, "Tags.gv");
var tagClient = new SourceText("""
    namespace App;
    import Data.Products;
    private int Delta(int n){return n-20;}
    private int Place(int n){return n-30;}
    private int GiveLocal1(int n){return n-40;}
    public int Go(int n){return Code(Label(n,n))+Delta(n)+Place(n)+GiveLocal1(n);}
    """, "App.gv");
var taggedWire = Pack(tags).Write();
var tagged = Restore(taggedWire);
var tagDoc = JsonElement.Parse(taggedWire);
Check(tagDoc.GetProperty("features").EnumerateArray().Select(x => x.GetString())
    .SequenceEqual(["privateTemplates","scalarHelpers"]) &&
    tagDoc.GetProperty("exports").EnumerateArray().Select(x => x.GetProperty("name").GetString())
    .SequenceEqual(["Label","Code"]), "A private helper leaked from the template library.");
Reject(() => Restore(Change(taggedWire, doc => doc["features"]!.AsArray().RemoveAt(1))), "GV2133");
Reject(() => Restore(Change(taggedWire, doc => doc["features"]!.AsArray().RemoveAt(0))), "GV2133");
Reject(() => Restore(Change(privateImage, doc => doc["features"]!.AsArray().Add("scalarHelpers"))), "GV2133");
var tagApp = new GivePackage([tagSource, tagClient], entries: ["App.Go"]);
var tagFromPin = Build(tagClient, tagged, tagApp);
Check(tagApp.Model.Write().SequenceEqual(tagFromPin.Model.Write()), "Scalar helper depends on import form.");
Expect(tagApp, 25, 17);
Expect(tagFromPin, 25, 17);
var changedTags = Restore(Pack(tags.Replace("n+7","n+12")).Write());
var rebound = Build(tagClient, changedTags, tagFromPin);
Expect(rebound, 25, 22);
Expect(tagFromPin, 25, 17);
Expect(Build(tagClient, tagged, rebound), 25, 17);
var noTags = Build(new("namespace App;import Data.Products;public int Go(int n){return n;}"), tagged);
Check(noTags.Model.Definitions.Length == 1, "Unused scalar helper emitted a public body.");
var linkClient = Tree(tagClient.Text.Replace("int Go(int n)","int main(int n)"));
var linkedTags = tagged.Link(linkClient).Plan().Scalar!;
Check(ScalarRunner.RunChecked(linkedTags, 25) is 17 && ScalarRunner.Run(linkedTags, 25) is 17,
    "Scalar link captured a helper from another namespace.");
Reject(() => Build(new("namespace App;import Data.Products;public int Go(int n){return Place(n);}"), tagged));
Reject(() => new GivePackage([tagClient], modules: [tagged], entries: [owner + ".Place"]));
foreach (var bad in new[]
{
    tags.Replace("Place(n)", "Place(value)"),
    tags.Replace("Place(n)", "Place(n,n)"),
    tags.Replace("n+7", "Missing(n)"),
    tags.Replace("n+7", "Place(n)"),
    tags.Replace("n+7", "Code<int>(Label<int>(1,2))"),
    tags.Replace("n+7", "Echo(n)") + single,
    tags.Replace("n+7", "Echo(n)") + "private Q Echo<Q>(Q value){return value;}",
    tags.Replace("private int Delta", "public int Delta"),
    tags.Replace("private int Delta", "internal int Delta"),
    tags + "private const int Bad=1/0;",
    tags + "private int Later(int[] xs){return Count(xs);}",
    tags + "private int main(int n){return n;}",
    tags + "read int Rate(int n);"
})
{
    Reject(() => Pack(bad));
    Reject(() => new GivePackage([new SourceText(bad,"Tags.gv"), tagClient], entries: ["App.Go"]));
}

var fromSource = new GivePackage([new(source, "Pair.gv"), client], entries: ["App.Go"]);
var sealedPackage = Build(client, module, fromSource);
Check(sealedPackage.Model.Write().SequenceEqual(fromSource.Model.Write()), "Different pinned binding");
Expect(sealedPackage, 23, 23);
Expect(Build(client, renamed, sealedPackage), 24, 24);
Check(sealedPackage.SourceTree(owner + "[0].gv") == null && sealedPackage.VisibleFrom("App.gv").Count() == 3,
    "Wrong editable or imported surface");
Reject(() => new GivePackage([client, new(header + single, "Another.gv")], modules: [module]), "sealed namespace");
Reject(() => new GivePackage([client], modules: [module], entries: [owner + ".Pick"]));
Reject(() => Build(new(client.Text.Replace("import Data.Products;", ""), "Missing.gv"), module));
Reject(() => Build(new(client.Text.Replace("Pair<char,int>", "Pair<int,char>"), "Wrong.gv"), module));
Reject(() => Build(new(client.Text.Replace("Pick<char,int>", "Pick<int>"), "MissingArg.gv"), module));
var unused = module.Link(Tree("namespace App;import Data.Products;public int main(){return 1;}")).Plan().Scalar!;
Check(ScalarRunner.RunChecked(unused) is 1 && ScalarRunner.Run(unused) is 1, "Unused pair template changed main.");
var sameName = DataCompiler.AnalyzeGive(Tree("record Pair{int key;}Pair main(){return Pair(3);}")).Scalar!;
Check(sameName?.Output.StartsWith("record.Pair.", StringComparison.Ordinal) == true, "Missing local record");
Reject(() => module.DescribePart("App.Go", sameName!));

var other = GiveModule.Create("Other", Tree(source.Replace(owner, "Other")));
Reject(() => GiveModule.Read(other.Write(), Pin(wire)), "pin");
Reject(() => new GivePackage([client], modules: [other]));
Reject(() => new GivePackage([new(client.Text.Replace("import Data.Products;", "import Data.Products;import Other;"))],
    modules: [module, other]), "GV2086");
var quiet = Build(new("namespace App;import Data.Products;public int Go(int x){return x;}"), module);
Check(quiet.Model.Definitions.Length == 1, "Dormant template emitted a body.");
// A body-only change can add a transitive equality obligation while leaving
// every exported signature unchanged. Re-link even a warm consumer.
const string compareSource = header + """
    public V Choose<K,V>(K a,K b,V yes,V no){return yes;}
    public V Forward<K,V>(K a,K b,V yes,V no){return Choose<K,V>(a,b,yes,no);}
    """;
var open = Restore(Pack(compareSource).Write());
var nominal = new SourceText("""
    namespace App;import Data.Products;
    private record Label{int code;}
    public int Go(int n){return Forward<Label,int>(Label(n),Label(0),n,0);}
    """, "App.gv");
var oldPackage = Build(nominal, open);
Expect(oldPackage, 7, 7);
foreach (string op in new[] { "==", "!=" })
{
    var tightened = Restore(Pack(compareSource.Replace("return yes;", $"return if(a {op} b){{yes}}else{{no}};")).Write());
    Reject(() => GiveModule.Read(tightened.Write(), Pin(open.Write())), "pin");
    Reject(() => Build(nominal, tightened), "GV2089");
    Reject(() => Build(nominal, tightened, oldPackage), "GV2089");
    var numeric = new SourceText(nominal.Text.Replace("Label,int>(Label(n),Label(0)", "int,int>(n,0"), nominal.Path);
    Expect(Build(numeric, tightened), 7, op == "==" ? 0 : 7);
}
Expect(oldPackage, 7, 7);
Console.WriteLine($"PASS {checks} module checks, v15 {Pin(wire)}");

// Optional integration with the distribution's ordinary source library.
if (args is ["--dictionary", var path])
{
    var dictionary = new SourceText(File.ReadAllText(path), "Dictionary.gv");
    var image = GiveModule.Create("Collections", [dictionary]).Write();
    var library = Restore(image);
    var manifest = JsonElement.Parse(image);
    Check(manifest.GetProperty("schema").GetString() == tag, "A pair with arrays needs v15.");
    var record = manifest.GetProperty("types")[0];
    Check(record.GetProperty("typeParameters").EnumerateArray().Select(t => t.GetString()).SequenceEqual(["K", "V"]) &&
        record.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("type").GetString())
            .SequenceEqual(["K[]", "V[]"]), "Dictionary public metadata");
    Check(record.GetProperty("fields").EnumerateArray().All(f => f.GetProperty("isPrivate").GetBoolean()),
        "Private dictionary storage");
    Reject(() => Restore(Change(image, d => d["types"]![0]!["fields"]![0]!["isPrivate"] = false)));
    Reject(() => Restore(Change(image, d => d["schema"] = "give.module.v13")));
    Reject(() => Restore(Change(image, d => d["types"]![0]!["fields"]![1]!["type"] = "K[]")));
    Reject(() => Restore(Change(image, d => d["exports"]![0]!["typeParameters"] = new JsonArray("V", "K"))));
    var use = new SourceText("""
        namespace App;import Collections;
        private record K{int x;}
        private record V{int y;}
        public int Go(int n){
            var original = Add<char,int>(Empty<char,int>(), 'q', n);
            var changed = Replace<char,int>(original, 'q', n+1);
            var result = GetOr<char,int>(changed, 'q', -1);
            return result + ValueAt<char,int>(original, 0);
        }
        """, "App.gv");
    var sourceModel = new GivePackage([dictionary, use], entries: ["App.Go"]);
    var pinned = Build(use, library);
    Check(sourceModel.Model.Write().SequenceEqual(pinned.Model.Write()), "Sealed dictionary dispatch changed");
    Expect(pinned, 6, 13);
    foreach (var (type, literal) in new[] { ("int", "4"), ("string", "\"case\"") })
    {
        var edited = new SourceText(use.Text.Replace("char,int", type + ",int").Replace("'q'", literal), use.Path);
        Expect(Build(edited, library, pinned), 4, 9);
    }
    foreach (var expression in new[]
    {
        "Count(original.keys)", "original.values[0]",
        "Size<char,int>(Dictionary<char,int>(char[](),int[]()))"
    })
    {
        var bypass = new SourceText(use.Text.Replace("result + ValueAt<char,int>(original, 0)", expression), use.Path);
        Reject(() => Build(bypass, library, pinned), "GV2090");
        Reject(() => new GivePackage([dictionary, bypass], entries: ["App.Go"]), "GV2090");
    }
    // Close neither helper. The private representation check still applies
    // to open bodies, including from a similarly named namespace.
    foreach (string declaration in new[]
    {
        "private int Peek<K,V>(Dictionary<K,V> d){return Count(d.keys);}",
        "private Dictionary<K,V> Forge<K,V>(){return Dictionary<K,V>(K[](),V[]());}"
    })
    {
        var sibling = new SourceText("namespace Collections.Tools;import Collections;" +
            declaration + "public int Go(int n){return n;}", "Tools.gv");
        Reject(() => new GivePackage([sibling], modules: [library]), "GV2090");
        Reject(() => new GivePackage([sibling, dictionary]), "GV2090");
    }
    // A caller that was allowed to open a public version cannot carry that
    // privilege across an otherwise identical private replacement.
    var exposed = GiveModule.Create("Collections", [new SourceText(
        dictionary.Text.Replace("private K[]", "K[]").Replace("private V[]", "V[]"), dictionary.Path)]);
    Reject(() => GiveModule.Read(image, Pin(exposed.Write())), "pin");
    var inspector = new SourceText("""
        namespace App;import Collections;
        public int Go(int n){
            var d=Add<int,int>(Empty<int,int>(), 1, n);
            return d.values[0];
        }
        """, use.Path);
    var earlier = Build(inspector, exposed);
    Expect(earlier, 21, 21);
    Reject(() => Build(inspector, library, earlier), "GV2090");
    Expect(earlier, 42, 42);

    // The equality requirement is transitive through GetOr into Find. A
    // checked producer's nominal layout alone does not establish equality.
    var bad = new SourceText("""
        namespace App;import Collections;
        private record Label{int code;}
        public int Go(int n){return GetOr<Label,int>(Empty<Label,int>(),Label(n),0);}
        """, "App.gv");
    Reject(() => Build(bad, library, pinned), "GV2089");
    Reject(() => new GivePackage([bad, dictionary], entries: ["App.Go"]), "GV2089");
    Console.WriteLine($"PASS {checks} checks including Dictionary, v15 {Pin(image)}");
}
