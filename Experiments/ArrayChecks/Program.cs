// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

if (args is ["--grouped-bounds"])
{
    BatchBounds.Run(Console.Out);
    NestedOrders.Run(Console.Out);
    return;
}

const string header = "namespace Example;\n";
const string unused = "public int main(int n){return n;}";
int checks = 0;
void Check(bool ok, string explanation)
{
    if (!ok) throw new Exception(explanation);
    checks++;
}

static SourceText Source(string code) => new(code, "Values.gv");
static SyntaxTree Tree(string code) => SyntaxTree.ParseGiveText(Source(code));
static GiveBinding Bind(string code, GiveConstantLimits? limits = null) =>
    DataCompiler.BindGive(Tree(code), GiveTextMode.Inline, false, limits ?? new());

void Refuse(Action invoke, string part)
{
    try { invoke(); }
    catch (InvalidDataException e) when (e.Message.Contains(part, StringComparison.Ordinal))
    {
        checks++;
        return;
    }
    throw new Exception("Expected " + part);
}

void Reject(string declarations, string reason, string? message = null)
{
    string code = header + declarations;
    var issues = Bind(code).Diagnostics;
    Check(issues.Any(d => d.Code == reason && (message == null || d.Message.Contains(message))),
        code + "\nMissing " + reason + " " + message + "\n" + string.Join("\n", issues));
    Refuse(() => _ = new GivePackage([Source(code)]), reason);
}

void Cases(string source, params (int Input, object Expected)[] tests)
{
    string code = header + source;
    var tree = Tree(code);
    Check(tree.Root.UsesArrays && tree.ToFullString() == code, "Original source syntax");
    var compiled = DataCompiler.AnalyzeGive(tree);
    if (compiled.Scalar is not { } program)
        throw new Exception(source + "\n" + string.Join("\n", compiled.Diagnostics));
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(program.Write()));
    Check(plan.Write() == program.Write(), "Scalar replay");
    var package = new GivePackage([Source(code)]).Model;
    var read = EntryPackage.Read(package.Write());
    Check(package.Write().SequenceEqual(read.Write()), "Retained replay");
    const string name = "Example.main";
    var runner = new EntryRunner(read.Link([name], [])[name], (_, _) => throw new Exception("No host"));
    foreach (var (input, expected) in tests)
    {
        Test(() => ScalarRunner.RunChecked(plan, input));
        Test(() => ScalarRunner.Run(plan, input));
        Test(() => runner.RunChecked([input]));
        Test(() => runner.Run([input]));
        void Test(Func<object> run)
        {
            object actual;
            try { actual = run(); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
            Check(actual.Equals(expected), $"{source}\n{input} gave {actual}, expected {expected}");
        }
    }
}

const string pair = """
    private const int[] Saved=Append(Append(int[](),9),4);
    private int[] Update(int[] original,int i){return ReplaceAt(original,i,20);}
    public int main(int n){
        var earlier=Saved;
        var later=Update(earlier,n);
        return earlier[0]*100 + later[0]*10 + later[^1];
    }
    """;
Cases(pair, (0,1104), (1,1010), (2,ScalarFailure.Bounds), (-1,ScalarFailure.Bounds),
    (int.MinValue,ScalarFailure.Bounds), (int.MaxValue,ScalarFailure.Bounds));

const string rows = """
    private record Money { int cents; string currency; requires Positive; }
    private bool Positive(int cents,string currency) { return cents>0; }
    private record Detail { Money price; bytes tag; lines notes; }
    private const Detail[] Catalog=Append(Detail[](), Detail(Money(23,"USD"),Utf8("ü"),SplitLines("red\nblue")));
    public int main(int n){
        var next=Append(Catalog,Detail(Money(n,"CAD"),Utf8("A"),SplitLines("new")));
        return Catalog[0].price.cents+next[1].price.cents+ByteAt(Catalog[^1].tag,0)+Count(next[0].notes);
    }
    """;
Cases(rows, (1,221), (99,319), (0,ScalarFailure.Contract), (-1,ScalarFailure.Contract),
    (int.MaxValue,ScalarFailure.Overflow));
