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
const string slots = """
    private record Slots<T> { T a; T b; T c; T d; }
    private T At<T>(Slots<T> items, int i, T fallback) {
        return if (i==0){items.a}else{if(i==1){items.b}else{if(i==2){items.c}else{if(i==3){items.d}else{fallback}}}};
    }
    private Slots<T> With<T>(Slots<T> items, int i, T value) {
        return Slots<T>(if(i==0){value}else{items.a},if(i==1){value}else{items.b},
                        if(i==2){value}else{items.c},if(i==3){value}else{items.d});
    }
    """;
var code = header + slots + """
    private const Slots<int> X=With<int>(Slots<int>(1,2,3,4),2,33);
    public int main(int n){return At<int>(With<int>(X,1,22),n,-1);}
    """;
Expect(code, [(-1, -1), (0, 1), (1, 22), (2, 33), (3, 4), (4, -1)]);
Fails(() => Model(code.Replace("items.a", "items.missing")), "GV2082");

// The same declarations close over both scalars and other products without
// source duplication. Two pages of 4 x 4 hold exactly 32 cells.
string Page(int start) => "Slots<Slots<int>>(" + string.Join(",", Enumerable.Range(0, 4)
    .Select(row => "Slots<int>(" + string.Join(",", Enumerable.Range(start + row * 4, 4)) + ")")) + ")";
var pages = header + slots + $"""
    private const Slots<Slots<int>> First = {Page(100)};
    private const Slots<Slots<int>> Second = {Page(116)};
    """ + """
    public int main(int n) {
        var page = if(n<16){First}else{Second};
        var row = At<Slots<int>>(page,(n/4)%4,Slots<int>(-1,-1,-1,-1));
        return At<int>(row,n%4,-2);
    }
    """;
Expect(pages, [.. Enumerable.Range(0, 32).Select(n => ((object?)n, (object)(100 + n)))]);

static string Family(string name, string read, string write, int size)
{
    string[] labels = Enumerable.Range(0, size).Select(n => "item" + n).ToArray();
    string fields = string.Join(" ", labels.Select(label => "E " + label + ";"));
    string test = "fallback";
    for (int i = size - 1; i >= 0; i--) test = $"if(i=={i}){{x.{labels[i]}}}else{{{test}}}";
    string update = string.Join(",", labels.Select((label, i) => $"if(i=={i}){{v}}else{{x.{label}}}"));
    return $"private record {name}<E>{{{fields}}}\n" +
        $"private U {read}<U>({name}<U> x,int i,U fallback){{return {test};}}\n" +
        $"private {name}<V> {write}<V>({name}<V> x,int i,V v){{return {name}<V>({update});}}\n";
}
string wide = header + Family("Octet", "Pick", "Set", 8) + """
    private const Octet<int> Data=Set<int>(Octet<int>(0,1,2,3,4,5,6,7),6,66);
    public int main(int n) {return Pick<int>(Set<int>(Data,7,77),n,123);}
    """;
Expect(wide, [.. Enumerable.Range(-1, 10).Select(n => ((object?)n, (object)(n switch { 6 => 66, 7 => 77, < 0 or > 7 => 123, _ => n })))]);
Expect(header + slots + """
    private record Rate { int cents; int other; requires Good; }
    private bool Good(int cents,int other){return cents>0;}
    public int main(int n) {
        var source=Slots<Rate>(Rate(1,2),Rate(2,3),Rate(3,4),Rate(4,5));
        var modified=With<Rate>(source,2,Rate(-1,1/0));
        return At<Rate>(modified,n,Rate(20,1/0)).cents;
    }
    """, [(0, 1), (1, 2), (2, typeof(ContractException)), (3, 4), (4, 20)]);
Expect(header + slots + """
    public int main(int n) {
        var updated=With<int>(Slots<int>(7,8,1/0,10),2,9);
        return At<int>(updated,n,1/0);
    }
    """, [(0, 7), (1, 8), (2, 9), (3, 10), (4, typeof(DivideByZeroException))]);

// No explicit closed product occurs in the source. The helper body and
// return type alone must request and register the right concrete layouts.
const string carriers = """
    private record Cell<A>{A inner;}
    private record Other<B>{B inner;}
    """;
