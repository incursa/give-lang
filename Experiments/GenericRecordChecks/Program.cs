// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}
void Fails(Action bad, string code)
{
    try { bad(); }
    catch (InvalidDataException ex) when (ex.Message.Contains(code, StringComparison.Ordinal)) { checks++; return; }
    throw new Exception($"Expected {code}");
}

static SourceText File(string text) => new(text, "Demo.gv");
static SyntaxTree Tree(string text) => SyntaxTree.ParseGiveText(File(text));
static EntryPackage Model(string text)
{
    var package = new GivePackage([File(text)]).Model;
    var restored = EntryPackage.Read(package.Write());
    if (!restored.Write().SequenceEqual(package.Write())) throw new Exception("Unstable entry package.");
    return restored;
}

void Expect(string code, (object? Input, object Expected)[] cases)
{
    var result = DataCompiler.AnalyzeGive(Tree(code));
    if (result.Scalar is not { } scalar)
        throw new Exception(code + "\n" + string.Join("\n", result.Diagnostics));
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
    Check(scalar.Write() == plan.Write(), "Unstable scalar plan");
    var model = Model(code);
    var runner = new EntryRunner(model.Link(["Demo.main"], [])["Demo.main"], (_, _) => throw new Exception());
    foreach (var (input, expected) in cases)
    {
        object[] args = input == null ? [] : [input];
        Observe(() => ScalarRunner.RunChecked(plan, input));
        Observe(() => ScalarRunner.Run(plan, input));
        Observe(() => runner.RunChecked(args));
        Observe(() => runner.Run(args));

        void Observe(Func<object> run)
        {
            object value;
            try { value = run(); }
            catch (Exception e) when (expected is Type) { value = e.GetType(); }
            Check(value.Equals(expected), $"Input {input} expected {expected}, got {value}\n{code}");
        }
    }
}

const string header = "namespace Demo;\n";
const string identity = "private T Identity<T>(T value) { return (value); }\n";
const string choose = "private T Choose<T>(bool test, T yes, T no) { return if (test) { yes } else { no }; }\n";
const string relay = "private A Relay<A>(A x) { return Identity<A>(x); }\n";
const string pair = "private record Pair<T> { T first; T second; }\n";
const string box = "private record Box<T> { T value; }\n";
const string app = header + """
    private const Pair<int> X = Pair<int>(3,7);
    private const Box<Pair<int>> Y = Box<Pair<int>>(X);
    private Pair<int> Read(Box<Pair<int>> b) { return b.value; }
    public int main(int n) {
        var a = Choose<Box<Pair<int>>>(n>0, Relay<Box<Pair<int>>>(Box<Pair<int>>(Pair<int>(n,1/0))), Y);
        return Read(a).first + Y.value.second;
    }
    """ + "\n" + pair + box + identity + choose + relay;
var tree = Tree(app);
Check(tree.Root.UsesGenericRecords && tree.Root.UsesClosedGenerics && tree.ToFullString() == app,
    "Lost record syntax or source.");
Fails(() => Model(app.Replace("Pair<int>(3,7)", "Pair<int>(3)")), "MS5107");
Expect(app, [(4, 11), (0, 10), (int.MaxValue, typeof(OverflowException))]);
var call = tree.Root.DescendantNodes().OfType<InvocationSyntax>().First(i => i.Name.Text == "Choose");
Check(call.TypeArgument is { Text: "Box<Pair<int>>" } t && app.Substring(t.Span.Start, t.Span.Length) == t.Text,
    "Lost the interior of a triple closing token.");
Check(tree.Root.Types[0].TypeParameter!.Text == "T", "Missing open variable.");
Check(!SyntaxTree.ParseText(app).Root.UsesGenericRecords, "Legacy parser accepted a template.");

Expect(header + pair + box + """
    private const Box<Pair<string>> A = Box<Pair<text>>(Pair<string>("A","B"));
    public string main(){ return A.value.first + A.value.second; }
    """, [(null, "AB")]);
Expect(header + pair + box + """
    private record string { int size; }
    private record uint { int size; }
    public int main(int x) {
        var a = Box<Pair<string>>(Pair<string>(string(x),string(11)));
        var b = Box<Pair<uint>>(Pair<uint>(uint(4),uint(12)));
        return a.value.first.size + b.value.second.size;
    }
    """, [(3, 15)]);
