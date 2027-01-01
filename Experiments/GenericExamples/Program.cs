// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string entry = "Tariff.main";
const string path = "Tariff.gv";
int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    checks++;
}

string Edit(string source, string before, string after)
{
    Check(source.Contains(before, StringComparison.Ordinal), "Missing edit target " + before);
    return source.Replace(before, after, StringComparison.Ordinal);
}

static EntryRunner Runner(EntryPackage model) =>
    new(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host dependency"));

void Observe(Func<object> run, object expected, string label)
{
    object result;
    try { result = run(); }
    catch (Exception e) when (expected is Type) { result = e.GetType(); }
    Check(result.Equals(expected), $"{label} expected {expected}, got {result}");
}

GivePackage Expect(string label, string source, (object Input, object Expected)[] cases,
    GivePackage? previous = null, int products = 0)
{
    var file = new SourceText(source, path);
    var tree = SyntaxTree.ParseGiveText(file);
    Check(tree.ToFullString() == source, label + " source round trip");
    var binding = DataCompiler.BindGive(tree);
    var analysis = binding.Plan();
    if (analysis.Scalar is not { } scalar)
        throw new Exception($"{label} expected scalar\n" + string.Join("\n", analysis.Diagnostics));
    var bytes = scalar.Write();
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(bytes));
    Check(bytes == plan.Write(), label + " scalar round trip");
    var package = new GivePackage([file], previous);
    var data = package.Model.Write();
    var model = EntryPackage.Read(data);
    Check(data.SequenceEqual(model.Write()), label + " package round trip");
    Check(model.Exports is [entry] && model.Analyze(entry).Requirements.IsEmpty, label + " closed public surface");
    var runner = Runner(model);
    if (previous != null)
    {
        Check(package.Rebound is ["Tariff"], label + " edited namespace");
        Check(data.SequenceEqual(new GivePackage([file]).Model.Write()), label + " warm vs cold");
    }
    Check(binding.Constants.Count == products, label + " folded count");
    foreach (var (span, info) in binding.Constants)
        Check(info.FieldCount == 3 && package.ConstantAt(path, span) == info, label + " checked product");
    foreach (var (input, expected) in cases)
    {
        var detail = $"{label}({input})";
        Observe(() => ScalarRunner.RunChecked(plan, input), expected, detail + " scalar checked");
        Observe(() => ScalarRunner.Run(plan, input), expected, detail + " scalar prepared");
        Observe(() => runner.RunChecked([input]), expected, detail + " package checked");
        Observe(() => runner.Run([input]), expected, detail + " package prepared");
    }
    Console.WriteLine($"PASS {label}, {cases.Length} inputs");
    return package;
}

(object Input, object Expected)[] Quotes(string alias = "train", int revised = 270) =>
    [("ground", 120), ("rail", 230), ("air", 590), ("train", alias == "train" ? revised : 0),
     ("express", alias == "express" ? revised : 0), ("", 0), ("Rail", 0), ("🚆", 0)];

const string reference = """
    namespace Tariff;
    public int main(string key) {
        return if (key == "ground") { 120 } else {
            if (key == "rail") { 230 } else {
                if (key == "air") { 590 } else {
                    if (key == "train") { 270 } else { 0 }
                }
            }
        };
    }
    """;
Expect("independent tariff", reference, Quotes());
if (args is ["--reference"]) return;
if (args.Length != 0) throw new ArgumentException("Optional argument --reference");

string tariff = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path)).ReplaceLineEndings("\n");
var original = Expect("folded tariff", tariff, Quotes(), products: 4);
var aliasEdit = Edit(tariff, "\"train\"", "\"express\"");
var renamed = Expect("renamed service", aliasEdit, Quotes("express"), original, 4);
var priceEdit = Edit(aliasEdit, "Rate(270, 3)", "Rate(305, 3)");
Expect("changed price", priceEdit, Quotes("express", 305), renamed, 4);
Check(Runner(original.Model).Run(["train"]).Equals(270), "Previous package mutated");

int first = tariff.IndexOf("private const ", StringComparison.Ordinal);
int main = tariff.IndexOf("public int main", StringComparison.Ordinal);
int body = tariff.IndexOf('{', main) + 1;
var locals = tariff[first..main].Replace("private const Rack<string>", "    var")
    .Replace("private const Rack<Rate>", "    var");
Expect("runtime tariff", tariff[..first] + tariff[main..body] + "\n" + locals + tariff[(body + 1)..], Quotes());

// Alias and canonical spellings must share the same element type.
Expect("text alias", Edit(tariff, "With<string>", "With<text>"), Quotes(), original, 4);
var helpers = tariff[..tariff.IndexOf("private int Find", StringComparison.Ordinal)];
string Probe(string body) => helpers + "public int main(int i) {\n" + body + "\n}\n";

