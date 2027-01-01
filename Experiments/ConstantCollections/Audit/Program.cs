// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string split = """SplitLines("é\r\n🦋\n")""";
const string seed = $"private const lines Seed={split};";
const string types = """
    private record Sheet { lines rows; }
    private record Book { Sheet left; Sheet right; }
    """;
string[] rows = ["é", "🦋", ""];
int pairs = 0;
void Check(bool value, string why)
{
    if (!value) throw new Exception(why);
}

GivePackage Build(SourceText source, GiveConstantLimits cap, GivePackage? old = null) =>
    new([source], old, entries:["Audit.main"], budget:new() { Constants = cap });

SourceText ProgramOf(string declarations, string expression, string type = "lines") =>
    new($"namespace Audit; {declarations} public {type} main(){{return {expression};}}", "Audit.gv");

void Case(string label, SourceText source, string[] expected, int data, int output)
{
    var warm = Build(source, new());
    var encoded = warm.Model.Write();
    var restored = EntryPackage.Read(encoded);
    var linked = restored.Link(["Audit.main"], [])["Audit.main"];
    var runner = new EntryRunner(linked, (_, _) => throw new Exception("host"));
    var first = (string[])runner.RunChecked([], default, new IterationOptions(0));
    Check(first.SequenceEqual(expected), label + " wrong rows");
    if (first.Length > 0) first[0] = "changed";
    Check(((string[])runner.RunChecked([])).SequenceEqual(expected), label + " mutable result");
    var tree = SyntaxTree.ParseGiveText(source);
    var exact = new GiveConstantLimits(DataBytes:data, OutputBytes:output);
    var scalar = DataCompiler.BindGive(tree, GiveTextMode.Inline, false, exact).Plan();
    var plan = scalar.Scalar ?? throw new Exception(label + " " + string.Join(" ", scalar.Diagnostics));
    Check(((string[])ScalarRunner.RunChecked(plan)).SequenceEqual(expected), label + " scalar");

    string Run(GiveConstantLimits limits, GivePackage? prior)
    {
        try
        {
            var package = Build(source, limits, prior);
            Check(package.Model.Write().SequenceEqual(encoded), label + " changed model");
            if (prior != null) Check(package.Rebound.IsEmpty, label + " cache miss");
            return "ok";
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("GV2080")) { return ex.Message; }
    }

    foreach (int d in new[] {data-1, data})
    foreach (int o in new[] {output-1, output})
    foreach (int s in new[] {0, 10000})
    {
        var cap = new GiveConstantLimits(s, 0, d, o);
        var clean = Run(cap, null);
        var cached = Run(cap, warm);
        Check(clean == cached, label + " diagnostic drift");
        bool ok = d == data && o == output && s != 0;
        Check((clean == "ok") == ok, $"{label} {cap} {clean}");
        var single = DataCompiler.BindGive(tree, GiveTextMode.Inline, false, cap);
        Check(single.Diagnostics.IsEmpty == ok, label + " scalar admission drift");
        if (!ok)
        {
            string option = s == 0 ? "slots" : d != data ? "bytes" : "output";
            Check(clean.Contains("--const-" + option), label + " " + clean);
            Check(single.Diagnostics.First().Message.Contains("--const-" + option), label + " scalar resource");
        }
        pairs++;
    }
    Console.WriteLine($"PASS {label} data={data} output={output}");
}

// Input has nine UTF-8 bytes. Three length prefixes and six payload bytes
// freeze to 18 bytes. Production and the split scan bring the first cost to 36.
Case("split", ProgramOf(seed, "Seed"), rows, 36, 18);
Case("alias", ProgramOf(seed + "private const lines Saved=Seed;", "Saved"), rows, 54, 36);
Case("local", ProgramOf($$"""
    private lines Twice(lines x){return AppendLines(x,x);}
    private const lines Saved=Twice({{split}});
    """, "Saved"), [..rows, ..rows], 108, 36);
Case("repeat", ProgramOf(seed + "private const lines Saved=AppendLines(Seed,Seed);", "Saved"),
    [..rows, ..rows], 126, 54);
Case("two calls", ProgramOf($$"""
    private lines Make(){return {{split}};}
    private const lines Saved=AppendLines(Make(),Make());
    """, "Saved"), [..rows, ..rows], 135, 36);
