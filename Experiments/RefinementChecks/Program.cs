// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int passed = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
    passed++;
}

ScalarPlan Plan(string source, GiveModule? module = null)
{
    var tree = SyntaxTree.ParseText(source);
    var result = (module?.Link(tree) ?? DataCompiler.BindGive(tree)).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(source + "\n" + string.Join("\n", result.Diagnostics));
    Check(tree.ToFullString() == source, "Source round trip");
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
}

void Test(ScalarPlan plan, object? input, object expected)
{
    foreach (bool strict in new[] { false, true })
    {
        try
        {
            object result = strict ? ScalarRunner.RunChecked(plan, input) : ScalarRunner.Run(plan, input);
            Check(result is byte[] actual && expected is byte[] bytes ? actual.SequenceEqual(bytes) : result.Equals(expected), $"Expected {expected}, got {result}");
        }
        catch (Exception e) when (expected is Type failure && e.GetType() == failure) { passed++; }
    }
}
void Reject(string source, string code)
{
    var issues = DataCompiler.BindGive(SyntaxTree.ParseText(source)).Diagnostics;
    Check(issues.Any(d => d.Code == code), $"Expected {code} for {source}: {string.Join(", ", issues)}");
}
GiveModule Module(string name, string source)
{
    var bytes = GiveModule.Create(name, SyntaxTree.ParseText(source)).Write();
    return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
}

var uuid = Module("Uuid", File.ReadAllText("examples/give/Uuid.gv"));
var time = File.ReadAllText("examples/refinements/Version7.gv");
var extract = Plan(time, uuid);
var good = Convert.FromHexString("017F22E279B07CC398C4DC0C0C07398F");
Test(extract, good, 1645557742000L);
Test(extract, Array.Empty<byte>(), -1L);
Test(extract, new byte[16], -1L);
var v4 = good.ToArray();
v4[6] = 64;
Test(extract, v4, -1L);
var explicitV7 = Plan(time[..time.IndexOf("long main", StringComparison.Ordinal)] +
    "bytes main(bytes x){return VerifiedV7(x).canonical;}", uuid);
Test(explicitV7, v4, typeof(ContractException));

var constructors = File.ReadAllText("examples/refinements/Constructors.gv");
var make7 = Plan(constructors, uuid);
Test(make7, new byte[10], Convert.FromHexString("017F22E279B070008000000000000000"));
var roundTrip = Plan(constructors.Replace("bytes main", "long main")
    .Replace("return NewV7(1645557742000, entropy).canonical;", "return UnixMillis(NewV7(1645557742000, entropy));"), uuid);
Test(roundTrip, new byte[10], 1645557742000L);
Test(make7, new byte[11], typeof(ContractException));
Test(Plan(constructors.Replace("CreateV7(ms,", "CreateV7(0,"), uuid), new byte[10], typeof(ContractException));
var make4 = Plan(constructors[..constructors.IndexOf("bytes main", StringComparison.Ordinal)] +
    "int main(bytes entropy){return UuidVersion(NewV4(entropy));}", uuid);
Test(make4, new byte[16], 4);
Test(make4, new byte[15], typeof(ContractException));

var readable = File.ReadAllText("examples/refinements/Readable.gv");
var read = Plan(readable);
Test(read, new byte[] { 255, 34 }, 65314);
Test(read, new byte[] { 0 }, typeof(ContractException));
Test(read, Array.Empty<byte>(), typeof(ContractException));
var helpers = readable[..readable.IndexOf("int main", StringComparison.Ordinal)];
var library = Module("Reader", helpers);
Test(Plan("int main(bytes b){return Cursor(b,2).remaining;}", library), new byte[1], typeof(ContractException));
Test(Plan("int main(bytes b){var x=External(-1,b);return x.Read(0);}", library), new byte[1], typeof(ContractException));
Test(Plan("int main(bytes b){var x=External(1,b);return x.Read(-1);}", library), new byte[1], typeof(ContractException));
Test(Plan(readable.Replace("src.remaining - 1", "src.remaining + 1")), new byte[2], typeof(ContractException));
Test(Plan(readable.Replace("src.remaining - 1", "src.remaining")), new byte[2], typeof(ContractException));

var document = System.Text.Json.Nodes.JsonNode.Parse(library.Write())!;
Check(document["schema"]!.GetValue<string>() == "give.module.v2", "Contract module version");
Check(document["contracts"]!["receivers"]![0]!["operations"]![1]!.GetValue<string>() == "Advance", "Missing receiver");
var readContract = document["contracts"]!["functions"]![0]!;
Check(readContract["ensures"]!.GetValue<string>().Contains("result < 256"), "Missing result constraint");
readContract["requires"] = "1";
var forged = JsonSerializer.SerializeToUtf8Bytes(document);
try
{
    GiveModule.Read(forged, Convert.ToHexStringLower(SHA256.HashData(forged)));
    throw new Exception("Ignored conflicting contract metadata");
}
catch (InvalidDataException) { passed++; }

