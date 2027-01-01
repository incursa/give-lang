// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}

static SourceText File(string name, string text) => new(text, name + ".gv");
static SourceText Edit(SourceText source, string before, string after) =>
    source.Text.Contains(before, StringComparison.Ordinal) ? new(source.Text.Replace(before, after), source.Path) :
        throw new Exception($"Missing edit '{before}' in {source.Path}");
static GivePackage Build(ImmutableArray<SourceText> files, GivePackage? previous = null) =>
    new(files, previous, entries: ["App.Go"]);
static string Pin(GivePackage p) => Convert.ToHexStringLower(SHA256.HashData(p.Model.Write()));

static string[] Visible(GivePackage p, string path = "app.gv") => [.. p.VisibleFrom(path)
    .Select(d => d.Source.Path + "/" + (d.Declaration switch
    {
        FunctionSyntax f => f.Name.Text, TypeDeclarationSyntax t => t.Name.Text, _ => throw new Exception()
    })).Order(StringComparer.Ordinal)];

void Expect(GivePackage p, int n, object expected)
{
    byte[] bytes = p.Model.Write();
    var model = EntryPackage.Read(bytes);
    Check(model.Write().SequenceEqual(bytes), "Model replay changed bytes.");
    Check(model.Exports.SequenceEqual(["App.Go"]), "Unexpected entry.");
    var runner = new EntryRunner(model.Link(["App.Go"], [])["App.Go"], (_, _) => throw new Exception("Host call."));
    foreach (bool prepared in new[] { false, true })
    {
        object result;
        try { result = prepared ? runner.Run([n]) : runner.RunChecked([n]); }
        catch (Exception e) when (expected is Type) { result = e.GetType(); }
        Check(result.Equals(expected), $"Go({n}) got {result}, expected {expected}.");
    }
}

// Compare both runtime and source lookup. Unused edits can leave the entire
// emitted package identical while changing what is visible in an editor.
GivePackage Update(GivePackage old, ImmutableArray<SourceText> files)
{
    var warm = Build(files, old);
    var cold = Build(files);
    Check(warm.Model.Write().SequenceEqual(cold.Model.Write()), "Stale incremental package.");
    foreach (var file in files)
    {
        var tree = warm.SourceTree(file.Path);
        Check(tree != null && tree.Diagnostics.IsEmpty && tree.ToFullString() == file.Text &&
            tree.SourceText.Path == file.Path, $"Wrong syntax for {file.Path}.");
        Check(Visible(warm, file.Path).SequenceEqual(Visible(cold, file.Path)), $"Stale lookup in {file.Path}.");
    }
    return warm;
}

void Reject(Action attempt, string code, string? path = null, string? token = null)
{
    try { attempt(); }
    catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
    {
        if (path != null)
        {
            var detail = error.InnerException as GiveSourceError ?? throw new Exception("Missing source.", error);
            var span = detail.Issue.Span;
            Check(detail.Issue.Code == code && detail.File.Path == path &&
                (token == null || detail.File.Text.Substring(span.Start, span.Length) == token), error.Message);
        }
        checks++;
        return;
    }
    throw new Exception($"Expected rejection {code}.");
}
void RejectEdit(GivePackage old, ImmutableArray<SourceText> files, string code, string path, string? token = null)
{
    Reject(() => Build(files), code, path, token);
    Reject(() => Build(files, old), code, path, token);
}

const string header = "namespace App;import Data;";
static SourceText App(string expression, string imports = "") =>
    File("app", header + imports + "public int Go(int n){return " + expression + ";}");
var data = File("data", """
    namespace Data;
    public record Pair<E>{E first;E last;}
    public T Pick<T>(Pair<T> row){return row.first;}
    """);
var id = File("data", "namespace Data;public U Id<U>(U x){return x;}");
var box = File("data", "namespace Data;public record Box<T>{T x;}public T Unbox<T>(Box<T> b){return b.x;}");
var idle = App("n");
var app = App("Pick<int>(Pair<int>(n,n+1))");
var useBox = App("Unbox<int>(Box<int>(n))");
var useId = App("Id<int>(n)");

