// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

var source = File.ReadAllText("examples/give/Decimal.gv");
var wire = GiveModule.Create("Decimal", SyntaxTree.ParseText(source)).Write();
var library = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
ScalarPlan Compile(string src, GiveModule? module = null)
{
    var tree = SyntaxTree.ParseText(src);
    var result = (module?.Link(tree) ?? DataCompiler.BindGive(tree)).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(src + "\n" + string.Join("\n", result.Diagnostics));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
}

ScalarPlan Stage(string name) => Compile(File.ReadAllText($"Experiments/RecordInputChecks/{name}.gv"), library);
var parse = Stage("Parse");
var fee = Stage("Fee");
var add = Stage("Add");
var format = Stage("Format");
var composition = ScalarComposition.Create(
    [new("Parse", parse), new("Fee", fee), new("Add", add), new("Format", format)],
    [new("Total", ["Parse", "Fee", "Add", "Format"]), new("Normalize", ["Parse", "Format"])]);
var restored = ScalarComposition.Read(Encoding.UTF8.GetBytes(composition.Write()));
if (args is ["export"])
{
    Console.WriteLine(restored.Write());
    return;
}
if (args is ["demo", var input])
{
    Console.WriteLine(CompositionRunner.Run(restored, "Total", input));
    return;
}
if (args.Length > 0) throw new ArgumentException("Expected no arguments, export or demo PRICE");

int checks = 0;
void Check(bool valid, string label)
{
    if (!valid) throw new Exception(label);
    checks++;
}

void Throws<T>(Action run) where T : Exception
{
    try { run(); }
    catch (T) { checks++; return; }
    throw new Exception("Expected " + typeof(T).Name);
}

PublishedRecord Value(string type, params (string Key, object Value)[] fields) =>
    new(type, fields.ToDictionary(p => p.Key, p => p.Value));

// Every owned handoff rechecks children and enclosing validators before
// entering the body, including a body that would not otherwise read the input.
const string treeTypes = """
    record Node { int id; bytes data; requires ValidNode; }
    record Pair { Node first; Node last; int delta; requires Ordered; }
    bool ValidNode(int id, bytes data) { return id >= 0 && ByteCount(data) == 1; }
    bool Ordered(Node first, Node last, int delta) { return first.id <= last.id; }
    """;
var nestedIdentity = Compile(treeTypes + "Pair main(Pair p){return p;}");
var ignore = Compile(treeTypes + "int main(Pair p){return 42;}");
var calc = Compile(treeTypes + "int main(Pair p){return p.last.id - p.first.id + p.delta;}");
var nestedProvider = Compile(treeTypes + "Pair main(int n){return Pair(Node(1,Byte(42)),Node(n,Byte(10)),1);}");
const string nestedType = "record.Pair.first.(Node.id.int.data.bytes).last.(Node.id.int.data.bytes).delta.int";
Check(nestedIdentity.Version == ScalarPlan.NestedSchema && nestedIdentity.Input == nestedType &&
    nestedIdentity.Output == nestedType && nestedProvider.Output == nestedType, "Nested descriptor");
string origin = new string('c', 64);
var nestedApp = ScalarComposition.Create([new("First", nestedProvider, null, origin),
    new("Second", calc, origin)], [new("Data.Read", ["First"]), new("Data.Total", ["First","Second"])]);
Check(CompositionRunner.Run(nestedApp, "Data.Total", 5) is 5, "Nested handoff");
var assembled = new GivePackage([new("""
    namespace Route; import Data;
    int GetId(Node n){return n.id;}
    public int Difference(int v){var p=Read(v);return GetId(p.last)-p.first.id+p.delta;}
    """)], library: nestedApp).Model;
var linked = EntryPackage.Read(assembled.Write()).Link(["Route.Difference"], [])["Route.Difference"];
var runner = new EntryRunner(linked, (_,_) => throw new Exception());
Check(runner.Run([42]) is 42 && runner.RunChecked([43]) is 43, "Nested package field offset");
byte[] payload = [7];
PublishedRecord Pair(int a, int b) => Value("Pair",
    ("last",Value("Node",("id", b),("data",payload))), ("delta",2),
    ("first",Value("Node",("id", a),("data",payload))));