const string test = """
    shape Nonzero { int n; requires Check; operation Inverse; }
    record Item { int n; }
    int Check(int n){return n;}
    int Inverse(Nonzero v){return 10/v.n;}
    """;
var branch = Plan(test + """
    int main(int x) {
        var v = Item(x);
        var alias = v;
        if (v is Nonzero) { return alias.Inverse(); }
        else { return 9; }
    }
    """);
Test(branch, 0, 9);
Test(branch, 2, 5);
Check(!branch.Body.Steps.Any(s => s.Activity.Name == "Require"), "Rechecked proven view");
Test(Plan(test + "int main(int x){var a=Item(x);var b=Item(0);if(a is Nonzero){return b.Inverse();}else{return 0;}}"),
    1, typeof(ContractException));
Test(Plan(test + "int main(int x){var a=Item(x);if(a is Nonzero){return 1;}else{return a.Inverse();}}"),
    0, typeof(ContractException));
Test(Plan(test.Replace("return n;", "return 1/n;") +
    "int main(int x){var a=Item(x);if(a is Nonzero){return 1;}else{return 0;}}"), 0, typeof(DivideByZeroException));
const string use = "int main(int x){var a=Item(x);return a.Inverse();}";
Test(Plan(test + use), 0, typeof(ContractException));
Test(Plan(test.Replace("return 10/v.n;", "return 11;") + use), 0, typeof(ContractException));
Test(Plan(test.Replace("record Item", "record Broken extends Nonzero {int other;} record Item") + "int main(){return Broken(0,9).other;}"),
    null, typeof(ContractException));
Test(Plan(test.Replace("record Item", "record Item implements Nonzero") + use), 2, 5);
Test(Plan(test.Replace("record Item", "record Item implements Nonzero") + use), 0, typeof(ContractException));
var derived = Plan(test.Replace("record Item { int n; }", "record Item extends Nonzero { }") + use);
Test(derived, 0, typeof(ContractException));
Test(derived, 2, 5);
Check(derived.Body.Steps.Count(s => s.Activity.Name == "Require") == 1, "Repeated inherited requirement");
Reject(test.Replace("record Item { int n;", "record Item implements Nonzero { int m;") + use, "MS3054");
Reject(test.Replace("shape", "interface") +
    "int main(int x){var v=Item(x);if(v is Nonzero){return 1;}else{return 0;}}", "GV2011");
Reject(test.Replace("shape", "interface") + use, "MS3058");
Test(Plan(test.Replace("shape", "interface").Replace("record Item", "record Item implements Nonzero") + use), 2, 5);
Reject(test.Replace("operation Inverse;", "") + use, "GV2011");
Reject(test.Replace("int Inverse", "serial int Inverse") + use, "GV2006");
Reject(test.Replace("operation Inverse;", "operation Missing;") + use, "GV2011");
Reject("record Entry extends Missing {} int main(){return 0;}", "GV2006");
Reject("shape A {int x;} record Bad extends A {int x;} int main(){return 1;}", "GV2006");

var both = Plan(test + """
    Item Decrement(Item x) requires (x is Nonzero) ensures (result is Nonzero) {
        return Item(x.n - 1);
    }
    int main(int x){return Decrement(Item(x)).n;}
    """);
Test(both, 0, typeof(ContractException));
Test(both, 1, typeof(ContractException));
Test(both, 2, 1);

const string positive = "int Pass(int n) requires (0 < n) ensures (result < 10) {return n;}";
var bounded = Plan(positive + "int main(int n){return Pass(n);}");
Test(bounded, 0, typeof(ContractException));
Test(bounded, 1, 1);
Test(bounded, 10, typeof(ContractException));
Test(Plan(positive + "int main(){var ignored=Pass(0);return 1;}"), null, 1);
Test(Plan(positive + "serial int main(){var ignored=Pass(0);return 1;}"), null, typeof(ContractException));
Test(Plan(positive + "int main(){return if(0){Pass(0)}else{5};}"), null, 5);
Test(Plan("int main(int x) requires (x) {return 1/x;}"), 0, typeof(ContractException));
Test(Plan("int main(int x) requires (x) {return 7;}"), 0, typeof(ContractException));
Test(Plan("int main(int x) ensures (0) {return 1/x;}"), 0, typeof(DivideByZeroException));
Test(Plan("int main(int x) ensures (0 < result) {if(x){return 4;}else{return 0;}}"), 0, typeof(ContractException));
Reject("int main(int x) requires (result) {return x;}", "MS5105");
Reject("int main(int result) ensures (result) {return result;}", "GV2011");
Reject("int main(int x) ensures (hidden) {var hidden=1;return x;}", "MS5105");
Reject("int main(int x) requires (Bad(x)) {return x;} serial int Bad(int x){return x;}", "GV2006");
Reject("int main(int x) requires (main(x)) {return 0;}", "MS5110");
Reject("int main(bytes x) requires (x) {return 0;}", "MS5108");
Reject("int main(int x) requires (Check(x)) {return 1;} int Check(int n){return Fold(n,1,Step);}" +
    "serial int Step(int s,int i){return s;}", "GV2006");
