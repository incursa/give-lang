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
const string app = header + """
    private record Line { int value; int other; }
    private const Line Basket = Relay<Line>(Line(7,11));
    private const int Base = Choose<int>(true, Identity<int>(5), 1/0);
    public int main(int x) {
        var line=Choose<Line>(x>0, Relay<Line>(Line(x,1/0)), Basket);
        return Identity<int>(line.value) + Base;
    }
    """ + "\n" + relay + choose + identity;
var tree = Tree(app);
Check(tree.Root.UsesClosedGenerics && tree.ToFullString() == app, "Missing original syntax");
var use = tree.Root.DescendantNodes().OfType<InvocationSyntax>().First(i => i.TypeArgument != null);
Check(use.TypeArgument!.Text == "Line" && app.Substring(use.TypeArgument.Span.Start, use.TypeArgument.Span.Length) == "Line",
    "Lost type argument span");
Check(tree.Root.Functions.Last().ReturnExpression is ParenthesizedExpressionSyntax, "Dropped grouping");
Check(tree.Root.Functions.Last().TypeParameter!.Span.Start == app.LastIndexOf("<T>", StringComparison.Ordinal) + 1,
    "Lost type parameter span");
Expect(app, [(4, 9), (0, 12), (int.MaxValue, typeof(OverflowException))]);
Check(Model(app).Definitions.All(d => !d.Name.StartsWith("Demo.Choose_of_int", StringComparison.Ordinal)), "Retained build-only specialization");
Expect(header + identity + choose + """
    private record Price {int cents; int spare; requires Positive;}
    private bool Positive(int cents, int spare) {return cents>0;}
    public int main(int n) {
        return Choose<Price>(n==0,Price(1,2),Identity<Price>(Price(n,1/0))).cents;
    }
    """, [(2, 2), (0, 1), (-1, typeof(ContractException))]);
Expect(header + identity + """
    private const string Money=Identity<string>("USD");
    public string main(string text) { return Identity<text>(text) + Money; }
    """, [("3","3USD")]);
Expect(header + identity + """
    public int main(int n) { return Identity<int>((n >> 1) + (n >>> 2)) << 1; }
    """, [(8,12)]);
Expect(header + identity + """
    public int main(int n) { return if (n < Identity<int>((3))) { -1 } else { if (n > (5)) { 1 } else { 0 } }; }
    """, [(2,-1),(4,0),(7,1)]);
Expect(header + identity + """
    public int main(int n) {
        var apply=(int x)=>Identity<int>(x);
        return apply(n);
    }
    """, [(8,8)]);
Fails(() => Model(app.Replace("Line(7,11)", "Line(7,1/0)")), "GV2015");

const string dead = "public int main() { return 1; }";
var dormant = Tree(header + identity + dead);
Check(dormant.Root.UsesClosedGenerics && Model(dormant.SourceText.Text).Definitions.Length == 1, "Dormant syntax");
Check(DataCompiler.BindGive(dormant, GiveTextMode.LegacyExpansion).Diagnostics.Any(d => d.Code == "GV2085"), "Legacy guard");
Check(DataCompiler.BindGive(dormant, GiveTextMode.Inline, true).Diagnostics.Any(d => d.Code == "GV2085"), "Replay guard");
var scoped = GiveModule.Create("Demo", [File(header + identity + "public int Echo(int a){return a;}")]);
Check(Encoding.UTF8.GetString(scoped.Write()).Contains("give.module.v11"), "Dormant module capability");
Fails(() => GiveModule.Create("Demo", Tree("T Identity<T>(T value){return value;}")), "GV2085");
const string badPrefix = "private T Bad<T>(T x)";
foreach (var (helper, code) in new (string, string)[] {
    (identity.Replace("private","public"), "GV2085"),
    (identity.Replace("private","internal"), "GV2085"),
    (identity + identity, "GV2085"),
    (identity + "private int Identity(int x){return x;}", "GV2085"),
    ("private T Bad<T>(T x, T x){return x;}", "GV2085"),
    ("private T Bad<T>(bool x){return x;}", "GV2085"),
    ("private T Bad<T>(T x, bool b){return b;}", "GV2082"),
    ("private T Bad<T>(T x) requires(true){return x;}", "GV2085"),
    (badPrefix+"{return x+x;}", "GV2082"),
    (badPrefix+"{return x.value;}", "GV2082"),
    (badPrefix+"{return if(x){x}else{x};}", "GV2082"),
    (badPrefix+"{return if(true){x}else{1};}", "GV2082"),
    (badPrefix+"{return unknown;}", "GV2082"),
    (badPrefix+"{return Bad<T>(x);}", "GV2083"),
    (badPrefix+"{return Other<T>(x);} private U Other<U>(U x){return Bad<U>(x);}", "GV2083"),
    (badPrefix+"{return Identity<int>(x);}"+identity, "GV2082"),
    (badPrefix+"{return Identity<T>(x,x);}"+identity, "GV2082")
})
{
    string text = header + helper + dead;
    var result = DataCompiler.BindGive(Tree(text));
    Check(result.Diagnostics.Any(d => d.Code == code), text + " " + string.Join(',', result.Diagnostics));
    Fails(() => Model(text), code);
}
Expect(header + identity + "public int main(){return Identity(0);}", [(null, 0)]);
foreach (var (expression, code) in new[] {
    ("Identity()", "GV2084"), ("Identity<view>(0)", "GV2084"),
    ("Identity<Unknown>(0)", "GV2084"), ("Identity<int>(false)", "MS5108"),
    ("Identity<int>(1,2)", "MS5107")
})
{
    string input = header + identity + "public int main(){return " + expression + ";}";
    Fails(() => Model(input), code);
    Check(DataCompiler.BindGive(Tree(input)).Diagnostics.Any(d => d.Code == code), expression);
}

