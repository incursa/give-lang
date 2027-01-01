// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

if (args is ["--filter", "SemanticAudit"])
{
    SemanticAuditChecks.Run();
    return;
}

const string last = "T Last<T>(T[] xs,T seed){var result=seed;foreach(T item in xs){result=item;}return result;}";
const string first = "T First<T>(T[] xs,T seed){foreach(var item in xs){return item;}return seed;}";
const string copy = "T[] Copy<T>(T[] xs){var result=T[]();foreach(var item in xs){result=Append(result,item);}return result;}";
const string count = "int Size<T>(T[] xs){var result=0;foreach(T item in xs){result=result+1;}return result;}";
const string two = "Append(Append(int[](),n),n+3)";
int checks = 0;
void Check(bool ok, string error)
{
    if (!ok) throw new Exception(error);
    checks++;
}

void Test(string helper, string expression, object result, int visits, string locals = "")
{
    const string scope = "namespace App;";
    string kind = result switch { string => "string", bool => "bool", _ => "int" };
    string main = $"public {kind} main(int n){{return {expression};}}";
    var local = new SourceText(scope + locals + "private " + helper + main, "Local.gv");
    var binding = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(local));
    if (binding.Scalar is not { } scalar) throw new Exception(local.Text + "\n" + string.Join("\n", binding.Diagnostics));
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
    Check(plan.Write() == scalar.Write(), "Scalar round trip");
    Probe(o => ScalarRunner.RunChecked(plan, 9, default, o));
    Probe(o => ScalarRunner.Run(plan, 9, default, o));
    Run(new GivePackage([local]));

    var lib = new SourceText("namespace Lists;public " + helper, "Library.gv");
    var app = new SourceText(scope + "import Lists;" + locals + main, "App.gv");
    var direct = new GivePackage([lib, app]);
    Run(direct);
    var bytes = GiveModule.Create("Lists", [lib]).Write();
    var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    Check(module.Write().SequenceEqual(bytes), "Module round trip");
    Run(new GivePackage([app], modules: [module]));
    const string collisions = """
        private record T{int value;}
        private int xs(int x){return x;}
        private int alias(int x){return x;}
        private int result(int x){return x;}
        private int seed(int x){return x;}
        private int item(int x){return x;}
        """;
    var shadow = new SourceText(app.Text + collisions, app.Path);
    var incremental = new GivePackage([lib, shadow], direct);
    Run(incremental);
    Run(new GivePackage([shadow], modules: [module]));
    Check(incremental.Model.Write().SequenceEqual(new GivePackage([lib, shadow]).Model.Write()), "Stale import");

    void Run(GivePackage package)
    {
        var model = EntryPackage.Read(package.Model.Write());
        Check(package.Model.Write().SequenceEqual(model.Write()), "Package round trip");
        var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
        Probe(o => runner.RunChecked([9], default, o));
        Probe(o => runner.Run([9], default, o));
    }

    void Probe(Func<IterationOptions, object> run)
    {
        int seen = 0;
        var options = new IterationOptions(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; });
        object actual;
        try { actual = run(options); }
        catch (ArgumentOutOfRangeException) when (result is Type) { actual = typeof(ArgumentOutOfRangeException); }
        Check(actual.Equals(result) && seen == visits, $"{expression}: {actual} in {seen} visits");
        if (visits == 0) return;
        try { run(new(visits - 1)); }
        catch (IterationLimitException e) when (e.Limit == visits - 1) { checks++; return; }
        throw new Exception("Missing quota failure");
    }
}
const string any = "bool Any<T>(T[] xs){foreach(T item in xs){return true;}return false;}";
Test(any, $"Any<int>({two})", true, 1);
Test(any, "Any<int>(int[]())", false, 0);
Test(last, $"Last<int>({two},-1)", 12, 2);
Test(first, $"First<int>({two},-1)", 9, 1);
Test(last, "Last<int>(int[](),-1)", -1, 0);
Test(first, "First<int>(int[](),-1)", -1, 0);
Test(copy, $"Copy<int>({two})[1]", 12, 2);
Test(count, $"Size<int>({two})", 2, 2);
Test(last.Replace("var result", "T result"), $"Last<int>({two},-1)", 12, 2);
Test(copy.Replace("var result", "T[] result"), $"Copy<int>({two})[1]", 12, 2);
Test(first.Replace("var item", "T item"), $"First<int>({two},-1)", 9, 1);
const string row = "private record Row{int x;int y;}";
const string rows = "Append(Append(Row[](),Row(n,1)),Row(n+3,2))";
Test(last, $"Last<Row>({rows},Row(0,0)).x", 12, 2, row);
Test(first, $"First<Row>({rows},Row(0,0)).x", 9, 1, row);
Test(copy, $"Copy<Row>({rows})[1].y", 2, 2, row);
Test(last.Replace("var result", "T result"), $"Last<Row>({rows},Row(0,0)).x", 12, 2, row);
Test(copy.Replace("var result", "T[] result"), $"Copy<Row>({rows})[1].y", 2, 2, row);
// Each closed helper owns its annotations, even when another use closes
// the same declaration over a different storage layout in the same caller.
Test(last.Replace("var result", "T result"), $"Last<int>({two},0)+Last<Row>({rows},Row(0,0)).x", 24, 4, row);
Test(copy.Replace("var result", "T[] result"), $"Copy<Row>({rows})[1].x+Copy<int>({two})[0]", 21, 4, row);
Test(copy, $"Copy<int>({two})[2]", typeof(ArgumentOutOfRangeException), 2);
Test(last, """Last<string>(Append(string[](),"hello"),"none")""", "hello", 1);
Test(first.Replace("return seed", "return xs[0]"), "First<int>(int[](),0)", typeof(ArgumentOutOfRangeException), 0);
Test(first.Replace("return seed", "return xs[99]"), $"First<int>({two},0)", 9, 1);