// Library parameter names do not reserve consumer declarations.
foreach (var (library, client, peer) in new[]
{
    (box, useBox, "private int b(int n){return n;}"),
    (box, useBox, "private record T{int n;}"),
    (id, idle, "private int x(int n){return n;}"),
    (id, useId, "private record x{int n;}")
})
{
    var baseline = Build([client, library]);
    Expect(Update(baseline, [client, library, File("peer", "namespace App;" + peer)]), 6, 6);
}

var original = Build([data, app]);
Expect(original, 6, 6);
Expect(original, int.MaxValue, int.MaxValue);
Check(Visible(original).SequenceEqual(["data.gv/Pair", "data.gv/Pick"]), "Library surface.");
Check(original.SourceTree("app.gv")!.Root.DescendantNodes().OfType<InvocationSyntax>()
    .Count(c => c.TypeArgument?.Text == "int") == 2, "Missing context-aware angles.");
Check(!DataCompiler.BindGive(original.SourceTree("app.gv")!).Diagnostics.IsEmpty, "Standalone inherited imports.");

Reject(() => new GivePackage([app, data], entries: ["Data.Pick"]), "inaccessible");
Reject(() => new GivePackage([app, data], entries: ["App.Pick_of_int"]), "inaccessible");
var reversed = Update(original, [app, data]);
Check(reversed.Rebound.IsEmpty && Pin(reversed) == Pin(original), "Order changed binding.");
var relocated = Update(reversed, [app, File("moved", "\n\n" + data.Text)]);
Check(Pin(relocated) == Pin(original) && relocated.SourceTree("data.gv") == null &&
    Visible(relocated).SequenceEqual(["moved.gv/Pair", "moved.gv/Pick"]), "Stale library path.");
foreach (var (source, declaration) in relocated.VisibleFrom("app.gv"))
{
    var name = declaration is FunctionSyntax fn ? fn.Name : ((TypeDeclarationSyntax)declaration).Name;
    Check(source.Text.IndexOf(name.Text, StringComparison.Ordinal) == name.Span.Start, "Relocation lost offset.");
}

var changed = Edit(data, "row.first", "row.last");
var updated = Update(original, [app, changed]);
Check(Pin(updated) != Pin(original) && updated.Rebound.Contains("App"), "Stale template body.");
Expect(updated, 6, 7);
Expect(updated, int.MaxValue, typeof(OverflowException));
Expect(original, 6, 6);
var projected = App("Pair<int>(n,0).first");
var projection = Build([projected, data]);
RejectEdit(projection, [projected, Edit(data, "first", "left")], "MS5100", "app.gv", "first");
RejectEdit(original, [app, Edit(data, "Pick", "Choose")], "MS2001", "app.gv");
RejectEdit(original, [app, Edit(data, "Pair", "Duo")], "MS2001", "app.gv");

// A complete role change has no ordinary signature in common with the old
// library. Check both stale positive and stale negative grammar decisions.
var ordinary = File("data", "namespace Data;public int Twice(int n){return n*2;}");
var twice = App("Twice(n)");
var active = Build([twice, ordinary]);
Expect(active, 6, 12);
RejectEdit(active, [twice, data], "MS5106", "app.gv", "Twice");
RejectEdit(original, [app, ordinary], "MS2001", "app.gv");
var quiet = Build([idle, ordinary]);
var open = Update(quiet, [idle, data]);
var expanded = Update(open, [idle, File("data", data.Text + "public W Echo<W>(W p){return p;}")]);
var shrunk = Update(expanded, [idle, id]);
var restored = Update(shrunk, [idle, ordinary]);
Check(Visible(expanded).Contains("data.gv/Echo") && Visible(shrunk).SequenceEqual(["data.gv/Id"]) &&
    Visible(restored).SequenceEqual(["data.gv/Twice"]), "Stale declarations.");