Expect(header + box + """
    private record Price {int cents; int spare; requires Positive;}
    private bool Positive(int cents,int spare) {return cents>0;}
    public int main(int n){return Box<Price>(Price(n,1/0)).value.cents;}
    """, [(2, 2), (-1, typeof(ContractException))]);
Expect(header + box + pair + """
    private record Cents {
        int n;
        public static Cents operator +(Cents a,Cents b){return Cents(a.n+b.n);}
    }
    public int main(int x) {
        var a=Box< Pair<Cents> >(Pair<Cents>(Cents(x),Cents(3)));
        return (a.value.first+a.value.second).n + (x >> 1) + (x >>> 2);
    }
    """, [(8, 17), (int.MaxValue, typeof(OverflowException))]);
const string published = """
    record Pair<T> { T first; T second; }
    record Box<T> { T value; }
    Box<Pair<bytes>> main() {
        var data=Utf8("Q");
        return Box<Pair<bytes>>(Pair<bytes>(data,data));
    }
    """;
var result = DataCompiler.AnalyzeGive(Tree(published));
if (result.Scalar is not { } raw) throw new Exception(string.Join("\n", result.Diagnostics));
var restored = ScalarPlan.Read(Encoding.UTF8.GetBytes(raw.Write()));
foreach (var checkedRun in new[] { true, false })
{
    var outer = (PublishedRecord)(checkedRun ? ScalarRunner.RunChecked(restored, null) : ScalarRunner.Run(restored, null));
    var inner = (PublishedRecord)outer.Fields["value"];
    var first = (byte[])inner.Fields["first"];
    Check(first[0] == 81, "Deep publication.");
    first[0] = 0;
    Check(((byte[])inner.Fields["second"])[0] == 81, "Aliased fields escaped.");
}

const string dead = "public int main(){return 0;}";
var dormant = Tree(header + pair + dead);
Check(dormant.Root.UsesGenericRecords && dormant.Root.UsesClosedGenerics &&
    Model(dormant.SourceText.Text).Definitions.Length == 1, "Missing dormant marker or emitted dead layout.");
Check(DataCompiler.BindGive(dormant, GiveTextMode.LegacyExpansion).Diagnostics.Any(d => d.Code == "GV2085"), "Legacy");
Check(DataCompiler.BindGive(dormant, GiveTextMode.Inline, true).Diagnostics.Any(d => d.Code == "GV2085"), "Replay");
// A scoped private record is legal. The consumer still supplies main.
Fails(() => GiveModule.Create("Demo", [File(header + box + dead)]), "GV2010");
var dormantLibrary = GiveModule.Create("Demo", [File(header + box + "public int Echo(int i){return i;}")]);
Check(dormantLibrary.RequiresRecordProfile, "Uncalled private layout lost its source version.");
Fails(() => GiveModule.Create("Demo", Tree("record Box<T>{T value;} int Echo(int i){return i;}")), "GV2085");
Check(new GivePackage([File(header + pair), new SourceText(header + dead, "Other.gv")]).Model.Definitions.Length == 1,
    "Merged dormant record template.");