// Both declaration orders use the same lexical binding rule. Appending to
// result cannot extend the input, even if both refer to the same initial array.
const string aliasLast = "T Last<T>(T[] xs,T seed){T result=seed;T[] alias=xs;foreach(T item in alias){result=item;}return result;}";
const string aliasFirst = "T First<T>(T[] xs,T seed){var alias=xs;foreach(T item in alias){return item;}return seed;}";
const string twice = "T[] Twice<T>(T[] xs){var alias=xs;T[] result=alias;foreach(var item in alias){result=Append(result,item);}return result;}";
Test(aliasLast, $"Last<int>({two},0)", 12, 2);
Test(aliasLast, "Last<int>(int[](),-1)", -1, 0);
Test(aliasLast.Replace("T[] alias", "var alias"), $"Last<Row>({rows},Row(0,0)).y", 2, 2, row);
Test(aliasFirst, $"First<int>({two},0)", 9, 1);
Test(aliasFirst.Replace("var alias", "T[] alias"), $"First<Row>({rows},Row(0,0)).y", 1, 1, row);
Test(aliasFirst, "First<int>(int[](),-1)", -1, 0);
Test(twice, $"Twice<int>({two})[3]", 12, 2);
Test(twice, $"Twice<Row>({rows})[2].x", 9, 2, row);
Test(twice.Replace("var alias", "T[] alias"), $"Twice<int>({two})[4]", typeof(ArgumentOutOfRangeException), 2);

// Lifted projected and block steps keep the concrete argument of Id<T>.
// A same-spelled private operation in the consumer must never replace Append.
const string operations = """
    namespace Lists;
    public T Id<T>(T x){return x;}
    public T[] One<T>(T value){return Append(T[](),value);}
    public T Last<T>(T[] xs,T seed){var a=seed;foreach(var x in xs){a=Id<T>(x);}return a;}
    public T First<T>(T[] xs,T seed){foreach(var x in xs){return Id<T>(x);}return seed;}
    public T[] Copy<T>(T[] xs){var a=T[]();foreach(var x in xs){a=Append(a,x);}return a;}
    """;
var source = new SourceText(operations, "Lists.gv");
var wire = GiveModule.Create("Lists", [source]).Write();
var lists = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
foreach (var call in new[] { "Last<int>(xs,0)", "First<int>(xs,0)", "Copy<int>(xs)[0]" })
{
    var consumer = new SourceText($$"""
        namespace App;import Lists;
        private int[] Append(int[] a,int x){return a;}
        public int main(int n){int[] xs=One<int>(n);return {{call}};}
        """, "App.gv");
    foreach (var package in new[] { new GivePackage([consumer, source]), new GivePackage([consumer], modules: [lists]) })
    {
        var runner = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
        Check(runner.Run([42]).Equals(42) && runner.RunChecked([42]).Equals(42), "Consumer captured " + call);
    }
}