foreach (var run in new Func<ScalarPlan,object?,object>[] { ScalarRunner.Run, ScalarRunner.RunChecked })
{
    Check(run(calc, Pair(1,5)) is 6, "Nested input fields");
    Throws<ContractException>(() => run(ignore, Pair(-1,5)));
    Throws<ContractException>(() => run(ignore, Pair(5,4)));
    Throws<InvalidDataException>(() => run(ignore, Value("Pair", ("first",1), ("last",2), ("delta",3))));
    var result = (PublishedRecord)run(nestedIdentity, Pair(1,5));
    ((byte[])((PublishedRecord)result.Fields["first"]).Fields["data"])[0] = 0;
    Check(payload[0] == 7 && ((byte[])((PublishedRecord)result.Fields["last"]).Fields["data"])[0] == 7,
        "Nested ownership");
}
foreach (var malformed in new[] { "record.P.x.()", "record.P.x.(A.y.int", "record.P.x.(A.y.int))",
    "record.P.x.(P.y.int)", "record.P.x.(A.y.int).z.(A.y.long)", "record.P.x.(A.y.view)",
    "record.P.x.(A.y.int).x.bool", "record.P.x.(A.y.int).", "record.P.x.((A.y.int))" })
    Throws<InvalidDataException>(() => RecordLayout.Parse(malformed));
Throws<InvalidDataException>(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(
    nestedIdentity.Write().Replace(ScalarPlan.NestedSchema, ScalarPlan.BooleanSchema))));
const string money = "record.Decimal.coefficient.long.scale.int";
Check(parse.Output == money && parse.Version == ScalarPlan.RecordSchema, "Changed publication ABI");
Check(fee.Input == money && add.Output == money && format.Input == money, "Decimal labels");
Check(fee.Output == "record.PriceAndFee.coefficient.long.scale.int.feeCents.long" && add.Input == fee.Output,
    "Pair layout");
Check(new[] { fee, add, format }.All(p => p.Version == ScalarPlan.RecordInputSchema), "Record input schema");
var invalidScale = Value("Decimal", ("scale", 19), ("coefficient", 42L));
var valid = Value("Decimal", ("scale", 2), ("coefficient", 42L));
var identity = Compile("Decimal main(Decimal d){return d;}", library);
var constant = Compile("int main(Decimal d){return 5;}", library);
var ignored = Compile("int main(Decimal d){return Recover(1/0,5);}", library);
var captured = Compile("IntResult main(Decimal d){return Attempt(1/0);}", library);
var strict = Compile("serial int main(Decimal d){var z=1/0;return 0;}", library);
var sameName = Compile("record Decimal{long coefficient;int scale;} Decimal main(){return Decimal(7,19);}");
var crossing = ScalarComposition.Create([new("Source", sameName), new("Sink", constant)],
    [new("Check", ["Source", "Sink"])]);
var guarded = Compile("""
    shape Base { bytes data; requires HasByte; }
    shape Tagged extends Base { int tag; requires Matches; }
    record Envelope extends Tagged { int unrelated; }
    int HasByte(bytes data){return ByteCount(data);}
    int Matches(bytes data,int tag){return if(ByteAt(data,0)-tag){0}else{1};}
    int main(Envelope e){return e.unrelated;}
    """);
var passthrough = Compile("""
    record Mixed {int count; long amount; text title; bytes data; lines names;}
    Mixed main(Mixed m){return m;}
    """);
var getBytes = Compile("record Buf{bytes data;} bytes main(Buf b){return b.data;}");
var getLines = Compile("record Names{lines names;} lines main(Names n){return n.names;}");
var counting = Compile("record Counter{long n;} long main(Counter c){return c.n+1;}");
var tuple = Compile("record P{int x;} PResult main(P p){return Attempt(P(1/p.x));}");
var withFold = Compile("""
    shape Bag {bytes data;requires SumPositive;}
    record Box extends Bag {}
    int Plus(int s,int n){return s+n;}
    int SumPositive(bytes data){return FoldBytes(data,0,Plus);}
    int main(Box box){return 1;}
    """);
var fallback = Compile("record P{int n;} P main(P p){return Recover(P(6/p.n),p);}");
var sized = Compile("record Wide{" + string.Concat(Enumerable.Range(0,64).Select(i => $"int n{i};")) +
    "} Wide main(Wide w){return w;}");