Expect(header + """
    public int main(int n){return Forward<int>(n).inner + Hidden<int>(n);}
    private Cell<A> Forward<A>(A arg){return Wrap<A>(arg);}
    private Cell<B> Wrap<B>(B v){return Cell<B>(v);}
    private D Hidden<D>(D v){return (Other<D>(v)).inner;}
    """ + carriers, [(7, 14), (-9, -18), (int.MaxValue, typeof(OverflowException))]);
Expect(header + slots + """
    private Slots<E> Patch<E>(Slots<E> s,int pos,E v){return With<E>(s,pos,v);}
    private X Relay<X>(Slots<X> s,int idx,X d,bool pick){
        if (pick){return At<X>(s,idx,d);}else{return (s).c;}
    }
    public int main(int n){
        var x=Patch<int>(Slots<int>(0,1,2,3),2,44);
        return Relay<int>(x,n,88,n!=0);
    }
    """, [(0, 44), (1, 1), (2, 44), (3, 3), (-1, 88)]);
Expect(header + carriers + """
    private T Choose<T>(Cell<T> x, int i, int j, T d){
        return if(i<j){if(i>=-2147483648){x.inner}else{d}}else{if(j<=i){d}else{x.inner}};
    }
    public int main(int n){return Choose<int>(Cell<int>(3),n,0,4);}
    """, [(int.MinValue, 3), (-1, 3), (0, 4), (int.MaxValue, 4)]);
Expect(header + carriers + """
    private string mainHelper(){return Make<string>("ok").inner;}
    private Cell<T> Make<T>(T x){return Cell<T>(x);}
    public string main(){return mainHelper();}
    """, [(null, "ok")]);
const string dead = "public int main(){return 0;}";
void Reject(string decl, string issue = "GV2082", string entry = dead)
{
    string source = header + carriers + decl + entry;
    var tree = Tree(source);
    Check(tree.Diagnostics.IsEmpty, "Invalid test syntax " + source + "\n" + string.Join("\n", tree.Diagnostics));
    var diagnostics = DataCompiler.BindGive(tree).Diagnostics;
    Check(diagnostics.Any(d => d.Code == issue), $"Expected {issue} on {source}\n" + string.Join("\n", diagnostics));
    Fails(() => Model(source), issue);
}
foreach (string body in new[]{
    "x.missing","(x).missing","x.inner.inner","v.inner","x.inner+v","x.inner==v","x","i","1",
    "if(x.inner==0){v}else{x.inner}","if(i==v){v}else{x.inner}","if(v){v}else{x.inner}",
    "if(i==0){x.inner}else{1}","if(i==0){v}else{if(i==1){v}else{x}}",
    "if(i==18446744073709551616){v}else{x.inner}","if(i==18446744073709551616u){v}else{v}",
    "if(v==2147483648){v}else{x.inner}","if(v==0u){v}else{v}",
    "if(i+v==2){x.inner}else{v}","if(v-1==2){x.inner}else{v}",
    "Cell<T>(i).inner","Cell<T>(v,v).inner","Cell<T>().inner","Cell<int>(i).inner",
    "ReadText(input.secret)", "At<int>(x,i,v)"
}) Reject($"private T At<T>(Cell<T> x,int i,T v){{return {body};}}");
// The declared width governs later arithmetic even when the initializer
// and every update have a narrower type.
const string widened = """
    private T Wide<T>(T yes,T no,int n){
        long x=n;
        return if(x+1==2147483648){yes}else{no};
    }
    """;
Expect(header + widened + dead, [(null, 0)]);
Expect(header + widened + """
    private record Ticket { int value; }
    public int main(int n){return Wide<Ticket>(Ticket(7),Ticket(9),n).value;}
    """, [(int.MaxValue, 7), (int.MinValue, 9)]);
Expect(header + widened + "public int main(int n){return Wide(41,13,n);}",
    [(int.MaxValue, 41), (0, 13)]);
Expect(header + """
    private A Pick<A,B>(A yes,A no,B key,int n){
        byte tag=((255));
        long x=0;
        if(n>0){tag=1;x=n;}
        return if(tag==1 && x+1==2147483648){yes}else{no};
    }
    public int main(int n){return Pick<int,bool>(3,5,true,n);}
    """, [(int.MaxValue, 3), (1, 5), (0, 5)]);