foreach (var snapshot in new[] { open, expanded, shrunk, restored })
    Check(snapshot.Model.Definitions.Length == 1 && Pin(snapshot) == Pin(quiet), "Unused template entered model.");
Expect(Update(restored, [id, useId]), 5, 5);
Expect(Update(original, [twice, ordinary]), 5, 10);
RejectEdit(open, [idle, data, File("more", "namespace Data;private int F(){return 1;}")], "GV2085", "data.gv");

// The definition must be valid even when the namespace is never imported.
var bare = File("app", "namespace App;public int Go(int n){return n;}");
RejectEdit(open, [bare, Edit(data, "row.first", "row.wrong")], "GV2082", "data.gv", "wrong");
RejectEdit(open, [idle, Edit(data, "E first", "int first")], "GV2082", "data.gv", "row.first");
RejectEdit(open, [idle, Edit(id, "return x;", "return Id<U>(x);")], "GV2083", "data.gv");
RejectEdit(open, [idle, Edit(data, "public T", "private T")], "GV2085", "data.gv");
RejectEdit(open, [idle, Edit(data, "public record", "internal record")], "GV2085", "data.gv");
RejectEdit(open, [idle, File("data", data.Text + "public int F(){return 1;}")], "GV2085", "data.gv");
RejectEdit(original, [app, Edit(data, "public", "private")], "MS2001", "app.gv");
RejectEdit(original, [app, data, File("peer", "namespace App;private int Pick(int n){return n;}")],
    "GV2086", "peer.gv", "Pick");
var both = App("n", "import Other;");
var other = File("other", "namespace Other;public U Pair<U>(U x){return x;}");
RejectEdit(open, [both, data, other], "GV2086", "other.gv", "Pair");
RejectEdit(open, [other, data, both], "GV2086", "other.gv", "Pair");
RejectEdit(open, [both, data, File("other", "namespace Other;public record Pair<Q>{Q second;}")],
    "GV2086", "other.gv", "Pair");
RejectEdit(open, [both, data, File("other", "namespace Other;public Q Pick<Q>(Q item){return item;}")],
    "GV2086", "other.gv", "Pick");

// Imports are namespace-wide in client files, never implicitly re-exported.
var importingPeer = File("peer", "namespace App;import Data;private int Helper(int n){return n;}");
var sibling = Edit(app, "import Data;", "");
var merged = Update(original, [sibling, data, importingPeer]);
Check(Pin(merged) == Pin(original), "Sibling import changed output.");
Expect(merged, 4, 4);
RejectEdit(merged, [sibling, data], "MS2001", "app.gv");
var wrapper = Edit(app, "namespace App;", "namespace Wrapper;");
var wrapped = File("app", "namespace App;import Wrapper;public int Go(int n){return GoIndirect(n);}");
var exposed = File("wrapper", wrapper.Text.Replace("Go(", "GoIndirect("));
var indirect = Build([wrapped, exposed, data]);
Expect(indirect, 6, 6);
Check(Visible(indirect).SequenceEqual(["wrapper.gv/GoIndirect"]), "Leaked transitive import.");
RejectEdit(indirect, [Edit(app, "import Data;", "import Wrapper;"), data, exposed], "MS2001", "app.gv");
var local = File("peer", """
    namespace App;
    private record Cell<Z>{Z v;}
    private Cell<int> Make(int n){return Cell<int>(n);}
    private int ReadCell(int n){return Make(n).v;}
    """);
var privateClient = App("Pick<int>(Pair<int>(ReadCell(n),0))");
var scoped = Build([privateClient, local, data]);
Expect(scoped, 8, 8);
Check(Visible(scoped).SequenceEqual(["data.gv/Pair", "data.gv/Pick", "peer.gv/ReadCell"]), "Peer privacy.");
RejectEdit(scoped, [App("Make(n).v"), local, data], "GV2084", "app.gv", "Make(n)");
RejectEdit(scoped, [App("Pick<Cell<int>>(Pair<Cell<int>>(Make(n),Make(n))).v"), local, data],
    "GV2084", "app.gv", "Cell<int>");
