// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static SourceText File(string path, string text) => new(text, path + ".gv");
void Reject(Action build, string code, string? file = null, string? token = null)
{
    try { build(); }
    catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
    {
        if (file != null)
        {
            var failure = error.InnerException as GiveSourceError ?? throw new Exception("Missing source issue.", error);
            var span = failure.Issue.Span;
            Check(failure.Issue.Code == code && failure.File.Path == file + ".gv" &&
                failure.File.Text.Substring(span.Start, span.Length) == token, error.Message);
        }
        checks++;
        return;
    }
    throw new Exception($"Expected {code}.");
}

void Expect(GivePackage package, int input, object expected, string entry = "Demo.Go")
{
    byte[] data = package.Model.Write();
    var restored = EntryPackage.Read(data);
    Check(data.SequenceEqual(restored.Write()), "Noncanonical round trip.");
    var runner = new EntryRunner(restored.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host call."));
    foreach (bool prepared in new[] { false, true })
    {
        object result;
        try { result = prepared ? runner.Run([input]) : runner.RunChecked([input]); }
        catch (Exception e) when (expected is Type) { result = e.GetType(); }
        if (result is PublishedRecord record)
        {
            Check(record.Fields.Count == 1 && record.Fields.ContainsKey("total"), "Private fields escaped.");
            result = record.Fields["total"];
        }
        Check(expected.Equals(result), $"{entry}({input}) expected {expected}, got {result}");
    }
}

const string head = "namespace Demo;";
const string box = "private record Box<T> { T item; }";
const string simple = "public int Go(int x){return Box<int>(x).item;}";
const string identity = "private U Id<U>(U x){return x;}";
var left = File("left", head + box + identity + """
    private const Box<int> K = Box<int>(1);
    private Box<int> Make(int x) {return Id<Box<int>>(Box<int>(x));}
    private int Unbox(Box<int> b) {return b.item;}
    private int Add(int n) {return Unbox(Make(n)) + K.item;}
    public int Go(int n) {return Add(Pick(n));}
    """);
var right = File("right", head + """
    private record Pair<U> { U first; U second; }
    private int Pick(int n) {return Pair<int>(n,1/0).first;}
    public record Answer { int total; }
    public Answer Quote(int n) {return Answer(Go(n));}
    """);
var app = new GivePackage([left, right], recordEntries: ["Demo.Quote"], entries: ["Demo.Go"]);
Expect(app, 4, 5);
Expect(app, int.MaxValue, typeof(OverflowException));
Expect(app, 8, 9, "Demo.Quote");
var reverse = new GivePackage([right, left], recordEntries: ["Demo.Quote"], entries: ["Demo.Go"]);
var moved = new GivePackage([File("m", left.Text), File("n", right.Text)], app,
    recordEntries: ["Demo.Quote"], entries: ["Demo.Go"]);
string pin = Pin(app.Model.Write());
Check(pin == Pin(reverse.Model.Write()) && pin == Pin(moved.Model.Write()), "Path or file-order dependent model.");
var edited = new GivePackage([File("right", right.Text.Replace("(n,1/0)", "(n+1,1/0)")), left],
    app, recordEntries: ["Demo.Quote"], entries: ["Demo.Go"]);
Check(Pin(edited.Model.Write()) != pin && edited.Rebound.SequenceEqual(["Demo"]), "Stale private product.");
Expect(edited, 4, 6);
Expect(app, 4, 5);

string[] Visible(GivePackage package, string file) => [.. package.VisibleFrom(file + ".gv")
    .Select(d => d.Declaration switch
    {
        FunctionSyntax f => f.Name.Text, TypeDeclarationSyntax t => t.Name.Text, _ => throw new Exception()
    })];
var visible = Visible(app, "right");
Check(visible.Contains("Go") && visible.Contains("Add") && !visible.Intersect(["Make", "Unbox", "K", "Box"]).Any(),
    "Closed signature or template offered to peer.");
Check(Visible(app, "left").Order().SequenceEqual(["Answer", "Pick", "Quote"]), "Peer lookup.");

void Peer(string source, string code, string token)
{
    var peer = File("peer", head + "private int Pick(int n){return n;}" + source);
    Reject(() => new GivePackage([peer, left]), code, "peer", token);
    Reject(() => new GivePackage([left, peer]), code, "peer", token);
}
Peer("private int Hidden(int x){var unused=Make(x);return x;}", "GV2084", "Make(x)");
Peer("private int Hidden(int x){return K.item;}", "GV2084", "K");
Peer("private const int Cost=Make(5).item;", "GV2084", "Make(5)");
Peer("private int Hidden(int n){var f=(int x)=>Make(x).item;return n;}", "GV2084", "Make(x)");
Peer("private int Hidden(int n) requires (Make(n).item>0){return n;}", "GV2084", "Make(n)");
Peer("private int Hidden(int n){return if(false){Make(n).item}else{n};}", "GV2084", "Make(n)");
Peer("private U Echo<U>(U Box){return Box;}", "GV2085", "Box");
Peer("private int Hidden(int x){return Box<int>(x).item;}", "MS2001", ">");
Peer("private U Echo<U>(U x){return x;}private int Hidden(int x){return Echo<Box<int>>(Make(x)).item;}",
    "GV2084", "Box<int>");
Peer("private int Hidden(int x){return G3_Box_int(x).item;}", "MS5106", "G3_Box_int");
Peer("private int Hidden(int Box){return Box;}", "MS5104", "Box");
Peer("private int Hidden(int n){var Box=(int a)=>a;return n;}", "MS5104", "Box");

var plain = File("plain", head + box + simple);
Reject(() => new GivePackage([plain, File("other", head + box)]), "GV2085");
Reject(() => new GivePackage([plain, File("hooks", head + "read int Read(int n);private int Other(){return 1;}")]),
    "GV2085", "plain", "Box");
var privateModule = GiveModule.Create("Demo", [left, right]).Write();
Check(privateModule.SequenceEqual(GiveModule.Create("Demo", [right, left]).Write()),
    "Order changed the private layout pin.");
var sealedDemo = GiveModule.Read(privateModule, Pin(privateModule));
var clientFile = File("client", "namespace Client;import Demo;public int main(int n){return Quote(n).total;}");
var imported = new GivePackage([clientFile], modules: [sealedDemo], entries: ["Client.main"]);
var fromSource = new GivePackage([clientFile, left, right], entries: ["Client.main"]);
Check(fromSource.Model.Write().SequenceEqual(imported.Model.Write()), "Private layouts changed across pack.");
Expect(imported, 4, 5, "Client.main");
Expect(imported, int.MaxValue, typeof(OverflowException), "Client.main");
foreach (string access in new[] { "public", "internal" })
foreach (string signature in new[] { "Box<int> Make(int x){return Box<int>(x);}", "int Unbox(Box<int> x){return x.item;}" })
    Reject(() => new GivePackage([File("bad", head + box + access + " " + signature), right]),
        "GV4011", "bad", "Box<int>");

// Ordinary records and their validators are bound in their declaring namespaces.
const string imports = "namespace Demo;import Prices;";
var prices = File("prices", """
    namespace Prices;
    private bool Valid(int cents){return cents>0;}
    public record Money{int cents; requires Valid;}
    public bool Positive(int n){return n>0;}
    internal int Local(int n){return n+7;}
    """);
var project = File("project", imports + box + """
    private bool Valid(int cents){return true;}
    public int Go(int n){return Box<int>(Money(n).cents).item;}
    """);
var projected = new GivePackage([project, prices]);
Expect(projected, 8, 8);
Expect(projected, -1, typeof(ContractException));
var revised = new GivePackage([project, File("prices", prices.Text.Replace("cents>0", "cents>10"))], projected);
Check(Pin(revised.Model.Write()) != Pin(projected.Model.Write()), "Stale private validator.");
Expect(revised, 8, typeof(ContractException));
var local = File("cost", head + box + """
    private record Cost{int cents; requires Positive;}
    public int Go(int n){return Box<Cost>(Cost(n)).item.cents;}
    """);
var importing = File("importing", imports + "private int Spare(int n){return n;}");
var required = new GivePackage([local, importing, prices]);
Expect(required, 9, 9);
Expect(required, 0, typeof(ContractException));
Check(Pin(required.Model.Write()) == Pin(new GivePackage([prices, importing, local]).Model.Write()), "Import order.");
var effects = File("effects", "namespace Prices;read int H(int n);public int Read(int n){return H(n);}");
var hidden = File("hidden", imports + box + simple +
    "private int Hidden(int n){return Box<int>(Read(n)).item;}");
Expect(new GivePackage([hidden, effects], entries: ["Demo.Go"]), 7, 7);
var active = File("hidden", hidden.Text.Replace("Box<int>(x).item", "Hidden(x)"));
var hostModel = new GivePackage([active, effects], entries: ["Demo.Go"]).Model;
var grant = new HostBinding(new("host.Prices.H", ["int"], "int", Effect.Read));
var route = EntryPackage.Read(hostModel.Write()).Link(["Demo.Go"], [grant])["Demo.Go"];
int reads = 0;
var readBox = new EntryRunner(route, (_, args) => { reads++; return (int)args.Single() + 1; });
Check(readBox.Run([7]).Equals(8) && readBox.RunChecked([7]).Equals(8) && reads == 2, "Box read helper");
Reject(() => new GivePackage([File("bad", imports + box + simple +
    "private int Hidden(int n){return Box<int>(Recover(Read(n),0)).item;}"), effects]), "GV4003", "bad", "Read(n)");
Reject(() => new GivePackage([File("bad", imports + box + simple +
    "private record Cost{int n;requires Valid;}private bool Valid(int n){return Read(n)>0;}"), effects]),
    "GV4003", "bad", "Valid");

// Foreign layouts have a different owner, including records hiding a builtin spelling.
foreach (string name in new[] { "Money", "uint", "string" })
{
    var record = File("record", $"namespace Prices;public record {name}{{int n;}}");
    var use = File("use", box + $"public int Go(int x){{return Box<{name}>({name}(x)).item.n;}}");
    var owner = GiveModule.Create("Prices", [record]);
    var caller = File("use", imports + use.Text);
    var direct = new GivePackage([caller, record]);
    var pinned = new GivePackage([caller], modules: [owner]);
    Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()), "Foreign box changed on import.");
    Expect(direct, 6, 6);
    Expect(pinned, 6, 6);
    Expect(new GivePackage([File("ok", head + use.Text), File("peer", head + $"private record {name}{{int n;}}")]), 6, 6);
}
Reject(() => new GivePackage([File("bad", imports + box + simple),
    File("name", "namespace Prices;public int Box(int n){return n;}")]), "GV2085", "bad", "Box");