// Invalid declarations must fail even with no specialization. Check the exact
// original token or expression in scalar mode and the public declaration path.
void Invalid(string helper, string token, string code = "GV2082")
{
    var file = new SourceText("namespace App;private " + helper + "public int main(int n){return n;}", "App.gv");
    var tree = SyntaxTree.ParseGiveText(file);
    Check(tree.Diagnostics.IsEmpty, "Unexpected parse errors in " + file.Text);
    var issues = DataCompiler.BindGive(tree).Diagnostics;
    Check(issues.Any(d => d.Code == code && file.Text.Substring(d.Span.Start, d.Span.Length) == token),
        $"Expected {code} at '{token}' in {helper}. Got {string.Join(",", issues)}");
    Reject(() => new GivePackage([file]), code);
    var lib = new SourceText("namespace Lists;public " + helper, "Lists.gv");
    Reject(() => GiveModule.Create("Lists", [lib]), code);
}

void Reject(Action build, string? code = null)
{
    try { build(); }
    catch (InvalidDataException ex) when (code == null || ex.Message.Contains(code, StringComparison.Ordinal))
    { checks++; return; }
    throw new Exception("Expected rejection " + code);
}

Invalid(last.Replace("T item", "int item"), "int");
Invalid(last.Replace("T item", "U item"), "U");
Invalid(last.Replace("in xs", "in seed"), "seed");
Invalid(last.Replace("T item", "T seed"), "seed");
Invalid(last.Replace("T item", "T result"), "result");
Invalid(last.Replace("T item", "T T"), "T");
Invalid(last.Replace("result=item", "item=seed"), "item");
Invalid(last.Replace("result=item", "seed=item"), "seed");
Invalid(last.Replace("result=item", "result=item+1"), "item");
Invalid(last.Replace("result=item", "result=item.value"), "value");
Invalid(last.Replace("result=item", "result=Unknown(item)"), "Unknown");
Invalid(last.Replace("result=item", "result=xs"), "xs");
Invalid(last.Replace("return result", "return item"), "item");
Invalid(last.Replace("var result=seed", "T result=1"), "T");
Invalid(last.Replace("var result", "int result"), "int");
Invalid(copy.Replace("var result", "T result"), "T");
Invalid(copy.Replace("var result=T[]()", "T[] result=xs[0]"), "T[]");
Invalid(copy.Replace("item", "Append"), "Append");
Invalid(first.Replace("return seed", "return item"), "item");
Invalid(first.Replace("return seed", "return 0"), "0");
Invalid(first.Replace("return seed;", ""), "First");
Invalid(first.Replace("return item", "return First<T>(xs,seed)"), "First", "GV2083");
Invalid(first.Replace("return item", "return First<int>(xs,seed)"), "First<int>(xs,seed)");
// Stable expressions are legal sources. Keep the independent visit
// quota and the one-too-small refusal in every closed execution.
Test(first.Replace("in xs", "in Append(xs,seed)"), $"First<int>({two},0)", 9, 1);
Test(first.Replace("in xs", "in Append(xs,seed)"), "First<int>(int[](),11)", 11, 1);
foreach (string grouped in new[] { "xs", "(xs)", "((xs))" })
{
    string loop = last.Replace("in xs", "in " + grouped).Replace("var result", "T result");
    Test(loop, $"Last<int>({two},0)", 12, 2);
    Test(loop, $"Last<Row>({rows},Row(0,0)).x", 12, 2, row);
    Test(loop, "Last<Row>(Row[](),Row(n,0)).x", 9, 0, row);
    Test(aliasLast.Replace("alias=xs", "alias=" + grouped).Replace("in alias", "in ((alias))"),
        $"Last<Row>({rows},Row(0,0)).y", 2, 2, row);
}
Invalid(count.Replace("result+1","item"), "item");
Invalid(count.Replace("var result", "T result"), "T");
Invalid("bool Test<T>(T[] xs,bool(int) predicate){foreach(T x in xs){return true;}return false;}", "Test");