var collision = Tree("int main(int x, int y, int z){return x<y>(z);}");
Check(!collision.Root.UsesClosedGenerics && collision.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Count() == 2
    && !collision.Root.DescendantNodes().OfType<InvocationSyntax>().Any(), "Comparison reinterpreted");
var effect = header + "read int Fetch(int n);\n" + identity + choose + """
    public int main(int n) { return Choose<int>(n>0,Identity<int>(Fetch(n)),0); }
    """;
var model = Model(effect);
HostBinding read = new(new("host.Demo.Fetch", ["int"], "int", Effect.Read));
var linked = model.Link(model.Exports, [read])["Demo.main"];
int calls = 0;
var counter = new EntryRunner(linked, (_, input) => { calls++; return input[0]; });
Check(counter.RunChecked([0]).Equals(0) && counter.Run([0]).Equals(0) && calls == 0, "Forced unselected argument");
Check(counter.RunChecked([3]).Equals(3) && counter.Run([3]).Equals(3) && calls == 2, "Repeated selected argument");
Fails(() => Model(effect.Replace("return (value);","return Fetch(value);")), "GV2082");

const string arithmetic = header + identity + """
    private record Cents {
        int amount;
        public static Cents operator +(Cents a, Cents b){return Cents(a.amount + b.amount);}
    }
    public int main(int x) { return (Identity<Cents>(Cents(x)) + Cents(4)).amount; }
    """;
Expect(arithmetic, [(8,12),(int.MaxValue,typeof(OverflowException))]);
var symbol = DataCompiler.BindGive(Tree(arithmetic)).Operators.Single(p => p.Key.Start == arithmetic.LastIndexOf('+'));
Check(symbol.Key.Start == arithmetic.LastIndexOf('+') && symbol.Value.Owner == "Cents", "Operator span");
Expect(header + identity + """
    private record string { int length; }
    public int main(int n){ return Identity<string>(string(n)).length; }
    """, [(6,6)]);
Expect(header + identity + """
    private const bytes Data=Identity<bytes>(Utf8("A"));
    public int main(){ return ByteCount(Identity<bytes>(Data)); }
    """, [(null,1)]);
Expect(header + identity + """
    public ulong main(ulong n){return Identity<ulong>(n);}
    """, [(ulong.MaxValue,ulong.MaxValue)]);
Expect(header + """
    private T Pick<T>(bool flag,T a,T b) { if(flag){return (a);}else{return b;} }
    public int main(int n){return Pick<int>(n==0,7,14/n);}
    """, [(0,7),(2,7)]);
var edit = new GivePackage([File(app.Replace("Identity<int>(5)", "Identity<int>(12)"))],
    previous: new GivePackage([File(app)]));
var after = new EntryRunner(edit.Model.Link(edit.Model.Exports,[])["Demo.main"], (_,_)=>throw new Exception());
Check(after.Run([4]).Equals(16), "Reused a stale compile-time argument");