Expect(header + """
    private T Last<T>(T yes,T no,int n){
        long x=0;
        for(var i=0;i<n;i++){x=i;}
        return if(x==2){yes}else{no};
    }
    public int main(int n){return Last<int>(17,19,n);}
    """, [(3, 17), (0, 19)]);
Reject("private T Bad<T>(T v,long n){int x=n;return v;}");
Reject("private T Bad<T>(T v){long x=v;return v;}");
Reject("private T Bad<T>(T v){T x=1;return x;}");
Reject("private T Bad<T>(T v){byte x=256;return v;}");
Reject("private T Bad<T>(T v,int n){byte x=1;x=n;return v;}");
Reject("private A Bad<A,B>(A v,B key){byte x=1;x=256;return v;}");

// A known integer keeps ordinary width and comparison rules inside an open
// helper. Check the dormant declaration and both sides of the zero boundary.
foreach (var (body, zero, nonzero) in new[]
{
    ("if(i==2147483648){v}else{x.inner}", 4, 4),
    ("if(i==0u){v}else{v}", 8, 8),
    ("if(i==0u){v}else{x.inner}", 8, 4),
    ("if(i){x.inner}else{v}", 8, 4)
})
{
    string decl = $"private T At<T>(Cell<T> x,int i,T v){{return {body};}}";
    Expect(header + carriers + decl + dead, [(null, 0)]);
    Expect(header + carriers + decl + "public int main(int i){return At(Cell<int>(4),i,8);}",
        [(int.MinValue, nonzero), (0, zero), (1, nonzero), (int.MaxValue, nonzero)]);
}
// Integer arithmetic is available without assuming anything about T.
Expect(header + carriers + """
    private T At<T>(Cell<T> x,int i,T v){return if(i+1==2){x.inner}else{v};}
    private T Before<T>(Cell<T> x,int i,T v){return if(i-1==0){x.inner}else{v};}
    public int main(int n){return At<int>(Cell<int>(4),n,2)+Before<int>(Cell<int>(1),n,0);}
    """, [(1,5), (0,2), (int.MaxValue,typeof(OverflowException)), (int.MinValue,typeof(OverflowException))]);
const string self = "private T Pick<T>(T v,T alt){return if(v==v){v}else{alt};}";
Expect(header + self + "public int main(int n){return Pick<int>(n,1/0);}", [(2, 2), (-9, -9)]);
Reject("private record Raw{int value;}" + self, "GV2089",
    "public int main(){return Pick<Raw>(Raw(3),Raw(0)).value;}");
Reject("private bool Ignored<T>(T a,T b){return true;}", "GV2085");
Reject("private bool Bad<T>(T a,int b){return a==b;}");
Reject("private bool Bad<T>(T a,T b){return a<b;}");
Reject("private T Bad<T>(T v){return v.inner;}", entry: "public int main(){return Bad<Cell<int>>(Cell<int>(3)).inner;}");
Reject("private Cell<T> Bad<T>(Other<T> x){return x;}");
Reject("private Cell<T> Bad<T>(T x){return Other<T>(x);}");
Reject("private Cell<T> Bad<T>(T x){return Cell<T>(if(x==1){x}else{x});}");
Reject("private Cell<T> Bad<T>(T x){return x;}");
Reject("private Cell<T> Bad<T>(T x){return Bad<T>(x);}", "GV2083");
Reject("private T Bad<T>(Cell<T> x){return Again<T>(x);}private U Again<U>(Cell<U> x){return Bad<U>(x);}", "GV2083");
Reject("private T Bad<T>(Cell<T> x){return Use<T>(x);}private U Use<U>(Other<U> x){return x.inner;}");
Reject("private T Bad<T>(Cell<T> x){return Use<T>(x.inner);}private U Use<U>(Cell<U> x){return x.inner;}");
Reject("private T Bad<T>(Cell<int> x,T v){return v;}", "GV2085");
Reject("private T Bad<T>(Cell<Z> x,T v){return v;}", "GV2085");
Reject("private Cell<Cell<T>> Bad<T>(T x){return x;}", "GV2085");
Reject("private Cell<T> Bad<T>(int x){return Cell<T>(x);}", "GV2085");
Reject("private int Bad<T>(Cell<T> x){return 1;}", "GV2085");
Reject("private T Bad<T>(Cell<T> x,long[] n){return x.inner;}", "GV2085");
Expect(header + carriers + """
    private T ReadWide<T>(Cell<T> x,long n){return x.inner;}
    public int main(int n){return ReadWide(Cell<int>(n),9223372036854775807L);}
    """, [(1,1),(int.MinValue,int.MinValue)]);