Reject(rows.Replace("Money(23", "Money(0"), "GV2015", "Contract");
Reject(rows.Replace("Money(23", "Money(1/0"), "GV2015");
Reject(rows.Replace("Utf8(\"ü\")", "Utf8(if(1/0==0){\"A\"}else{\"B\"})"), "GV2015");
var good = new GivePackage([Source(header + rows)]);
var changed = header + rows.Replace("cents>0", "cents>22");
var again = new GivePackage([Source(changed)], previous:good);
Check(again.Model.Write().SequenceEqual(new GivePackage([Source(changed)]).Model.Write()), "Warm validator edit");
Refuse(() => _ = new GivePackage([Source(changed.Replace(">22", ">23"))], previous:again), "GV2015");
Check(new GivePackage([Source(header + rows)], previous:again).Model.Write().SequenceEqual(good.Model.Write()),
    "Restored validator");

Cases("""
    private const string[] Labels=Append(string[](),"blue");
    private text[] Alias(text[] a){return a;}
    public string main(int n){return Alias(Labels)[n];}
    """, (0,"blue"), (1,ScalarFailure.Bounds));
Cases("""
    private record Array_int { int c0; }
    private const int[] A=Append(int[](),6);
    private int Value(Array_int a){return a.c0;}
    public int main(int n){return Value(Array_int(n))+A[0];}
    """, (3,9));
Cases("""
    private const int[] Empty=int[]();
    public int main(int n){
        var apply=(int[] xs)=>xs[^1];
        return if(n==0){Count(Empty)}else{apply(Append(Empty,n))};
    }
    """, (0,0), (17,17), (-1,-1));
Cases("""
    private record Parts {int first; int lazy;}
    public int main(int n){
        var list=Append(Parts[](),Parts(7,1/0));
        return if(n==0){list[0].first}else{list[0].lazy};
    }
    """, (0,7), (1,ScalarFailure.DivisionByZero));
Reject("""
    private record Parts {int first; int lazy;}
    private const Parts[] All=Append(Parts[](),Parts(7,1/0));
    public int main(int n){return All[0].first;}
    """, "GV2015");
Cases("""
    private const int[] One=Append(int[](),1);
    public int main(int n){return if(n==0){One[0]}else{ReplaceAt(One,n,1/0)[0]};}
    """, (0,1), (1,ScalarFailure.DivisionByZero));

const string single = header + "private const int[] A=Append(int[](),42);public int main(int n){return A[n];}";
var binding = Bind(single, new(OutputBytes:48));
Check(binding.Diagnostics.IsEmpty && binding.Constants.Values.Single() is
    { ItemCount:1, Number:null, FieldCount:null, ByteLength:null }, "Logical array metadata");
foreach (var limits in new GiveConstantLimits[] { new(OutputBytes:47), new(Slots:0), new(DataBytes:0) })
{
    var failed = Bind(single, limits);
    Check(failed.Diagnostics.Any(d => d.Code == "GV2080") && failed.Constants.IsEmpty, "Failed quotas publish no facts");
    Refuse(() => _ = new GivePackage([Source(single)], budget:new() { Constants = limits }), "GV2080");
}
Check(!DataCompiler.BindGive(Tree(single), GiveTextMode.Inline, true).Diagnostics.IsEmpty, "Old replay");
Check(!DataCompiler.BindGive(Tree(single), GiveTextMode.LegacyExpansion).Diagnostics.IsEmpty, "Legacy text");
Refuse(() => _ = new GivePackage(GiveTextMode.LegacyExpansion, [Source(single)]), "GV2085");
var dormant = header + "private int Closed(){var unused=int[]();return 0;}public int Same(int n){return n;}";
var wire = GiveModule.Create("Example", Tree(dormant)).Write();
var pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(wire));
Refuse(() => GiveModule.ReadMany(GiveTextMode.LegacyExpansion, [(wire,pin)], new()), "GV2085");
var pinned = GiveModule.Read(wire, pin);
Refuse(() => _ = new GivePackage(GiveTextMode.LegacyExpansion,
    [Source("namespace Caller;public int Go(int n){return n;}")], modules:[pinned]), "GV2085");