string mixed = header + identity + "public int main(){return Identity<int>(true);}";
var mismatch = DataCompiler.BindGive(Tree(mixed)).Diagnostics.Single(d=>d.Code=="MS5108");
Check(mismatch.Span.Start == mixed.IndexOf("true", StringComparison.Ordinal), "Argument source span");
var path = new SourceText(header + "public int main(){return 0;}", "root.gv");
var hidden = new SourceText(header + "private T Invalid<T>(T x){return x+1;}", "hidden.gv");
Fails(() => _ = new GivePackage([path, hidden]), "hidden.gv(2,");
var growth = new StringBuilder(header);
for(int i=0;i<130;i++)
    growth.Append($"private T Step{i}<T>(T arg){{return Step{i+1}<T>(arg);}}\n");
growth.Append("private T Step130<T>(T arg){return arg;}").Append(dead);
Check(Model(growth.ToString()).Definitions.Any(d => d.Name == "Demo.main"), "Acyclic template dependencies");

var width = new StringBuilder(header);
for (int i = 0; i < 257; i++)
    width.Append($"private T Id{i}<T>(T x){{return x;}} private int G{i}(int n){{return Id{i}<int>(n);}}\n");
width.Append(dead);
Check(Model(width.ToString()).Definitions.Any(d => d.Name == "Demo.main"), "Independent closed helpers");

const int depth = 4096;
var helpers = new StringBuilder();
for (int i = 0; i < depth; i++)
    helpers.Append($"T Relay{i}<T>(T x){{return Relay{i + 1}<T>(x);}}");
string prefix = helpers.ToString() + $"T Relay{depth}<T>(T x){{return ";
const string root = "int main(int n){return n;}";
var acyclic = DataCompiler.AnalyzeGive(Tree(prefix + "x;}" + root));
Check(acyclic.Scalar != null && acyclic.Diagnostics.IsEmpty && ScalarRunner.RunChecked(acyclic.Scalar, 7).Equals(7),
    "Deep open dependency chain");
var cyclic = DataCompiler.AnalyzeGive(Tree(prefix + "Relay0<T>(x);}" + root));
Check(cyclic.Scalar == null && cyclic.Diagnostics.Any(d => d.Code == "GV2083" && d.Span.Start == prefix.Length),
    "A closing call in an unused helper must be diagnosed at that call");
// Inferred edges must participate in the same search as explicit ones,
// including the edge that closes a cycle in an uncalled helper.
string implicitPrefix = prefix.Replace("<T>(x)", "(x)", StringComparison.Ordinal);
var implicitChain = DataCompiler.AnalyzeGive(Tree(implicitPrefix + "x;}" + root));
Check(implicitChain.Scalar != null && implicitChain.Diagnostics.IsEmpty &&
    ScalarRunner.RunChecked(implicitChain.Scalar, 7).Equals(7), "Deep inferred dependency chain");
var implicitCycle = DataCompiler.AnalyzeGive(Tree(implicitPrefix + "Relay0(x);}" + root));
Check(implicitCycle.Scalar == null && implicitCycle.Diagnostics.Any(d => d.Code == "GV2083" &&
    d.Span.Start == implicitPrefix.Length && d.Span.Length == "Relay0".Length),
    "Inferred cycle must point to the closing call");

// Force specialization of a chain large enough to require retained
// definitions, while fitting the package's definition table.
var concrete = new StringBuilder(header);
for (int i = 0; i < 320; i++)
    concrete.Append($"private T Relay{i}<T>(T x){{return Relay{i + 1}<T>(x);}}");
concrete.Append("private T Relay320<T>(T x){return x;}public int main(int n){return Relay0<int>(n);}");
var deepEntry = Model(concrete.ToString()).Link(["Demo.main"], [])["Demo.main"];
Check(new EntryRunner(deepEntry, (_, _) => throw new Exception()).RunChecked([11]).Equals(11),
    "Deep specialized helper chain");

string manyParameters = string.Join(",", Enumerable.Range(0, 100).Select(i => $"T p{i}"));
Check(DataCompiler.AnalyzeGive(Tree($"T ForwardWide<T>({manyParameters}){{return p0;}}" + root)).Diagnostics.IsEmpty,
    "An uninstantiated template does not consume model input slots");

string nestedType = string.Concat(Enumerable.Repeat("Box<", depth)) + "int" + new string('>', depth);
var layout = DataCompiler.AnalyzeGive(Tree("record Box<T>{T v;} " + nestedType + " F(int n){return n;}" + root));
Check(layout.Scalar == null && layout.Diagnostics.Any(d => d.Code == "GV2084" &&
    d.Message.Contains("label", StringComparison.Ordinal)), "Missing layout label diagnostic");