var wideValue = Value("Wide", Enumerable.Range(0,64).Select(i => ("n"+i, (object)i)).ToArray());
foreach (bool allChecks in new[] { true, false })
{
    object Run(ScalarPlan p, object? x = null) =>
        allChecks ? ScalarRunner.RunChecked(p, x) : ScalarRunner.Run(p, x);
    object Call(ScalarComposition c, string entry, object? x = null) =>
        allChecks ? CompositionRunner.RunChecked(c, entry, x) : CompositionRunner.Run(c, entry, x);

    var price = (PublishedRecord)Run(parse, "1.345");
    Check(price.Type == "Decimal" && price.Fields["coefficient"] is 1345L && price.Fields["scale"] is 3,
        "Parsed Decimal");
    var pair = (PublishedRecord)Run(fee, price);
    Check(pair.Fields["feeCents"] is 10L, "Fee");
    Check(Run(format, Run(add, pair)) is "1.445", "Direct record handoff");
    Check(Call(restored, "Normalize", "-0001.000") is "-1.000", "Shared plans");
    Check(Call(restored, "Total", "0.20") is "0.22" && Call(restored, "Total", "-0.600") is "-0.640",
        "Ties to even");
    for (int n = -250; n <= 250; n++)
    {
        var raw = n / 1000m;
        var expected = raw + decimal.Round(raw * 0.075m, 2, MidpointRounding.ToEven);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Check(Equals(Call(restored, "Total", raw.ToString("F3", culture)), expected.ToString("F3", culture)), "Fee total");
    }

    Check(Run(format, valid) is "0.42", "Input order");
    Check(Run(format, Run(identity, valid)) is "0.42", "Record identity");
    foreach (var p in new[] { fee, identity, constant, ignored, captured, strict, format })
        Throws<ContractException>(() => Run(p, invalidScale));
    Throws<DivideByZeroException>(() => Run(strict, valid));
    try
    {
        Call(crossing, "Check");
        throw new Exception("Weaker producer bypassed consumer");
    }
    catch (CompositionException ex) when (ex.Part == "Sink" && ex.Ordinal == 1 && ex.GetBaseException() is ContractException)
    {
        checks++;
    }

    foreach (var bad in new object?[] { null, 1, new object[] { 42L, 2 }, new PublishedRecord("Decimal", null!),
        Value("Other", ("scale", 2), ("coefficient", 42L)),
        Value("Decimal", ("coefficient", 42L)),
        Value("Decimal", ("scale", 2), ("coefficient", 42L), ("extra", 0)),
        Value("Decimal", ("scale", 2), ("coefficient", 42)),
        Value("Decimal", ("scale", 2L), ("coefficient", 42L)),
        Value("Decimal", ("scale", null!), ("coefficient", 42L)),
        new PublishedRecord("Decimal", new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase)
            { ["Scale"] = 2, ["coefficient"] = 42L }) })
        Throws<InvalidDataException>(() => Run(constant, bad));

    PublishedRecord Envelope(byte[] data, int tag) =>
        Value("Envelope", ("data",data), ("tag",tag), ("unrelated",8));
    Throws<ContractException>(() => Run(guarded, Envelope([], 0)));
    Throws<ContractException>(() => Run(guarded, Envelope([9], 0)));
    Check(Run(guarded, Envelope([9], 9)) is 8, "Inherited validator order");
    Throws<ContractException>(() => Run(withFold, Value("Box", ("data", new byte[1]))));
    Check(Run(withFold, Value("Box", ("data", new byte[]{3}))) is 1, "Validator fold");
    Check(Run(counting, Value("Counter", ("n", long.MinValue))) is long min && min == long.MinValue + 1, "Long width");
    Throws<OverflowException>(() => Run(counting, Value("Counter", ("n", long.MaxValue))));
    Check(Run(tuple, Value("P", ("x",0))) is PublishedResult { Error: 2, Value: null }, "Record result");
    Check(((PublishedRecord)Run(fallback, Value("P", ("n",0)))).Fields["n"] is 0, "Record fallback");
    Check(((PublishedRecord)Run(sized, wideValue)).Fields["n63"] is 63, "64-field boundary");

    byte[] bytes = [12];
    string[] lines = ["original"];
    var mixed = Value("Mixed", ("names", lines), ("data", bytes), ("title","café"), ("amount", long.MaxValue), ("count", -3));
    var output = ((PublishedRecord)Run(passthrough, mixed)).Fields;
    var echoedBytes = (byte[])Run(getBytes, Value("Buf", ("data", bytes)));
    var echoedLines = (string[])Run(getLines, Value("Names", ("names", lines)));
    bytes[0] = 1;
    lines[0] = "changed";
    Check(echoedBytes[0] == 12 && echoedLines[0] == "original", "Borrowed input escaped");
    Check(((byte[])output["data"])[0] == 12 && ((string[])output["names"])[0] == "original" &&
        output["title"] is "café" && output["count"] is -3 && output["amount"] is long.MaxValue, "Owned fields");
    Throws<InvalidDataException>(() => Run(getBytes, Value("Buf", ("data", new byte[1048577]))));
    Throws<InvalidDataException>(() => Run(getLines, Value("Names", ("names", new string[] { null! }))));
}

