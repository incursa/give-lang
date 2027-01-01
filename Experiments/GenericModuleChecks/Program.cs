// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
    checks++;
}
void Reject(Action action, string? reason = null)
{
    try { action(); }
    catch (InvalidDataException error) when (reason == null || error.Message.Contains(reason, StringComparison.Ordinal))
    { checks++; return; }
    throw new Exception("Expected refusal " + reason);
}

const string name = "Study.Products";
const string header = "namespace Study.Products;\r\n";
const string box = "public record Box<V>{V item;}\r\n";
const string wrap = "public Box<T> Wrap<T>(T value){return Box<T>(value);}\r\n";
const string read = "public E Read<E>(Box<E> input){return input.item;}\r\n";
const string source = header + "// 😀 preserve this comment\r\n" + box + wrap + read;
const string id = "public T Id<T>(T x){return x;}";
const string v12 = "give.module.v12";
static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static SyntaxTree Tree(string text) => SyntaxTree.ParseGiveText(new(text, "File.gv"));
static GiveModule Pack(string text) => GiveModule.Create(name, [new SourceText(text, "File.gv")]);
static GiveModule Restore(byte[] bytes) => GiveModule.Read(bytes, Pin(bytes));
static byte[] Change(byte[] bytes, Action<JsonNode> edit)
{
    var doc = JsonNode.Parse(bytes)!;
    edit(doc);
    return JsonSerializer.SerializeToUtf8Bytes(doc);
}

var module = Pack(source);
byte[] wire = module.Write();
var loaded = Restore(wire);
Check(loaded.Name == name && wire.SequenceEqual(loaded.Write()), "Unstable module.");
Check(wire.SequenceEqual(GiveModule.Create(name, Tree(source)).Write()), "Syntax entry mismatch.");
Check(wire.SequenceEqual(GiveModule.Create(name, [new SourceText(source, "moved/Names.gv")], new(0, 0, 0, 0)).Write()),
    "Location or constant work leaked into template verification.");
var doc = JsonElement.Parse(wire);
Check(doc.GetProperty("schema").GetString() == v12 && doc.GetProperty("sources")[0].GetString() == source,
    "Lost exact source text.");
var product = doc.GetProperty("types")[0];
var exports = doc.GetProperty("exports");
Check(product.GetProperty("name").GetString() == "Box" && product.GetProperty("typeParameter").GetString() == "V" &&
    product.GetProperty("fields")[0].GetProperty("name").GetString() == "item" &&
    product.GetProperty("fields")[0].GetProperty("type").GetString() == "V", "Lost product metadata.");
Check(exports.GetArrayLength() == 2 && exports[0].GetProperty("name").GetString() == "Wrap" &&
    exports[0].GetProperty("typeParameter").GetString() == "T" && exports[0].GetProperty("result").GetString() == "Box<T>" &&
    exports[1].GetProperty("parameters")[0].GetProperty("type").GetString() == "Box<E>", "Lost helper metadata.");
Check(JsonElement.Parse(Restore(Pack(header + box).Write()).Write()).GetProperty("exports").GetArrayLength() == 0,
    "A product-only module must have no helper exports.");
Check(JsonElement.Parse(Restore(Pack(header + id).Write()).Write()).GetProperty("types").GetArrayLength() == 0,
    "Helper-only module rejected.");