string Wrap(string before, string value, string after) => string.Concat(Enumerable.Repeat(before, depth)) +
    value + string.Concat(Enumerable.Repeat(after, depth));
void Open(string declaration, string? invalid = null)
{
    string text = declaration + root;
    var tree = Tree(text);
    Check(tree.Diagnostics.IsEmpty, "Open helper syntax");
    var analysis = DataCompiler.AnalyzeGive(tree);
    Check(invalid == null
        ? analysis.Scalar != null && analysis.Diagnostics.IsEmpty
        : analysis.Scalar == null && analysis.Diagnostics.Any(d => d.Code == "GV2082" &&
            d.Span.Start == text.IndexOf(invalid, StringComparison.Ordinal)),
        "Open helper binding " + string.Join(", ", analysis.Diagnostics.Take(2)));
}
Open("T Forward<T>(T x){return " + Wrap("(", "x", ")") + ";}");
Open("T Forward<T>(T x){return " + Wrap("(", "missing", ")") + ";}", "missing");
Open("T Forward<T>(T x){" + Wrap("{", "return x;", "}") + "}");
Open("T Forward<T>(T x){" + Wrap("{", "return missing;", "}") + "}", "missing");
Open("A Forward<A,B>(A x,B y){" + Wrap("{", "return x;", "}") + "}");
Open("T Forward<T>(T x){" + Wrap("{", "var local=x;", "}") + "return local;}", "local;}");
Open("T Forward<T>(T x){" + Wrap("{", "return x;", "}") + "var unreachable=x;}", "var unreachable");
Open("T Forward<T>(bool ok,T x){return " + Wrap("if(ok){", "x", "}else{x}") + ";}");
Open("A Forward<A,B>(A x,B y){return " + Wrap("(", "x", ")") + ";}");
Open("A Forward<A,B>(A x,B y){return " + Wrap("(", "missing", ")") + ";}", "missing");
Open("T Forward<T>(T x){return " + Wrap("Pass<T>(", "x", ")") + ";}T Pass<T>(T y){return y;}");

const string pass = "T Pass<T>(T y){return y;}";
Open("U Forward<U>(U x){return " + Wrap("Pass(", "x", ")") + ";}" + pass);
Open("U Forward<U>(U x){return " + Wrap("Pass(", "missing", ")") + ";}" + pass, "missing");
const string first = "A First<A,B>(A a,B b){return a;}";
Open("K Forward<K,V>(K x,V y){return " + Wrap("First(", "x", ",y)") + ";}" + first);
Open("K Forward<K,V>(K x,V y){return " + Wrap("First(", "First(x,missing)", ",y)") + ";}" + first, "missing");

// These branches join before the final return, so they stay statements.
const string join = "T Choose<T>(bool ok,T x){var answer=x;";
Open(join + Wrap("if(ok){", "answer=x;", "}") + "return answer;}");
Open(join + Wrap("if(ok){answer=x;}else{", "answer=missing;", "}") + "return answer;}", "missing");
Open("A Choose<A,B>(bool ok,A x,B y){var answer=x;" +
    Wrap("{if(ok){", "answer=x;", "}else{answer=x;}}") + "return answer;}");
Open(join + Wrap("if(ok){", "var hidden=x;", "}") + "return hidden;}", "hidden;}");
Open(join + Wrap("if(ok){", "if(ok){return x;}else{return answer;}var dead=x;", "}") +
    "return answer;}", "var dead");

var loops = string.Concat(Enumerable.Range(0, depth).Select(i => $"for(var i{i}=0;i{i}<1;i{i}++){{"));
string LoopBody(string inner) => join + loops + inner + new string('}', depth) + "var i0=x;return i0;}";
Open(LoopBody("if(ok){continue;}else{break;}"));
Open(LoopBody("i0=1;"), "i0=1");
Open(LoopBody("break;var afterExit=x;"), "var afterExit");
Open(LoopBody("var i0=x;"), "i0=x");

// Specialization strips the checked item annotation in the binding copy.
// The typed loop may be enclosed by an arbitrary number of lexical scopes.
const string typedLoop = "foreach(T item in xs){return item;}return seed;";
string First(string body) => "T First<T>(T[] xs,T seed){" + Wrap("{", body, "}") + "}";
Open(First(typedLoop.Replace("T item", "int item")), "int item");
var specialized = Model(header + "private " + First(typedLoop) +
    "public int main(int n){return First<int>(Append(int[](),n),-1);}").Link(["Demo.main"], [])["Demo.main"];