Expect("out of bounds", Probe("""
    var items = Rack<int>(11, 22, 33);
    return At<int>(items, i, -7);
    """), [(int.MinValue, -7), (-1, -7), (0, 11), (1, 22), (2, 33), (3, -7), (int.MaxValue, -7)]);

Expect("update through alias", Probe("""
    var items = Rack<int>(1, 2, 3);
    var alias = items;
    var changed = With<int>(items, i, 9);
    var before = alias.ground * 100 + alias.rail * 10 + alias.air;
    var after = changed.ground * 100 + changed.rail * 10 + changed.air;
    return before * 1000 + after;
    """), [(-1, 123123), (0, 123923), (1, 123193), (2, 123129), (3, 123123)]);

Expect("ignored replacement", Probe("""
    var changed = With<int>(Rack<int>(2, 3, 4), i, 1 / 0);
    return changed.rail;
    """), [(-1, 3), (0, 3), (1, typeof(DivideByZeroException)), (2, 3), (3, 3)]);

Expect("nested validator", Probe("""
    var items = Rack<Rate>(Rate(42, 1), Rate(55, 0), Rate(1 / 0, 1));
    return At<Rate>(items, i, Rate(88, 1)).cents;
    """), [(-1, 88), (0, 42), (1, typeof(ContractException)), (2, typeof(DivideByZeroException)), (3, 88)]);

Expect("nested products", Probe("""
    var old = Rack<int>(1, 2, 3);
    var table = Rack<Rack<int>>(old, old, old);
    var changed = With<Rack<int>>(table, 1, With<int>(old, 2, 8));
    var row = At<Rack<int>>(changed, i, Rack<int>(0, 0, 9));
    return At<int>(row, 2, 1 / 0) * 10 + table.rail.air;
    """), [(-1, 93), (0, 33), (1, 83), (2, 33), (3, 93)]);

var folded = helpers + """
    private const Rack<int> Copy = With<int>(Rack<int>(2, 3, 5), 2,
        At<int>(Rack<int>(7, 11, 13), 1, 1 / 0));
    public int main(int i) { return At<int>(Copy, i, -1); }
    """;
var copy = Expect("folded read and update", folded, [(-1, -1), (0, 2), (1, 3), (2, 11), (3, -1)], products: 1);
Check(copy.Model.Definitions.Length == 3, "Expected just Copy, main and the runtime read");

Expect("forwarded access", helpers + """
    private U TryRead<U>(Rack<U> data, int pos, U backup, bool enabled) {
        return if (enabled) { At<U>((data), pos, backup) } else { backup };
    }
    public int main(int i) {
        return TryRead<int>(Rack<int>(11, 1 / 0, 33), i, 99, i != 1);
    }
    """, [(0, 11), (1, 99), (2, 33), (3, 99)]);

Expect("two fields", """
    namespace Tariff;
    private record Duo<A> { A low; A high; }
    private Duo<U> Put<U>(Duo<U> pair, bool upper, U replacement) {
        return Duo<U>(if (upper) { pair.low } else { replacement },
                      if (upper) { replacement } else { pair.high });
    }
    public int main(int n) {
        var next = Put<int>(Duo<int>(3, 4), n > 0, 7);
        return next.low * 10 + next.high;
    }
    """, [(-1, 74), (0, 74), (1, 37)]);

void Reject(string label, string code, string source)
{
    var file = new SourceText(source, path);
    var issues = DataCompiler.BindGive(SyntaxTree.ParseGiveText(file)).Diagnostics;
    Check(issues.Any(d => d.Code == code), $"{label} expected {code}\n" + string.Join("\n", issues));
    try { _ = new GivePackage([file], original); }
    catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
    {
        checks++;
        Console.WriteLine($"PASS {label}, {code}");
        return;
    }
    throw new Exception(label + " accepted in package");
}

Reject("invalid nested constant", "GV2015", Edit(tariff, "Rate(270, 3)", "Rate(270, 0)"));
Reject("selected build fault", "GV2015", Edit(folded, "13), 1,", "13), 3,"));
Reject("unknown field", "GV2082", Edit(tariff, "items.ground", "items.road"));
Reject("open arithmetic", "GV2082", Edit(tariff, "items.ground", "items.ground + 1"));
Reject("dormant selector", "GV2082", tariff + "\nprivate T Bad<T>(T x) { return x.cents; }");
Reject("wrong constructor width", "GV2082", Edit(tariff,
    "items.rail },\n        if (i == 2) { value } else { items.air }", "items.rail }"));
Reject("keys as rates", "MS3058", Edit(tariff, "At<Rate>(RevisedPrices", "At<Rate>(RevisedNames"));
Reject("public application", "GV4011", tariff + "\npublic Rack<int> Leak(int i) { return Rack<int>(i,i,i); }");
Console.WriteLine($"PASS {checks} checks");