var changed = Pack(source.Replace("return input.item;", "return (input.item);")).Write();
Reject(() => GiveModule.Read(changed, Pin(wire)));
Check(!changed.SequenceEqual(wire) && Restore(changed).Write().SequenceEqual(changed), "Stale source snapshot.");
Reject(() => GiveModule.Read(wire, Pin(wire).ToUpperInvariant()));
Reject(() => GiveModule.Create("Wrong.Name", [new SourceText(source)]));
Reject(() => GiveModule.Create(name, [new SourceText(header + box), new SourceText(header + id)]));
Reject(() => GiveModule.Create(name, System.Collections.Immutable.ImmutableArray<SourceText>.Empty));
Reject(() => GiveModule.Create(name, Tree("T Id<T>(T x){return x;}")));
Reject(() => Pack(header + "private T Id<T>(T x){return x;}"));
foreach (string extra in new[]{
    "internal record Other<T>{T value;}", "private T Same<T>(T x){return x;}",
    "public int Echo(int x){return x;}", "public const int K=1;", "public record Plain{int value;}",
    "public T Id<T>(T x){return x+x;}", "public T Id<T>(T x){return Unknown(x);}",
    "public T Id<T>(T x){return Id<T>(x);}", "public T Id<T>(T x){return ReadText(input.secret);}",
    "public T Id<T>(T x){return if(x){x}else{x};}", "public record Wrong<T>{int value;}",
    "public record Wrong<T>{T x; T x;}", "public T Id<T>(T x){return x;}" + id
}) Reject(() => Pack(header + box + extra));
Reject(() => Pack(header + "read int Fetch(int i);" + id));
Reject(() => Pack(header + "import External;" + box));
Reject(() => Pack(header + box + "public record Other<T>{T item;}public Box<T> Cast<T>(Other<T> x){return x;}"), "GV2082");
Reject(() => Pack(header + box + read.Replace("input.item", "input.wrong")), "GV2082");
Reject(() => Pack(header + box + "public T Missing<T>(T x){return Later<T>(x);}public U Later<U>(U y){return Missing<U>(y);}"), "GV2083");
// Validate each public name and bound variable before any specialization.
foreach (Func<string, string> declaration in new Func<string, string>[] {
    n=>$"public record {n}<T>{{T item;}}",
    n=>$"public record Box<{n}>{{{n} item;}}",
    n=>$"public T {n}<T>(T x){{return x;}}",
    n=>$"public {n} Id<{n}>({n} x){{return x;}}"
})
{
    string maximum = new string('A', 200);
    var boundary = Pack(header + declaration(maximum)).Write();
    Check(Restore(boundary).Write().SequenceEqual(boundary), "Rejected a 200-character open name.");
    Reject(() => Pack(header + declaration(maximum + "Z")), "GV2085");
}
string Surface(int count) => header + string.Concat(Enumerable.Range(0, count).Select(i => $"public T Id{i}<T>(T x){{return x;}}"));
Check(JsonElement.Parse(Pack(Surface(64)).Write()).GetProperty("exports").GetArrayLength() == 64, "Lost 64th declaration.");
Reject(() => Pack(Surface(65)));
Reject(() => Pack(header + id + "//" + new string('a', 1 << 20)));
Reject(() => Pack(header + id + "//\ud800"));
Reject(() => Restore(new byte[GiveModule.MaxBytes + 1]));

// A relabeled ordinary initializer must be refused before evaluation.
Reject(() => Restore(Change(wire, d => d["sources"]![0] = header + "public const int Bad=1/0;")), "schema");