Case("nested alias", ProgramOf(types + $$"""
    private Book Pair(lines x){return Book(Sheet(x),Sheet(x));}
    private const Book Saved=Pair({{split}});
    """, "Saved.left.rows"), rows, 36, 36);
Case("dormant", ProgramOf(types + $$"""
    private const lines Saved=Book(Sheet({{split}}),Sheet(Require(false,SplitLines("bad")))).left.rows;
    """, "Saved"), rows, 36, 18);
Case("decoder fault", ProgramOf("""
    private const lines Saved=Recover(SplitLines(DecodeUtf8(Unhex("ff"))),SplitLines(""));
    """, "Saved"), [""], 10, 4);


void Reject(SourceText source, GiveConstantLimits cap, string code, string detail)
{
    var binding = DataCompiler.BindGive(SyntaxTree.ParseGiveText(source), GiveTextMode.Inline, false, cap);
    Check(binding.Diagnostics.Any(d => d.Code == code && d.Message.Contains(detail)),
        "scalar " + string.Join(" ", binding.Diagnostics));
    try { _ = Build(source, cap); }
    catch (InvalidDataException e) when (e.Message.Contains(code) && e.Message.Contains(detail)) { return; }
    throw new Exception("expected " + code + " " + detail);
}

Reject(ProgramOf(types + $$"""
    private const Book Saved=Book(Sheet({{split}}),Sheet(Require(false,SplitLines("bad"))));
    """, "Saved.left.rows"), new(), "GV2015", "Contract");
Reject(ProgramOf("""
    private const lines Bad=SplitLines(DecodeUtf8(Unhex("ff")));
    """, "0", "int"), new(), "GV2015", "InvalidValue");

SourceText Grow(string item, int n) => ProgramOf($$"""
    private lines Grow() {
        var x=SplitLines("{{item}}");
        for(var i=0;i<{{n}};i++){x=AppendLines(x,x);}
        return x;
    }
    private const lines Saved=Grow();
    """, "Count(Saved)", "int");

var boundary = Grow("123456789012", 16);
var exact = new GiveConstantLimits(Iterations:16, OutputBytes:1<<20);
var large = Build(boundary, exact);
var link = EntryPackage.Read(large.Model.Write()).Link(["Audit.main"], [])["Audit.main"];
Check(new EntryRunner(link, (_, _) => throw new Exception("host")).RunChecked([]) is 65536, "large value");
Reject(Grow("1234567890123", 16), new(), "GV2024", "1048576");
Reject(Grow("", 17), new(), "GV2015", "65536");
foreach (var cap in new[] {
    exact with { Iterations=15 }, exact with { OutputBytes=(1<<20)-1 },
    exact with { Iterations=15, OutputBytes=0, DataBytes=1000 },
    exact with { Slots=0, Iterations=0, DataBytes=0, OutputBytes=0 } })
{
    string Refusal(GivePackage? old)
    {
        try { _ = Build(boundary, cap, old); }
        catch (InvalidDataException e) when (e.Message.Contains("GV2080")) { return e.Message; }
        throw new Exception("overspent");
    }
    Check(Refusal(null) == Refusal(large), "large diagnostic drift");
    pairs++;
}
Console.WriteLine($"PASS strict records, invalid UTF-8, item and payload limits, {pairs} cache pairs");