RejectEdit(scoped, [File("app", header + "public Pair<int> Go(int n){return Pair<int>(n,n);}"), data],
    "GV4011", "app.gv", "Pair<int>");

// Nested products from two independent libraries close in the consumer.
// Alias-looking local record names retain their own layouts and validators.
var cells = File("cells", box.Text.Replace("Data", "Cells"));
var deep = App("Unbox<Pair<int>>(Box<Pair<int>>(Pair<int>(n,1/0))).first", "import Cells;");
var nested = Build([cells, deep, data]);
Expect(nested, 12, 12);
var otherOrder = Edit(deep, "import Data;import Cells;", "import Cells;import Data;");
Check(Pin(Update(nested, [data, otherOrder, cells])) == Pin(nested), "Import order changed closure.");
foreach (string name in new[] { "uint", "string" })
{
    var alias = File("alias", $"namespace App;private record {name}{{int n;requires Valid;}}private bool Valid(int n){{return n>0;}}");
    var read = App($"Unbox<{name}>(Box<{name}>({name}(n))).n");
    var shadowed = Build([read, alias, box]);
    Expect(shadowed, 2, 2);
    Expect(shadowed, -1, typeof(ContractException));
    // Switching physical owners must also change the constructor contract,
    // even for a record named like a primitive.
    var imported = Update(shadowed, [Edit(read, "import Data;", "import Data;import Foreign;"), box,
        File("other", $"namespace Foreign;public record {name}{{int n;}}")]);
    Expect(imported, -1, -1);
    Expect(Update(imported, [read, alias, box]), -1, typeof(ContractException));
}

// Old dotted labels, opaque runtime labels and guessed layouts are not APIs.
var labelled = Build([useId, id, File("old", "namespace App.Id;public int of_int(int n){return 900;}")]);
Expect(labelled, 4, 4);
Check(!labelled.Model.Definitions.Any(d => d.Name == "App.Id.of_int"), "Old label collision.");
var lookalike = File("decoy", "namespace App;private int Id_of_int(int n){return 90;}");
Expect(Build([App("Id<int>(n)+Id_of_int(n)"), id, lookalike]), 4, 94);
RejectEdit(labelled, [App("Id<int>(n)+Id_of_int(n)"), id], "MS5106", "app.gv", "Id_of_int");
foreach (string fake in new[] { "G3_Box_int", "G3_Box_intResult" })
    RejectEdit(original, [App($"Unbox<int>(Box<int>(n))+{fake}(n).x"), box], "MS5106", "app.gv", fake);

// Replacing a validator's private dependency must affect both direct runtime
// calls and previously evaluated constants in a different namespace.
var rates = File("rates", """
    namespace Rates;
    private int Adjust(int n){return n+1;}
    public int Rate(int n){return Adjust(n);}
    """);
var prices = File("prices", """
    namespace Prices;import Data;import Rates;
    private bool Valid(int cents){return cents>0;}
    public record Money{int cents;requires Valid;}
    private int Hidden(int n){return Pick<int>(Pair<int>(Rate(n),1/0));}
    public int Quote(int n){return Hidden(n);}
    """);
var runtime = File("app", """
    namespace App;import Data;import Prices;
    private bool Valid(int cents){return true;}
    public int Go(int n){return Pick<int>(Pair<int>(Money(Quote(n)).cents,1/0));}
    """);
var staged = File("app", """
    namespace App;import Data;import Prices;
    private const int Cost=Pick<int>(Pair<int>(Money(Quote(6)).cents,1/0));
    public int Go(int n){return Cost;}
    """);