Reject(() => new GivePackage([File("bad", imports + box + identity + simple),
    File("name", "namespace Prices;public int Id(int n){return n;}")]), "GV2085", "bad", "Id");
Reject(() => new GivePackage([File("bad", imports + box + identity + "public int Go(int n){return Id<uint>(n);}"),
    File("name", "namespace Prices;public record uint{int n;}")]), "MS5109", "bad", "Id<uint>(n)");
Reject(() => new GivePackage([File("bad", imports + box + identity + simple),
    File("name", "namespace Prices;public record x{int n;}")]), "GV2085", "bad", "x");
var protectedNames = new GivePackage([File("ok", imports + box + """
    public int Go(int n){return Box<int>(G3_Box_int(n)).item;}
    private string Echo(string s){return Box<string>(s).item;}
    """), File("names", """
    namespace Prices;
    public int G3_Box_int(int n){return n+1;}
    public int G3_Box_int_1Result(int n){return 0;}
    public int string(int n){return n;}
    """)]);
Expect(protectedNames, 1, 2);

// Scalar library layouts can only be projected. Their short names also
// occupy the namespace when a new private layout label is allocated.
var plan = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(File("part",
    "record G3_Box_int{int cents;} G3_Box_int main(int n){return G3_Box_int(n);}"))).Scalar
    ?? throw new Exception("Missing scalar provider.");