var legacy = SyntaxTree.ParseText("int main() requires (0) {return 0;}");
Check(Binder.Bind(legacy.Root).Diagnostics.Any(d => d.Code == "GV2011"), "Legacy Flow accepted contract");
Check(DataCompiler.AnalyzeLibrary(legacy, ["main"]).Diagnostics.Any(d => d.Code == "GV2011"), "Legacy library accepted contract");
// Named Flow blocks store just a value. Reject an unsupported type test
// before construction of that node could discard its right-hand side.
var named = SyntaxTree.ParseText("int main(){var x=1;if branch(x is Missing){}return 2;}");
Check(named.Diagnostics.Any(d => d.Code == "GV2011" &&
    named.SourceText.Text.Substring(d.Span.Start, d.Span.Length) == "Missing"), "Named branch erased 'is'");

// A successful test proves one contract for one value under one positive guard.
// Reuse that value through an alias and nested choices, but never infer a
// sibling contract, an unrelated slot, or an earlier positive guard.
var guarded = Plan(test + """
    int main(int x){
        var v=Item(x);
        var alias=v;
        return if(v is Nonzero){if(x<0){alias.Inverse()}else{v.Inverse()}}else{42};
    }
    """);
Check(!guarded.Body.Steps.Any(s => s.Activity.Name == "Require"), "Lost nested guard fact");
for (int n = -8; n <= 8; n++) Test(guarded, n, n == 0 ? 42 : 10 / n);
Test(Plan(test + """
    int main(int x){
        var v=Item(x);
        var a=if(v is Nonzero){v.Inverse()}else{1};
        return a + v.Inverse();
    }
    """), 0, typeof(ContractException));
Test(Plan("shape Odd { int n; requires OddCheck; }" + test + """
    int OddCheck(int x){return x%2;}
    int OddValue(Odd v){return v.n;}
    int main(){var v=Item(2);return if(v is Nonzero){OddValue(v)}else{0};}
    """), null, typeof(ContractException));

// Testing a view observes exactly its fields. Empty and constant validator
// lists must still respect inherited invariants, call gates and field faults.
const string observers = """
    shape Bare { int n; }
    shape Trivial { int n; requires Always; }
    shape Never { int n; requires NeverValid; }
    shape Nonzero { int n; requires Valid; }
    record Derived extends Nonzero {}
    record Plain { int n; int extra; }
    int Always(int n){return 1;}
    int NeverValid(int n){return 0;}
    int Valid(int n){return n;}
    Plain BadInput(int n) requires (n) {return Plain(n,0);}
    Plain BadOutput(int n) ensures (result.n) {return Plain(n,0);}
    """;
var observersModule = Module("Observers", observers);
foreach (string contract in new[] { "Bare", "Trivial", "Never" })
{
    ScalarPlan Observe(string operand) => Plan(
        $"int main(){{var v={operand};if(v is {contract}){{return 1;}}else{{return 0;}}}}", observersModule);
    Test(Observe("Derived(0)"), null, typeof(ContractException));
    Test(Observe("BadInput(0)"), null, typeof(ContractException));
    Test(Observe("BadOutput(0)"), null, typeof(ContractException));
    Test(Observe("Plain(1/0,2)"), null, typeof(DivideByZeroException));
    Test(Observe("Plain(2,1/0)"), null, contract == "Never" ? 0 : 1);
}

void RejectWire(GiveModule module, Action<System.Text.Json.Nodes.JsonNode> change)
{
    var metadata = System.Text.Json.Nodes.JsonNode.Parse(module.Write())!;
    change(metadata);
    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(metadata);
    try { GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes))); }
    catch (InvalidDataException) { passed++; return; }
    throw new Exception("Accepted conflicting module version or contracts.");
}
RejectWire(library, m => { m["schema"] = "give.module.v1"; m.AsObject().Remove("contracts"); });
RejectWire(library, m => m["contracts"]!["receivers"]![0]!["operations"]![0] = "Advance");
RejectWire(library, m => m["contracts"]!["functions"]![0]!["ensures"] = null);
RejectWire(library, m => m["schema"] = "give.module.v999");

// This exact UTF-8 fixture, including its final LF, was packed on the v1
// compiler. A new module schema must not invalidate its existing consumer pin.
var stable = Module("Stable",
    "shape Nonzero { int x; requires IsSet; }\nrecord Raw { int x; }\n" +
    "int IsSet(int x) { return x; }\nint Read(Nonzero src) { return src.x; }\n");
Check(Convert.ToHexStringLower(SHA256.HashData(stable.Write())) ==
    "97434c78965f415ca87f4534e216f6619acb8e169f5f9324392ecf265bd785b2", "Changed existing v1 bytes");
RejectWire(stable, m => m["schema"] = "give.module.v2");
Test(Plan("int main(){return Read(Raw(42));}", stable), null, 42);

Console.WriteLine($"PASS {passed} checks for function and shape contracts, UUIDs, guarded narrowing and state transitions");