var live = Build([runtime, data, prices, rates]);
Expect(live, 6, 7);
Expect(live, -1, typeof(ContractException));
var cached = Build([data, staged, rates, prices]);
Expect(cached, 0, 7);
Check(cached.Model.Definitions.All(d => d.Name is "App.Go" or "App.Cost"), "Build-only dependency survived.");
var delta = Edit(rates, "n+1", "n+2");
var recosted = Update(cached, [delta, staged, data, prices]);
Check(recosted.Rebound.Contains("App"), "Transitive constant was reused.");
Expect(recosted, 0, 8);
Expect(Update(live, [delta, runtime, data, prices]), 6, 8);
var stricter = Edit(prices, "cents>0", "cents>9");
Expect(Update(live, [data, rates, runtime, stricter]), 6, typeof(ContractException));
RejectEdit(cached, [data, rates, staged, stricter], "GV2015", "app.gv");
RejectEdit(cached, [changed, rates, staged, prices], "GV2015", "app.gv");
Expect(cached, 0, 7);

// Pin checks precede all uses. Recomputing a hash cannot make inconsistent
// export metadata or an older schema valid.
static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
GiveModule Pack(string name, SourceText source)
{
    byte[] bytes = GiveModule.Create(name, [source]).Write();
    var result = GiveModule.Read(bytes, Hash(bytes));
    Check(bytes.SequenceEqual(result.Write()), "Module changed on read.");
    return result;
}
GivePackage Sealed(SourceText client, GiveModule module, GivePackage? previous = null) =>
    new([client], previous, modules: [module], entries: ["App.Go"]);
CheckPrivateTemplateImports();
// A private helper is local to its template file. The client and another
// template can use the same spelling without supplying an overload.
void CheckPrivateTemplateImports()
{
    var first = File("left", """
        namespace Left;
        public record Envelope<T>{private T Bucket;}
        private T Open<T>(Envelope<T> item){return item.Bucket;}
        private T Bucket<T>(T one,T two){return Open<T>(Envelope<T>(one));}
        public T LeftValue<T>(T one,T two){return Bucket<T>(one,two);}
        """);
    var last = File("right", """
        namespace Right;
        private T Bucket<T>(T one,T two){return two;}
        public T RightValue<T>(T one,T two){return Bucket<T>(one,two);}
        """);
    var consumer = File("app", """
        namespace App; import Left; import Right;
        private int Bucket(int x){return x+1;}
        private int GiveLocal1(int x){return x+2;}
        public int Go(int n){
            return GiveLocal1(Bucket(LeftValue(n,1/0))) + RightValue<int>(1/0,n);
        }
        """);
    var fresh = Build([first, consumer, last]);
    Expect(fresh, 5, 13);
    var lpin = Pack("Left", first);
    var rpin = Pack("Right", last);
    var closed = new GivePackage([consumer], modules: [rpin, lpin], entries: ["App.Go"]);
    var mixed = new GivePackage([consumer, last], modules: [lpin], entries: ["App.Go"]);
    foreach (var candidate in new[] { fresh, closed, mixed, Update(fresh, [last, first, consumer]) })
    {
        Expect(candidate, 5, 13);
        Check(Pin(candidate) == Pin(fresh), "Private helpers changed the package by binding path.");
        Check(candidate.VisibleFrom(consumer.Path).Select(d => d.Declaration switch
        {
            FunctionSyntax f => f.Name.Text,
            TypeDeclarationSyntax t => t.Name.Text,
            _ => throw new Exception()
        }).Order(StringComparer.Ordinal).SequenceEqual(["Envelope", "LeftValue", "RightValue"]),
            "A private helper escaped to source lookup.");
    }
    var edited = Edit(first, "Envelope<T>(one)", "Envelope<T>(two)");
    Expect(Update(fresh, [edited, consumer, last]), 5, typeof(DivideByZeroException));
    Expect(new GivePackage([consumer], closed, modules: [rpin, Pack("Left", edited)], entries: ["App.Go"]),
        5, typeof(DivideByZeroException));
    Expect(closed, 5, 13);
    var exposed = Edit(first, "private T Bucket<T>", "public T Bucket<T>");
    RejectEdit(fresh, [exposed, consumer, last], "GV2086", "app.gv", "Bucket");
    RejectEdit(fresh, [Edit(first, "item.Bucket", "item.missing"), consumer, last], "GV2082", "left.gv");
    var local = Edit(consumer, "int Bucket(int x){return x+1;}", "T Bucket<T>(T x){return x;}");
    Expect(Update(fresh, [local, first, last]), 5, 12);
    var asMain = Edit(consumer, "int Go(", "int main(");
    var direct = GiveModule.Link(SyntaxTree.ParseGiveText(asMain), [lpin, rpin]).Plan().Scalar!;
    Check(ScalarRunner.Run(direct, 5).Equals(13) && ScalarRunner.RunChecked(direct, 5).Equals(13),
        "Private helper failed on a scalar link.");
    var desk = File("desk", "namespace Desk;import Left;public int Read(int n){return LeftValue<int>(n,1/0);}");
    var dw = GiveModule.CreateWithImports("Desk", [desk], [lpin], new()).Write();
    var lw = lpin.Write();
    var pins = GiveModule.ReadMany([(dw, Hash(dw)), (lw, Hash(lw))], new());
    var client = File("app", """
        namespace App; import Desk;
        private int Bucket(int n){return n-1;}
        public int Go(int n){return Bucket(Read(n));}
        """);
    var model = new GivePackage([client], modules: pins, entries: ["App.Go"]);
    Expect(model, 5, 4);
    Check(Visible(model).Length == 1, "Transitive templates leaked.");
    var indirect = GiveModule.Link(SyntaxTree.ParseGiveText(Edit(client, "Go(", "main(")), pins).Plan().Scalar!;
    Check(ScalarRunner.Run(indirect, 5).Equals(4) && ScalarRunner.RunChecked(indirect, 5).Equals(4),
        "Private helper failed through a sealed importer.");
}