var scalar = ScalarComposition.Create([new("source", plan)], [new("Prices.Build", ["source"])]);
var client = File("client", imports + box + "public int Go(int n){return Box<int>(Build(n).cents).item;}");
Expect(new GivePackage([client], library: scalar), 31, 31);
Reject(() => new GivePackage([File("bad", imports + box +
    "public int Go(int n){return Box<G3_Box_int>(Build(n)).item.cents;}")], library: scalar),
    "GV2084", "bad", "G3_Box_int");

byte[] module = GiveModule.Create("Prices", [prices]).Write();
var library = GiveModule.Read(module, Pin(module));
Reject(() => GiveModule.Read(module, new string('0', 64)), "incorrect SHA-256");
var sealedApp = new GivePackage([project], modules: [library]);
Expect(sealedApp, 5, 5);
Expect(sealedApp, 0, typeof(ContractException));
var consumer = File("caller", imports + box + "public int Go(int n){return Box<int>(Local(n)).item;}");
Expect(new GivePackage([consumer, prices]), 2, 9);
Reject(() => new GivePackage([consumer], modules: [library]), "MS5106", "caller", "Local");
Check(!Visible(sealedApp, "project").Intersect(["Local", "Valid"]).Any(), "Pinned visibility.");
// The operations overlay specializes open signatures before declaring imports.
var rows = File("rows", imports + """
    private record Row<E>{E first;E second;}
    private U At<U>(Row<U> row,int i){return if(i==0){row.first}else{row.second};}
    private Row<U> Fill<U>(U x){return Row<U>(x,x);}
    private Row<int> Filled(int n){return Fill<int>(n);}
    private int Price(int n){return At<int>(Row<int>(Money(n).cents,1/0),0);}
    """);
var front = File("front", head + box + "public int Go(int n){return Box<int>(Price(n)).item;}");
var integrated = new GivePackage([rows, front, prices]);
Expect(integrated, 9, 9);
Expect(integrated, -1, typeof(ContractException));
Check(Pin(integrated.Model.Write()) == Pin(new GivePackage([prices, front, rows]).Model.Write()), "Operation pin.");
Check(!Visible(integrated, "front").Intersect(["Row", "At", "Fill", "Filled"]).Any(), "Peer operation.");
Reject(() => new GivePackage([prices, rows, File("bad", head + "public int Go(int n){return Filled(n).first;}")]),
    "GV2084", "bad", "Filled(n)");
Console.WriteLine($"PASS {checks} generic scope checks, pin {pin}");