var typedRunner = new EntryRunner(specialized, (_, _) => throw new Exception());
Check(typedRunner.RunChecked([19]).Equals(19) && typedRunner.Run([19]).Equals(19),
    "Nested typed iteration lost its argument during specialization");

// A source can request inference without supplying valid evidence. Check
// the binding copy as well as the source profile, before model lowering.
void Inferred(string body, bool expected = true, bool requested = true)
{
    var tree = Tree("T Pass<T>(T x){return x;}int main(int n){" + body + "}");
    Check(tree.Diagnostics.IsEmpty && DataCompiler.UsesInferredCalls(tree.Root) == requested,
        "Inferred call source profile below enclosing syntax");
    var bound = DataCompiler.InferPrivateCalls(tree.Root);
    var call = bound.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == "Pass");
    Check(call.InferredArgument == (expected ? "int" : null) &&
        call.TypeArgument?.Text == (expected || !requested ? "int" : null), "Incorrect substitution under enclosing syntax");
}
Inferred("return " + Wrap("(", "Pass(n)", ")") + ";");
Inferred("return " + Wrap("(", "Pass(missing)", ")") + ";", false);
Inferred("return " + Wrap("(", "Pass<int>(n)", ")") + ";", false, requested: false);
const string missingInput = "T Pass<T>(T x){return x;}int main(int n){return (Pass(missing));}";
var refused = DataCompiler.BindGive(Tree(missingInput));
Check(refused.InferredArguments.IsEmpty && refused.Diagnostics.Any(d => d.Code == "MS5105" &&
    d.Span.Start == missingInput.IndexOf("missing", StringComparison.Ordinal) && d.Span.Length == "missing".Length),
    "An invalid producer must fail at the name without publishing a substitution");
Inferred("return " + Wrap("Combine(n+1,", "Pass(n)", ")") + ";");
Inferred("return " + Wrap("n switch { Value(v) => ", "Pass(n)", " }") + ";");
Inferred("return " + Wrap("n[", "Pass(n)", "]") + ";");
Inferred("return " + Wrap("if(n>0){", "Pass(n)", "}else{0}") + ";");
Inferred(Wrap("{", "return Pass(n);", "}"));
Inferred(Wrap("if(n>0){", "return Pass(n);", "}else{return n;}"));
var only = header + identity + "private const int Cost=Identity<int>(6); public int main(){return Cost;}";
var dataOnly = Model(only);
Check(dataOnly.Definitions.All(d => !d.Name.Contains("Identity", StringComparison.Ordinal)), "Builder leaked");
Check(dataOnly.Definitions.Single(d => d.Name == "Demo.Cost").Plan.Steps is [{ Activity.Literal: 6 }],
    "Missing evaluated constant");
var isolated = Tree("T Id<T>(T x){return x;} int main(int a){return Id<int>(a);}");
Check(DataCompiler.AnalyzeGive(isolated).Scalar is { } simple && ScalarRunner.Run(simple, 9).Equals(9),
    "Implicit private helper without a header");
var companion = new SourceText(header + identity, "Id.gv");
var caller = File(header + "public int main(){return Identity<int>(1);}");
var split = EntryPackage.Read(new GivePackage([companion, caller]).Model.Write());
var entry = new EntryRunner(split.Link(["Demo.main"], [])["Demo.main"], (_, _) => throw new Exception());
Check(entry.Run([]).Equals(1) && entry.RunChecked([]).Equals(1), "Namespace-private generic in a companion file");
Fails(() => _ = new GivePackage(GiveTextMode.LegacyExpansion, [caller, companion]), "GV2125");
Fails(() => _ = new GivePackage([caller]), "Demo.gv");
Fails(() => Model(header + identity + "public int main(int Identity){return Identity<int>(1);}"), "MS5104");
Fails(() => Model(header + identity + "public int main(int n){return Identity<int>(n+false);}"), "MS5108");
Check(!SyntaxTree.ParseText(isolated.ToFullString()).Root.UsesClosedGenerics, "Legacy parser activation");
Check(!Tree(header + "public int main(int n){return (n >> 1) + (n << 2);}").Root.UsesClosedGenerics,
    "Shift grammar activated generics");
Console.WriteLine($"PASS {checks} generic checks");