var module = Pack("Data", data);
var next = Pack("Data", changed);
var oldUnit = Pack("Data", ordinary);
byte[] image = module.Write();
string json = Encoding.UTF8.GetString(image);
Check(json.Contains("give.module.v12"), "Expected template module.");
Reject(() => GiveModule.Read(next.Write(), Hash(image)), "incorrect SHA-256");
foreach (string tamper in new[] { json.Replace("module.v12", "module.v11"),
    json.Replace("\"name\":\"Pick\"", "\"name\":\"Bad\""), json + " " })
{
    Check(tamper != json, "Ineffective test mutation.");
    byte[] bad = Encoding.UTF8.GetBytes(tamper);
    Reject(() => GiveModule.Read(bad, Hash(bad)), "does not match its source");
}
var forged = JsonSerializer.SerializeToUtf8Bytes(new
{
    schema = "give.module.v12", name = "Data",
    sources = new[] { "namespace Data;private const int Crash=1/0;public int F(){return Crash;}" }
});
Reject(() => GiveModule.Read(forged, Hash(forged)), "schema does not match");
Reject(() => GiveModule.Create("Data", [Edit(data, "row.first", "row.missing")]), "GV2082");
Reject(() => GiveModule.Create("Data", [Edit(data, "public", "private")]), "public");
Reject(() => GiveModule.Link(original.SourceTree("app.gv")!, [module]), "pure public main");
Reject(() => new GivePackage([data, app], modules: [module]), "sealed namespace");
Reject(() => new GivePackage([both], modules: [module, Pack("Other", other)]), "GV2086");
var frozen = Sealed(app, module, original);
Check(Pin(frozen) == Pin(original) && frozen.SourceTree("data.gv") == null &&
    frozen.SourceTree("Data[0].gv") == null && Visible(frozen).Length == 2, "Pinned source lookup.");
var resealed = Sealed(app, next, frozen);
Check(Pin(resealed) == Pin(updated) && Pin(Sealed(app, next)) == Pin(resealed), "Stale sealed body.");
Expect(resealed, 4, 5);
Expect(frozen, 4, 4);
Expect(Update(resealed, [app, data]), 4, 4);
var sealedQuiet = Sealed(idle, oldUnit, frozen);
var sealedOpen = Sealed(idle, module, sealedQuiet);
var sealedBack = Sealed(idle, oldUnit, sealedOpen);
Check(Visible(sealedOpen).Length == 2 && Visible(sealedBack).SequenceEqual(["Data[0].gv/Twice"]),
    "Stale pinned namespace role.");