void Reject(string text, string code)
{
    var issues = DataCompiler.BindGive(Tree(text)).Diagnostics;
    Check(issues.Any(d => d.Code == code), $"Expected {code}\n{text}\n{string.Join("\n", issues)}");
    Fails(() => Model(text), code);
}
foreach (string invalid in new[]{
    "private record Bad<T>{T value;T value;}",
    "private record Bad<T>{int x;}",
    "private record Bad<T>{U value;}",
    "private record Bad<T>{}",
    "private record Bad<T>{T value; requires Valid;}",
    "private record Bad<int>{int value;}",
    "private record Bad<T>{T value; operation int F(){return 1;}}",
    "private record Bad<T>{T value;} private int Bad(){return 1;}",
    "private record Bad<T>{T value;} private record Bad{int value;}",
    pair+pair, pair.Replace("private","public"), pair.Replace("private","internal")
}) Reject(header + invalid + dead, "GV2085");
Reject(header + pair + "public Pair<int> X(){return Pair<int>(1,2);}" + dead, "GV4011");
Reject(header + pair + "internal int X(Pair<int> x){return x.first;}" + dead, "GV4011");
Reject(header + "read int Read(int x);" + pair + dead, "GV2085");
Reject(header + pair + "private const Pair<int> F=Pair<int>(1,1/0);" + dead, "GV2015");
foreach (var (expression, code) in new[]{
    ("Pair(1,2).first","GV2084"),
    ("Pair<int>().first","MS5107"),
    ("Pair<int>(1,2,3).first","MS5107"),
    ("Pair<int>(true,2).first","MS5108"),
    ("Pair<Missing>(1,2).first","GV2084"),
    ("Box<Missing<int>>(1).value","GV2084"),
    ("Box<Pair>(1).value","GV2084"),
    ("Box<view>(1).value","GV2084"),
    ("Box<Pair<int>>(Pair<bool>(true,false)).value.first","MS5108")
}) Reject(header + pair + box + "public int main(){return " + expression + ";} ", code);
foreach (string bad in new[] { "Box<>(1)", "Box<int(1)", "Box<Pair<int>(1)", "Box<int,int>(1)", "Box<int>>>(1)" })
{
    var broken = Tree(header + pair + box + "public int main(){return " + bad + ".value;}");
    Check(DataCompiler.BindGive(broken).Diagnostics.Length > 0, "Accepted malformed " + bad);
}
var collision = Tree(header + pair + "public int main(int x,int y,int z){return x<y>(z);}");
Check(collision.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Count() == 2 &&
    !collision.Root.DescendantNodes().OfType<InvocationSyntax>().Any(), "Comparison changed.");

// Existing identifiers keep their meaning. Guessing a layout label cannot
// construct a private value, even when the corresponding instance exists.
Expect(header + box + """
    private record G3_Box_int {int n;}
    private record G3_Box_int_1 {int n;}
    public int main(int x) {return Box<int>(x).value + G3_Box_int(3).n + G3_Box_int_1(7).n;}
    """, [(5, 15)]);
Reject(header + box + "public int main(){return Box<int>(1).value + G3_Box_int(7).value;}", "MS5106");
Expect(header + box + """
    private int string(int x){return x+1;}
    public string main(){return Box<string>("abc").value;}
    """, [(null, "abc")]);

var edited = new GivePackage([File(app.Replace("(3,7)", "(3,8)"))], previous: new GivePackage([File(app)]));
var rerun = new EntryRunner(edited.Model.Link(["Demo.main"], [])["Demo.main"], (_, _) => throw new Exception());
Check(rerun.RunChecked([0]).Equals(11) && rerun.Run([0]).Equals(11), "Stale constant specialization.");

string Nested(string name, int count) => string.Concat(Enumerable.Repeat(name + "<", count)) + "int" + new string('>', count);
string wide = Nested("Pair", 9);
Expect(header + pair + $"private int Skip({wide} x){{return 0;}}" + dead, [(null, 0)]);
string overlong = Nested("Box", 30);
Reject(header + box + $"private int Skip({overlong} x){{return 0;}}" + dead, "GV2084");

// A cycle and an acyclic layout beyond the model budget have different causes.
// Check the closing field even when it is thousands of declarations from the root.
string ForwardRecords(int count, string leaf)
{
    var source = new StringBuilder();
    for (int i = 0; i < count; i++)
    {
        string field = i + 1 == count ? leaf : $"Level{i + 1}<T>";
        source.Append($"record Level{i}<T>{{{field} item;}}\n");
    }
    return source.Append("int main(){return 7;}").ToString();
}

void LayoutFailure(string source, string field, string message)
{
    var parsed = Tree(source);
    Check(parsed.Diagnostics.IsEmpty && parsed.ToFullString() == source, "Record chain did not parse intact.");
    var issue = DataCompiler.BindGive(parsed).Diagnostics.Single(d => d.Code == "GV2085");
    Check(issue.Message.Contains(message, StringComparison.Ordinal) &&
        issue.Span.Start == source.LastIndexOf(field + " item;", StringComparison.Ordinal) && issue.Span.Length == field.Length,
        $"Expected {message} at {field}, got {issue}");
}

var atDepth = DataCompiler.AnalyzeGive(Tree(ForwardRecords(32, "T")));
Check(atDepth.Diagnostics.IsEmpty && atDepth.Scalar is { } accepted &&
    ScalarRunner.RunChecked(accepted, null).Equals(7) && ScalarRunner.Run(accepted, null).Equals(7),
    "Rejected a supported forward record chain.");