// An updated hash alone cannot authorize inconsistent declarations or invalid bodies.
foreach (Action<JsonNode> edit in new Action<JsonNode>[] {
    d=>d["name"]="Other", d=>d["sources"]![0]=source.Replace("namespace Study.Products","namespace Other"),
    d=>d["sources"]![0]=source.Replace("input.item","input.wrong"),
    d=>d["sources"]!.AsArray().Clear(), d=>d["sources"]!.AsArray().Add(header+id),
    d=>d["types"]![0]!["name"]="Crate", d=>d["types"]![0]!["typeParameter"]="T",
    d=>d["types"]![0]!["fields"]![0]!["name"]="other", d=>d["types"]![0]!["fields"]![0]!["type"]="int",
    d=>d["exports"]![0]!["name"]="Create", d=>d["exports"]![1]!["typeParameter"]="T",
    d=>d["exports"]![0]!["result"]="V", d=>d["exports"]![0]!["parameters"]![0]!["type"]="int",
    d=>d["exports"]![1]!["parameters"]![0]!["name"]="other", d=>d["exports"]!.AsArray().Clear(),
    d=>d["types"]!.AsArray().Clear(), d=>d["hosts"]=new JsonArray(), d=>d["source"]=source,
    d=>d["schema"]="give.module.v13"
}) Reject(() => Restore(Change(wire, edit)));
Reject(() => Restore([.. wire, (byte)' ']));
Reject(() => Restore(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Insert(1, "\"schema\":\"give.module.v12\","))));
for (int n = 1; n <= 12; n++)
{
    string schema = "give.module.v" + n;
    if (n != 12) Reject(() => Restore(Change(wire, d => d["schema"] = schema)));
    Reject(() => Restore(Change(wire, d =>
    {
        d["schema"] = schema;
        d.AsObject().Remove("sources");
        d["source"] = source;
    })));
}

// Equivalent declarations do not grant a pin to a different namespace.
var other = GiveModule.Create("Other.Products", Tree(source.Replace(name, "Other.Products"))).Write();
Reject(() => GiveModule.Read(other, Pin(wire)));
Check(Restore(other).Name == "Other.Products", "Namespace changed during verification.");

// An open template does not confer origin on a concrete port with the same spelling.
var consumer = Tree("namespace Client; import Study.Products; public int main(){return 7;}");
var unused = loaded.Link(consumer).Plan().Scalar!;
Check(ScalarRunner.RunChecked(unused) is 7 && ScalarRunner.Run(unused) is 7, "Unused template changed main.");
Check(GiveModule.Link(consumer, [loaded]).Plan().Scalar!.Write() == unused.Write(), "Static template link differs.");
var local = DataCompiler.AnalyzeGive(Tree("record Box{int item;} Box main(){return Box(7);}")).Scalar!;
Check(local?.Output.StartsWith("record.Box.", StringComparison.Ordinal) == true, "Missing same-named concrete port.");
Reject(() => loaded.DescribePart("Concrete", local!));

const string oldSource = "namespace Old; private T Identity<T>(T value){return value;} public int Echo(int x){return Identity<int>(x);}";
var old = GiveModule.Create("Old", Tree(oldSource)).Write();
Check(Pin(old) == "d4863d3144ea74d4d33e9203de89d90c0e333d2a58c6f24b5051ccc56d7bc7ee", "Changed v11 pin.");
var oldModule = Restore(old);
var plan = oldModule.Link(Tree("namespace Demo; import Old; public int main(){return Echo(42);}")).Plan().Scalar!;
Check(ScalarRunner.RunChecked(plan) is 42 && ScalarRunner.Run(plan) is 42, "Changed v11 link.");
Reject(() => Restore(Change(old, d => d["schema"] = v12)));
var flat = GiveModule.Create("Old", Tree("int Echo(int x){return x;}")).Write();
Reject(() => Restore(Change(flat, d => d["schema"] = v12)));
Reject(() => GiveModule.Link(consumer, [oldModule, loaded]), "one import for each");
var both = Tree("namespace Client; import Study.Products; import Old;" +
    "public int main(){return Read<int>(Wrap<int>(Echo(42)));}");
var mixed = GiveModule.Link(both, [oldModule, loaded]).Plan().Scalar!;
Check(ScalarRunner.RunChecked(mixed) is 42 && ScalarRunner.Run(mixed) is 42, "Private helper beside an open template.");
var batch = GiveModule.ReadMany([(wire, Pin(wire)), (old, Pin(old))], new(0, 0, 0, 0));
Check(batch.Length == 2 && batch[0].Name == name && batch[1].Name == "Old", "Lost mixed batch order.");
Reject(() => GiveModule.ReadMany([(wire, Pin(wire)), (changed, Pin(wire))], new()));
Console.WriteLine($"PASS {checks} generic module checks");