Reject(() => Sealed(app, oldUnit, frozen), "MS2001", "app.gv");
Expect(Sealed(twice, oldUnit, sealedOpen), 4, 8);
Check(Pin(new GivePackage([deep], modules: [Pack("Cells", cells), module])) == Pin(nested), "Pinned nested closure.");
Check(Pin(new GivePackage([deep, data], modules: [Pack("Cells", cells)])) == Pin(nested), "Mixed nested closure.");

// Admission must be charged again on a warm snapshot. A comment with
// multibyte scalars makes character counts insufficient for this budget.
var padded = Edit(data, "namespace", "// " + new string('é', 512) + "\nnamespace");
var clients = ImmutableArray.Create(padded, idle, File("second", idle.Text.Replace("App;", "Second;")));
var shared = Build(clients);
int cap = clients.Sum(s => Encoding.UTF8.GetByteCount(s.Text));
foreach (var prior in new GivePackage?[] { null, shared })
    Reject(() => new GivePackage(clients, prior, budget: new(SourceBytes: cap)), "--source-bytes");

{
    // The editable file deliberately uses the sealed unit's synthetic path.
    var scalar = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(File("part", "int main(int n){return n;}"))).Scalar!;
    var routes = ScalarComposition.Create([new("part", scalar)], [new("External.Echo", ["part"])]);
    var collision = File("Data[0]", header + "import External;private const int K=Pick<int>(Pair<int>(4,6));public int Go(int n){return K;}");
    var instance = new GivePackage([collision], modules: [module], library: routes);
    Expect(instance, 6, 4);
    Check(instance.SourceTree(collision.Path)?.ToFullString() == collision.Text, "Wrong editable file.");
    Check(Visible(instance, collision.Path).Length == 2, "Suppressed pinned names.");
    Check(instance.ConstantAt(collision.Path, new(collision.Text.IndexOf("K=", StringComparison.Ordinal), 1))?.Number == 4,
        "Pinned name hid the editable constant.");
    Check(instance.ScalarImportsFrom(collision.Path).SequenceEqual(["External.Echo"]), "Lost scalar imports.");
    var duplicate = new GivePackage([collision, File("Data[0]", "namespace Elsewhere;public int F(){return 0;}")],
        modules: [module], library: routes, entries: ["App.Go"]);
    Check(duplicate.SourceTree(collision.Path) == null && !duplicate.VisibleFrom(collision.Path).Any() &&
        !duplicate.ScalarImportsFrom(collision.Path).Any() &&
        duplicate.ConstantAt(collision.Path, new(collision.Text.IndexOf("K=", StringComparison.Ordinal), 1)) == null,
        "Ambiguous editable path.");
}

int pageOption = Array.IndexOf(args, "--page");
if (pageOption >= 0)
{
    var page = File("Page", System.IO.File.ReadAllText(args[pageOption + 1]));
    var library = Pack("Give.Collections", page);
    var client = File("reader", """
        namespace App;import Give.Collections;
        public int Go(int n){
            var items=Page<int>(1,2,3,4,5,6,7,8);
            return At<int>(With<int>(items,2,90),n,-1);
        }
        """);
    var direct = Build([client, page]);
    var loaded = Sealed(client, library, direct);
    Check(Pin(loaded) == Pin(direct), "Sealed Page changed model.");
    for (int index = -1; index <= 8; index++)
        Expect(loaded, index, index is < 0 or >= 8 ? -1 : index == 2 ? 90 : index + 1);
    Console.WriteLine($"Page module {Hash(library.Write())}, application {Pin(loaded)}");
}
Console.WriteLine($"PASS {checks} generic import checks, application {Pin(original)}");