Invalid(aliasLast.Replace("T[] alias", "T alias"), "T");
Invalid(aliasLast.Replace("T[] alias", "int[] alias"), "int[]");
// A declared alias uses the same annotation check as any other local.
// With an inferred alias, the type error is at the loop source.
Invalid(aliasLast.Replace("alias=xs", "alias=seed"), "T[]");
Invalid(aliasLast.Replace("alias=xs", "alias=result"), "T[]");
Invalid(aliasLast.Replace("T[] alias=xs", "var alias=seed"), "alias");
Invalid(aliasLast.Replace("T[] alias=xs", "var alias=result"), "alias");
Test(aliasLast.Replace("alias=xs", "alias=T[]()"), $"Last<int>({two},2)", 2, 0);
Test(aliasLast.Replace("alias=xs", "alias=Append(xs,seed)"), $"Last<int>({two},2)", 2, 3);
Test(aliasLast.Replace("in alias", "in xs"), $"Last<int>({two},2)", 12, 2);
Invalid(twice.Replace("in alias", "in ((result))"), "((result))");
Invalid(twice.Replace("in alias", "in Append(result,xs[0])"), "Append(result,xs[0])");
Invalid(last.Replace("in xs", "in (Append(xs,0))"), "0");
Invalid(aliasLast.Replace("alias", "xs"), "xs");
Invalid(aliasLast.Replace("alias", "result"), "result");
Invalid(aliasLast.Replace("alias", "item"), "item");
Invalid(aliasLast.Replace("alias", "T"), "T");
Invalid(aliasLast.Replace("result=seed", "result=alias[0]"), "alias");
Invalid(twice.Replace("result=Append", "alias=Append"), "alias");
Invalid(twice.Replace("result=Append", "xs=Append"), "xs");
Invalid(twice.Replace("in alias", "in result"), "result");
Invalid(aliasFirst.Replace("alias=xs", "alias=alias"), "alias");
Test(aliasFirst.Replace("alias=xs", "alias=xs;var extra=alias"), $"First<int>({two},0)", 9, 1);
Invalid(aliasFirst.Replace("alias=xs", "alias=xs;T extra=alias"), "T");
Invalid(aliasFirst.Replace("alias=xs", "alias=xs;alias=xs"), "alias");
Invalid(aliasFirst.Replace("return seed", "return item"), "item");
Invalid(aliasLast.Replace("foreach", "alias=xs;foreach"), "alias");
Invalid(aliasLast.Replace("return result", "alias=xs;return result"), "alias");
Invalid(aliasLast.Replace("result=item", "alias=xs;result=item"), "alias");
Invalid(aliasFirst.Replace("return item", "xs=alias;return item"), "xs");

var dormant = SyntaxTree.ParseGiveText(new SourceText("namespace App;private " + last +
    "public int main(int n){return n;}", "Dormant.gv"));
Check(DataCompiler.BindGive(dormant).Diagnostics.IsEmpty, "Dormant helper failed");
Check(!DataCompiler.BindGive(dormant, GiveTextMode.LegacyExpansion).Diagnostics.IsEmpty, "Legacy mode accepted array");
Check(!DataCompiler.BindGive(dormant, GiveTextMode.Inline, true).Diagnostics.IsEmpty, "Archived mode accepted array");

// Prior array template metadata captured by GenericPairModules.
var old = GiveModule.Create("Storage", [new SourceText(
    "namespace Storage;public record Shelf<T>{T[] items;}public int Size<T>(Shelf<T> s){return Count(s.items);}", "Unit.gv")]).Write();
const string oldPin = "7842d68d755d2faa84a453c988c169d2cbd58ec87ad57fa14bb610e8bcfed5fa";
Check(GiveModule.Read(old, oldPin).Write().SequenceEqual(old), "Prior generic array metadata changed");
Reject(() => GiveModule.Read(wire, oldPin));
Reject(() => new GivePackage([new SourceText("namespace App;public int main(){return First<int>(int[](),0);}", "App.gv")],
    modules: [lists]));
// A same-length edit changes only the array selected by the alias. Ensure
// neither incremental nor pinned imports reuse a previous binding by name.
var clientSource = new SourceText("""
    namespace App; import Lists;
    private int alias(int n){return n;}
    public int main(int n){return Pick<int>(Append(int[](),n),Append(int[](),n+1),0);}
    """, "Pick.gv");
var xs = new SourceText("""
    namespace Lists;
    public T Pick<T>(T[] xs,T[] ys,T seed){
        T[] alias=xs;
        T result=seed;
        foreach(T item in alias){result=item;}
        return result;
    }
    """, "Lists.gv");