// The same Give source exercises graph folding in BindGive and retained calls in
// GivePackage. Report first refusal differences separately from cache correctness.
int differences = 0;
void Compare(string body, int cap, bool twice = false)
{
    var value = twice ? "ConcatBytes(F(),F())" : "F()";
    var source = ProgramOf($"private bytes F(){{return {body};}} private const bytes V={value};",
        "ByteCount(V)", "int");
    var limits = new GiveConstantLimits(DataBytes:cap);
    var result = DataCompiler.BindGive(SyntaxTree.ParseGiveText(source), GiveTextMode.Inline, false, limits);
    var scalar = result.Diagnostics.IsEmpty ? "ok" : result.Diagnostics.First().Code;
    if (scalar == "ok")
        Check(twice && ScalarRunner.RunChecked(result.Plan().Scalar!) is 8, "unexpected scalar result");
    string package;
    GivePackage? built = null;
    try { built = Build(source, limits); package = "ok"; }
    catch (InvalidDataException e) when (e.Message.Contains("GV2080")) { package = "GV2080"; }
    catch (InvalidDataException e) when (e.Message.Contains("GV2015")) { package = "GV2015"; }
    if (built != null)
    {
        var cached = Build(source, limits, built);
        Check(cached.Rebound.IsEmpty && built.Model.Write().SequenceEqual(cached.Model.Write()), "reuse");
        var entry = EntryPackage.Read(cached.Model.Write()).Link(["Audit.main"], [])["Audit.main"];
        Check(twice && new EntryRunner(entry, (_, _) => throw new Exception("host")).RunChecked([]) is 8,
            "unexpected package result");
    }
    Check(scalar is "ok" or "GV2080" or "GV2015", scalar);
    if (scalar != package)
    {
        differences++;
        Console.WriteLine($"DIFF {body} via {value} data={cap} scalar={scalar} package={package}");
    }
}

Compare("Byte(256)", 0);
Compare("Byte(256)", 1);
Compare("""ReplaceByte(Utf8("abcd"),8,65)""", 16);
Compare("""ReplaceByte(Utf8("abcd"),8,65)""", 20);
Compare("""ConcatBytes(Utf8("abcd"),Byte(256))""", 13);
Compare("""ConcatBytes(Utf8("abcd"),Byte(256))""", 16);
Compare("""Utf8("abcd")""", 36, twice:true);
Compare("""Utf8("abcd")""", 40, twice:true);
Compare("""Unhex("zz")""", 4);
Compare("""Unbase64("AB==")""", 8);
Console.WriteLine($"Scalar and package differences = {differences}");
if (args.Contains("--strict") && differences > 0) Environment.ExitCode = 1;

// Hold the first refusal fixed as well as comparing the two routes. The helper
// stays eligible for the pre-existing scalar reader even when called twice.
int probes = 0;
void Expect(string body, int cap, string outcome, string? expression = null)
{
    foreach (string value in expression == null ? new[] { body, "F()" } : new[] { expression })
    {
        var source = ProgramOf($"private bytes F(){{return {body};}} private const bytes V={value};",
            "ByteCount(V)", "int");
        var limits = new GiveConstantLimits(DataBytes:cap);
        string why = $"{value} in {body} with {cap} bytes";
        if (outcome != "ok")
        {
            Reject(source, limits, outcome, outcome == "GV2080" ? "--const-bytes" : "V");
        }
        else
        {
            var binding = DataCompiler.BindGive(SyntaxTree.ParseGiveText(source), GiveTextMode.Inline, false, limits);
            Check(binding.Diagnostics.IsEmpty && binding.UsesBytesOrCharConcat && !binding.UsesBuildEvaluation, why);
            var built = Build(source, limits);
            Check(Build(source, limits, built).Rebound.IsEmpty, why);
        }
        probes++;
    }
}
Expect("Byte(256)", 0, "GV2080");
Expect("Byte(256)", 1, "GV2015");
Expect("Byte(1/0)", 0, "GV2015");
Expect("""ReplaceByte(Utf8("abcd"),8,65)""", 19, "GV2080");
Expect("""ReplaceByte(Utf8("abcd"),8,65)""", 20, "GV2015");
Expect("""ConcatBytes(Utf8("abcd"),Byte(256))""", 12, "GV2080");
Expect("""ConcatBytes(Utf8("abcd"),Byte(256))""", 13, "GV2015");
Expect("""ConcatBytes(Byte(256),Utf8("abcd"))""", 11, "GV2080");
Expect("""ConcatBytes(Byte(256),Utf8("abcd"))""", 12, "GV2015");
Expect("""if(false){Byte(256)}else{Utf8("")}""", 0, "ok");
const string four = """Utf8("abcd")""";
Expect(four, 35, "GV2080", "ConcatBytes(F(),F())");
Expect(four, 36, "ok", "ConcatBytes(F(),F())");
Expect(four, 39, "GV2080", $"ConcatBytes(F(),{four})");
Expect(four, 40, "ok", $"ConcatBytes(F(),{four})");
Console.WriteLine($"PASS {probes} direct and helper byte budget boundaries");