foreach (string bare in new[] { "int[] main(int n){return int[]();}", "int main(int[] xs){return Count(xs);}" })
    Check(Bind(bare).Diagnostics.Any(d => d.Code == "GV4011"), "A headerless application cannot expose raw storage");
Refuse(() => _ = new GivePackage([Source(header+"public int[] main(int n){return int[]();}")]), "An owned array cannot cross");
Reject("public int[] main(int n){return int[]();}", "GV4011");
Reject("public int main(int[] a){return Count(a);}", "GV4011");
Reject("private int[] Bad(){return 1;}" + unused, "MS5109", "Expected int[]");
Reject("public int main(int n){return int[]()+n;}", "MS5108", "int[]");
Reject("public int main(int n){return Append(int[](),true)[0];}", "MS5108");
Reject("public int main(int n){return ReplaceAt(int[](),true,n)[0];}", "GV2032");
Reject("public int main(int n){return Count(int[](n));}", "MS2005");
Reject("public int main(int n){var x=int[]().c0;return n;}", "MS5100");
Cases("private record Bag { int[] items; } public int main(int n){return Count(Bag[]());}", (0, 0));
Reject("private record Bag { Bag[] items; } public int main(int n){return Count(Bag[]());}", "GV2087");
Reject("private record Node { Node next; }public int main(int n){return Count(Node[]());}", "GV2087");
Reject("public int main(int n){var xs=int[]();xs[0]=n;return 1;}", "GV2075", "ReplaceAt");
Reject("private record Bag {int[] items;}public int main(int n){var b=Bag(int[]());b.items[0]=n;return 1;}",
    "GV2075", "ReplaceAt");
Reject("private const int[] Values=ReplaceAt(int[](),0,1);" + unused,"GV2015");
Reject("private const int[] Values=Append(int[](),1/0);" + unused,"GV2015");
Reject("public int main(int n){return Count(Array_int(Utf8(\"fake\")))+Count(int[]());}", "MS5106");
Reject("private T[] Bad<T>(T[] a){return Append(a,1);}" + unused, "GV2082");

const string shadow = "private int[] Append(int[] a,int n){return a;}";
Cases(shadow + "public int main(int n){return Count(Append(int[](),n));}", (1,0));
Reject(shadow + "private T[] Put<T>(T[] xs,T v){return Append(xs,v);}" + unused, "GV2082", "shadowed");
const string sealedSource = "namespace Library;public T[] Put<T>(T[] xs,T v){return Append(xs,v);}";
var client = Source("namespace Example;import Library;" + shadow +
    "public int main(int n){return Count(Put<int>(int[](),n));}");
var fromSource = new GivePackage([client, new(sealedSource, "Library.gv")]).Model;
var imported = GiveModule.Create("Library", Tree(sealedSource));
var fromPin = new GivePackage([client], modules:[imported]).Model;
Check(fromPin.Write().SequenceEqual(fromSource.Write()), "Importer cannot capture template operations");
var lookup = new EntryRunner(fromPin.Link(["Example.main"], [])["Example.main"], (_, _) => throw new Exception());
Check((int)lookup.RunChecked([23]) == 1, "Template resolves at the library");
foreach (string prefix in new[] { "", "record Array_int {int i;}" })
{
    var facts = Bind(prefix + "int main(int n){var a=Append(int[](),n);var x=a[^1];var b=Attempt(a);return x;}");
    Check(facts.Diagnostics.IsEmpty && facts.IndexTypes.Count == 2 && facts.IndexTypes.Values.All(t => t == "int[]"),
        "Array receiver classifications are distinct from byte reads");
    Check(facts.LocalTypes.Values.Contains("Result<int[]>") &&
        !facts.LocalTypes.Values.Any(t => t.Contains("Array_int")), "Source-level outcome facts");
}

await ModuleArrays.Run();
await BatchRecords.Run();
await NestedCollections.Run();
await CollectionFamily.Run();
CollectionLimits.Run();
await PrivateCollections.Run();
await TypedBuckets.Run();
TypedComponents.Run();
TypedAlternatives.Run();
TypedAssembly.Run();
TypedParcels.Run();
TypedOrders.Run();
NestedOrders.Run();
BatchBounds.Run();
Console.WriteLine($"PASS {checks} owned array checks");