LayoutFailure(ForwardRecords(4096, "Level0<T>"), "Level0<T>", "Recursive record field");
LayoutFailure(ForwardRecords(4096, "Level267<T>"), "Level267<T>", "Recursive record field");
LayoutFailure(ForwardRecords(4096, "Level0<U>"), "Level0<U>", "Forward the enclosing type parameters");
LayoutFailure(ForwardRecords(4096, "T"), "Level4064<T>", "32 levels");

// Close and execute the supported chain. A shared inner specialization
// must be reusable from either branch, regardless of declaration order.
const string branch = "private record Fork<T>{Level1<T> left;Level1<T> right;}";
string Layer(int index) => $"private record Level{index}<T>{{" +
    (index == 31 ? "T" : $"Level{index + 1}<T>") + " item;}";
string layers = string.Concat(Enumerable.Range(1, 31).Select(Layer));
string make = string.Concat(Enumerable.Range(1, 31).Select(i => $"Level{i}<int>("));
string path = string.Concat(Enumerable.Repeat(".item", 31));
string body = $"public int main(int n){{var inner={make}n{new string(')', 31)};" +
    $"var both=Identity(Fork<int>(inner,inner));return both.left{path}+both.right{path};}}";
Expect(header + branch + layers + identity + body, [(11, 22), (-5, -10)]);
Expect(header + body + identity + string.Concat(Enumerable.Range(1, 31).Reverse().Select(Layer)) + branch,
    [(11, 22), (-5, -10)]);

var many = new StringBuilder(header + box);
for (int i = 0; i < 257; i++)
    many.Append($"private record X{i}{{int v;}} private int K{i}(Box<X{i}> b){{return 0;}}\n");
Check(Model(many.Append(dead).ToString()).Definitions.Any(d => d.Name == "Demo.main"),
    "Distinct private layouts consumed the activity budget of one plan");
var mismatch = header + box + "private const Box<int> F=Box<bool>(true);" + dead;
Reject(mismatch, "MS3058");
Check(DataCompiler.BindGive(Tree(mismatch)).Diagnostics.Any(d =>
    d.Message.Contains("'Box<bool>' to 'Box<int>'", StringComparison.Ordinal)), "Internal layout leaked in projection error.");
var arity = header + pair + "public int main(){return Pair<int>(1).first;}";
Check(DataCompiler.BindGive(Tree(arity)).Diagnostics.Any(d =>
    d.Code == "MS5107" && d.Message.Contains("Pair<int>", StringComparison.Ordinal)), "Lost constructor spelling.");
Reject(header + pair + box + "private const Box<Pair<int>> F=Box<Pair<int>>(Pair<int>(1,1/0));" + dead, "GV2015");
Expect(header + pair + box + identity + """
    private const Box<Pair<string>> F= Identity<Box<Pair<text>>>(Box<Pair<string>>(Pair<text>("Q","R")));
    public string main(){return F.value.second;}
    """, [(null, "R")]);
Check(!Tree(header + identity + dead).Root.UsesGenericRecords, "Plain helper marked as generic record.");
var miss = header + box + "public int main(){return Box<int>(false).value;}";
Check(DataCompiler.BindGive(Tree(miss)).Diagnostics.Single(d => d.Code == "MS5108").Span.Start ==
    miss.IndexOf("false", StringComparison.Ordinal), "Lost argument source coordinates.");

// Equal private names in separate namespaces do not share constructors or ports.
var other = new SourceText("""
    namespace Other;
    private record Pair<T>{T second; T first;}
    private const Pair<int> X = Pair<int>(3,7);
    public int main(){return X.first;}
    """, "Other.gv");
var independent = new GivePackage([File(app), other]).Model;
var linked = EntryPackage.Read(independent.Write()).Link(["Demo.main","Other.main"], []);
var left = new EntryRunner(linked["Demo.main"], (_, _) => throw new Exception());
var right = new EntryRunner(linked["Other.main"], (_, _) => throw new Exception());
Check(left.RunChecked([0]).Equals(10) && right.RunChecked([]).Equals(7) &&
    left.Run([0]).Equals(10) && right.Run([]).Equals(7), "Cross-namespace capture.");
Console.WriteLine($"PASS {checks} generic record checks");