// Eight independently named fields of four-cell values form one 32-cell product.
var rows = string.Join(",", Enumerable.Range(0, 8).Select(row =>
    "Slots<int>(" + string.Join(",", Enumerable.Range(4 * row, 4)) + ")"));
var matrix = header + slots + Family("Table", "Row", "Patch", 8) +
    $"private const Table<Slots<int>> Matrix=Table<Slots<int>>({rows});\n" + """
    public int main(int n) {
        var x = Row<Slots<int>>(Matrix,n/4,Slots<int>(-1,-1,-1,-1));
        return At<int>(x,n%4,-2);
    }
    """;
Expect(matrix, [.. Enumerable.Range(0, 32).Select(n => ((object?)n, (object)n)), (32, -1), (-1, -2)]);

// Read-only open signatures, edits and compile-time calls keep source coordinates.
var syntax = Tree(code);
var update = syntax.Root.Functions.Single(f => f.Name.Text == "With");
Check(update.ReturnType is { Text: "Slots<T>" } r &&
    code.Substring(r.Span.Start, r.Span.Length) == r.Text && update.TypeParameter!.Text == "T" &&
    syntax.ToFullString() == code, "Lost application result syntax.");
var stale = new GivePackage([File(code.Replace(",2,33)", ",2,34)"))], previous: new GivePackage([File(code)]));
var replay = new EntryRunner(stale.Model.Link(["Demo.main"], [])["Demo.main"], (_, _) => throw new Exception());
Check(replay.RunChecked([2]).Equals(34) && replay.Run([2]).Equals(34), "Stale generic constant.");
var changed = code.Replace("items.a", "items.unknown");
var problem = DataCompiler.BindGive(Tree(changed)).Diagnostics.Single(d => d.Code == "GV2082");
Check(changed.Substring(problem.Span.Start, problem.Span.Length) == "unknown", "Wrong field location.");
Fails(() => Model(code.Replace(",2,33)", ",2,1/0)")), "GV2015");
Expect(code.Replace(",2,33)", ",5,1/0)"), [(2, 3)]);
Expect(header + carriers + """
    private record string {int id;}
    private record uint {int id;}
    private Cell<T> Make<T>(T x){return Cell<T>(x);}
    public int main(){return Make<string>(string(2)).inner.id+Make<uint>(uint(5)).inner.id;}
    """, [(null, 7)]);

var models = Model(pages);
Check(models.Definitions.Count(d => d.Name.StartsWith("Demo.At_of_", StringComparison.Ordinal)) == 2,
    "Expected distinct scalar and product specializations.");
const string staged = header + slots + """
    private const int Answer=At<int>(With<int>(Slots<int>(1,2,3,4),1,20),1,1/0);
    public int main(){return Answer;}
    """;
Expect(staged, [(null, 20)]);
Check(Model(staged).Definitions.All(d => !d.Name.Contains("_of_", StringComparison.Ordinal)),
    "Build-only operation escaped.");
Reject("private T Test<T>(Cell<T> x, bool ok){return if(ok==1){x.inner}else{x.inner};}");
Expect(header + carriers + "private T Test<T>(Cell<T> x, int i){return if(i){x.inner}else{x.inner};}" +
    "public int main(int i){return Test<int>(Cell<int>(4),i);}", [(0, 4), (1, 4)]);
Reject("private T Test<T>(Cell<T> x, int i){return if(x){x.inner}else{x.inner};}");
Reject("private T Test<T>(Cell<T> x, int i){return if(x.inner){x.inner}else{x.inner};}");
Reject("private T Test<T>(Cell<T> x, int i){return if(i>0){x.inner}else{Test<int>(x,i)};}");
Reject("private Cell<T> Test<T>(T v,bool ok){return if(ok){Cell<T>(v)}else{Other<T>(v)};}");
Reject("private T Test<T>(Cell<T> x, int i){return if(i>0){x.inner}else{x.absent};}");
Reject("private T Test<T>(Cell<T> x){return Later<T>(x,1);}private U Later<U>(Cell<U> x,bool ok){return x.inner;}");
Console.WriteLine($"PASS {checks} generic operation checks");