var ys = new SourceText(xs.Text.Replace("alias=xs", "alias=ys"), xs.Path);
var initial = new GivePackage([xs, clientSource]);
var revised = new GivePackage([ys, clientSource], initial);
var before = GiveModule.Create("Lists", [xs]).Write();
var after = GiveModule.Create("Lists", [ys]).Write();
Reject(() => GiveModule.Read(after, Pin(before)));
var pinned = new GivePackage([clientSource], modules: [GiveModule.Read(after, Pin(after))]);
Check(revised.Model.Write().SequenceEqual(pinned.Model.Write()), "Stale incremental alias");
foreach (var (package, expected) in new[] { (initial, 9), (revised, 10), (pinned, 10), (initial, 9) })
{
    var runner = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception());
    Check(runner.Run([9]).Equals(expected) && runner.RunChecked([9]).Equals(expected), "Wrong array binding");
}

// Exercise the common source gates even for a declaration with no caller.
// Recompute the digest on each forged tag so only the version gate can reject it.
static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static byte[] Relabel(byte[] bytes, int before, int after) => Encoding.UTF8.GetBytes(
    Encoding.UTF8.GetString(bytes).Replace($"give.module.v{before}", $"give.module.v{after}", StringComparison.Ordinal));

var idle = new SourceText("namespace Idle;private " + aliasLast + "public int Keep(int n){return n;}", "Idle.gv");
var standalone = GiveModule.Create("Idle", [idle]).Write();
Check(GiveModule.Read(standalone, Pin(standalone)).Write().SequenceEqual(standalone), "Dormant alias replay");
foreach (int version in new[] { 14, 20, 21 })
{
    byte[] forged = Relabel(standalone, 23, version);
    Reject(() => GiveModule.Read(forged, Pin(forged)), "GV2123");
}
var baseModule = GiveModule.Create("Base", [new SourceText("namespace Base;public int Next(int n){return n+1;}", "Base.gv")]);
var via = new SourceText("namespace Via;import Base;private " + aliasLast +
    "public int ViaLast(int n){return Last<int>(Append(int[](),Next(n)),0);}", "Via.gv");
var packed = GiveModule.CreateWithImports("Via", [via], [baseModule], new()).Write();
var basis = baseModule.Write();
var reopened = GiveModule.ReadMany([(packed, Pin(packed)), (basis, Pin(basis))], new());
Check(reopened[0].Write().SequenceEqual(packed), "Dependency replay");
var client = new SourceText("namespace Client;import Via;public int main(int n){return ViaLast(n);}", "Client.gv");
var model = new GivePackage([client], modules: reopened).Model;
var linked = new EntryRunner(model.Link(["Client.main"], [])["Client.main"], (_, _) => throw new Exception());
Check(linked.Run([42]).Equals(43) && linked.RunChecked([42]).Equals(43), "Dependency changed alias result");
var forgedDependency = Relabel(packed, 24, 22);
Reject(() => GiveModule.ReadMany([(forgedDependency, Pin(forgedDependency)), (basis, Pin(basis))], new()), "GV2123");

TemplateLinkChecks.Run();
TemplatePartnerChecks.Run();
GenericProjectionChecks.Run();
GenericReturnChecks.Run();
PeerHelperChecks.Run();
PeerInferenceChecks.Run();
ConstantInferenceChecks.Run();
PeerArrayChecks.Run();
NestedFieldChecks.Run();
OpenNestedFieldChecks.Run();
FixedArgumentChecks.Run();
ProductArrayChecks.Run();
OpenProductArrayChecks.Run();
PrivateRecordModuleChecks.Run();
GuardedForeachChecks.Run();
FixedFieldChecks.Run();
UnaryPrivacyChecks.Run();
FixedStorageChecks.Run();
ScalarCaptureChecks.Run();
InferenceChecks.Run();
InferenceInfoChecks.Run();
SemanticAuditChecks.Run();
FrontendChecks.Run();
PairInferenceChecks.Run();
PairFieldInferenceChecks.Run();
PairAliasInferenceChecks.Run();
ExpressionEvidenceChecks.Run();
OrdinaryArgumentOwnerChecks.Run();
PrimitiveInferenceChecks.Run();
await InventoryChecks.Run();
Console.WriteLine($"PASS {checks} generic foreach checks");