Check(ScalarRunner.TryRun<string>(format, invalidScale) is ScalarResult<string>.Failure {Kind:ScalarFailure.Contract},
    "TryRun revalidation");
Check(ScalarRunner.Trace(constant, invalidScale).Failure == ScalarFailure.Contract, "Replay revalidation");

// The exported schema identifies the ordered layout. A different type,
// field order, field name or integer width must never connect silently.
foreach (string fields in new[] { "long coefficient;int scale;", "int scale;long coefficient;",
    "long units;int scale;", "int coefficient;int scale;" })
{
    string name = fields == "long coefficient;int scale;" ? "Other" : "Decimal";
    var sink = Compile($"record {name}{{{fields}}} int main({name} x){{return 0;}}");
    Throws<InvalidDataException>(() => ScalarComposition.Create(
        [new("Parse",parse),new("Sink",sink)], [new("Mismatch",["Parse","Sink"])]));
}
foreach (string sourceText in new[] {
    "interface I{int n;} int main(I i){return i.n;}",
    "shape S{int n;} int main(S s){return s.n;}",
    "int main(IntResult r){return r.ok;}",
    "int main(IntOption r){return r.hasValue;}",
    "record P{int n;} int main(PResult p){return p.ok;}" })
    Check(DataCompiler.AnalyzeGive(SyntaxTree.ParseText(sourceText)).Diagnostics.Any(d => d.Code == "GV3000"),
        "Unsupported input: " + sourceText);

var simple = Compile("record P{int n;} int main(P p){return p.n;}");
string json = simple.Write();
void RejectWire(string oldText, string replacement)
{
    string changed = json.Replace(oldText, replacement, StringComparison.Ordinal);
    if (changed == json) throw new Exception("Missing wire fixture " + oldText);
    Throws<InvalidDataException>(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(changed)));
}
RejectWire(ScalarPlan.RecordInputSchema, ScalarPlan.RecordSchema);
foreach (string bad in new[] { "record.", "record.P", "record.P.", "record.P.n", "record.P.n.view",
    "record.P..int", "record.4P.x.int", "record.P.3n.int", "record.P.n.int.n.int", "record.P.n.long",
    "record.P." + new string('a', 201) + ".int",
    "record.P" + string.Concat(Enumerable.Range(0,65).Select(i => $".n{i}.int")) })
    RejectWire("record.P.n.int",bad);
foreach (string field in new[] { "Field.1", "Field.00", "Field.+0", "Field.-1", "Field.", "Copy", "Parameter" })
    RejectWire("Field.0", field);

var parameter = simple.Body.Steps[0].Activity;
Throws<InvalidDataException>(() => new ScalarPlan(Plan.Create([parameter], 1)));
var illegalStep = Plan.Create([parameter, new Activity(2, Form.Argument, "Parameter", "int", [], [], [], Literal:1)], 2);
Throws<InvalidDataException>(() => new ScalarPlan(simple.Body, [new NamedPlan("Invalid", illegalStep)]));

Console.WriteLine($"PASS {checks} checks for record inputs, validation, wire labels, ownership and Decimal composition");
