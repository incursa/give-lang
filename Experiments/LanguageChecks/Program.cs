// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad;
using Monad.Apps;
using Monad.Compiler;

const string app = "Flow Apps", integer = "Flow Apps Library", text = "Text Data Library";
const string id = " int Id(int x){return x;}";
const string read = "int main(){var x=read(input.price);var y=write(output.total,x);return y;}";
const string callback = "int Price(int n){var x=Rate(n);return x;}";
Probe[] probes =
[
    new("ports", "fn main(){let x=1;return {a=x,b=x};}", "Flow", "Apps", "one output named"),
    new("legacy", "fn main(){let x=1;return {result=x};}", app),
    new("arithmetic", "int main(){var n=3;return (n+2)*4;}", integer),
    new("nominal", "type Id(int); int main(){var n=1;var i=Id(n);var x=value(i);return x;}", app,
        "Library", "MS5100"),
    new("shape", "shape V{int x;}record R{int x;}int main(){var x=1;var r=R(x);var y=Get(r);return y;}int Get(V r){return r.x;}", app),
    new("io", read, app, "Library", "MS5106", Io: true),
    new("unmapped", read, "Flow", "Apps", "Unknown or repeated input"),
    new("twice", "int main(){var x=read(input.price);var y=read(input.price);var z=write(output.total,x);return y;}",
        "Flow", "Apps", "Unknown or repeated input", Io: true),
    new("opaque", "int main(){var x=1;var y=opaque(x);return y;}", "Flow", "Apps", "Unsupported console operation"),
    new("predicate", "int main(){var n=1;if(Id(n)+1){return 1;}else{return 0;}}" + id, integer),
    new("compare-calls", "int main(){var n=2;if(Score(n)<Threshold(n)){return n;}else{return 0;}}" +
        "int Score(int n){return n*2;} int Threshold(int n){return n+3;}", integer),
    new("named-predicate", "int main(){var n=1;if branch(Id(n)+1<3){var y=n;}return n;}" + id, app),
    new("data-predicate", "text main(text s){if(Length(s)+1<10){return Trim(s);}else{return s;}}", "Data Library"),
    new("predicate-type", "text main(text s){if(Trim(s)){return s;}else{return s;}}", "", "Data", "MS5108"),
    new("named-if", "int main(){var x=1;if branch(x){var y=x;}return x;}", app, "Library", "MS5100"),
    new("branch-local", "int main(){var x=1;if b(x){var y=x;}return y;}", "", "Flow", "MS3023"),
    new("repeat-name", "int main(){var n=1;if(n){var x=n;return x;}else{var x=0;return n;}}", "", "Flow", "MS3006"),
    new("regions", "int main(){serial s{var n=1;}par p{var x=n;}return x;}", integer),
    new("nested-if", "int main(){var x=1;if(x){if(x){return 1;}else{return 2;}}else{return 3;}}", integer),
    new("arm-helper", "int main(){var x=1;if(x){return Pick(x);}else{return 3;}}int Pick(int x){if(x){return 1;}else{return 2;}}", integer),
    new("return-call", "int main(){var n=1;return Id(n);}" + id, integer),
    new("return-text", "text main(text s){return Clean(s);}text Clean(text x){return Trim(x);}", text),
    new("return-read", "text main(text s){return ReadText(input.price);}", "Data", "Library", "MS5200"),
    new("return-write", "int main(){var x=read(input.price);return write(output.total,x);}", app, Io: true),
    new("return-import", "int Price(int n){return Rate(n);}", "Library", Export: "Price", Import: true),
    new("nested-call", "int main(){var n=1;return Id(Id(n));}" + id, integer),
    new("literal-arg", "int main(){var x=Id(1);return x;}" + id, integer),
    new("arg-math", "int main(){return Id(Id(1+2)*3 + -2);}" + id, integer),
    new("nested-text", "text main(text s){return Hex(Utf8(Trim(s)));}", text),
    new("nested-io", "int main(){return write(output.total,read(input.price)+1);}", app, Io: true),
    new("dynamic-resource", "int main(){return read(Id(1));}" + id, "", "Flow", "MS3014"),
    new("missing-arg", "int main(){return Id(Id(1),);}" + id, "", "Syntax", "MS2005"),
    new("embedded-call", "int main(){var n=1;var x=Id(n)+1;return x;}" + id, integer),
    new("grouped-call", "int main(){return (Id(2)+1)*Id(4);}" + id, integer),
    new("arm-call", "int main(){var n=2;if(n){return 1+Id(n);}else{return Id(n)-1;}}" + id, integer),
    new("indirect-call", "int main(){return Id(1)(2);}" + id, "", "Syntax", "MS2011"),
    new("mixed-call", "text main(text s){var n=Length(s)+1;return FormatInt(n);}", "Data Library"),
    new("wrong-operand", "text main(text s){return FormatInt(Trim(s)+1);}", "", "Data", "MS5108"),
    new("bound-call", "int main(){var n=1;var x=Id(n);return x;}" + id, integer),
    new("recurse", "int main(){return 1;}int Loop(int n){var x=Loop(n);return x;}", "", "Flow", "MS3015"),
    new("text", "text main(text s){var b=Utf8(s);var t=Hex(b);return t;}", text),
    new("text-recurse", "text main(text s){return s;}text Loop(text s){var t=Loop(s);return t;}", "", "Library", "MS5110"),
    new("reserved", "text Length(text x){return x;}text main(text s){var t=Length(s);return t;}",
        "Text", "Data", "MS5103"),
    new("parentheses", "text main(text s){return (s);}", text),
    new("grouped-text", "text main(text s){return (Trim((s)));}", text),
    new("serial-text", "serial text main(text s){var x=Trim(s);return x;}", "Data Library", "Text", "MS5100"),
    new("mixed", "text main(text s){var n=Length(s);var k=2;if(n<k){return Trim(s);}else{return s;}}",
        "Data Library", "Text", "MS5106"),
    new("read-text", "text main(text s){var x=ReadText(input.price);return x;}", "Data", "Library", "MS5200"),
    new("export", "int Price(int n){return n*2;}", "Library", "Flow", "MS3003", Export: "Price"),
    new("import", callback, "Library", Export: "Price", Import: true),
    new("undeclared", callback, "", "Library", "MS5106", Export: "Price"),
    new("unicode-comment", "/* café 🌱 */ int main(){var x_2=1;return x_2;}", integer),
    new("unicode-name", "int main(){var café=1;return 1;}", "", "Syntax", "MS1001"),
    new("string-literal", "text main(text s){var x=\"hi\";return x;}", "", "Data", "MS5100"),
    new("equality", "int main(){var x=1;if(x==1){return x;}else{return 0;}}", "", "Flow", "MS3060")
];

if (args is ["--list"])
{
    foreach (var probe in probes) Console.WriteLine(probe.Id);
    return 0;
}
if (args.Length > 1 || args.Length == 1 && !probes.Any(p => p.Id == args[0]))
{
    Console.Error.WriteLine("Expected a case name, --list or no arguments.");
    return 2;
}

int failed = 0, cases = 0;
if (args.Length == 0) CollectionChecks.Test();
if (args.Length == 0) ValueMatrix.Test();
if (args.Length == 0) BooleanChecks.Test();
if (args.Length == 0) ConsoleChecks.Test();
if (args.Length == 0) ConstantChecks.Test();
if (args.Length == 0) TextConstantChecks.Test();
if (args.Length == 0) ModuleChecks.Test();
if (args.Length == 0) ScopedModuleChecks.Test();
if (args.Length == 0) ContractChecks.Test();
if (args.Length == 0) ProofChecks.Test();
if (args.Length == 0) LoopProofChecks.Test();
if (args.Length == 0) ProductProofChecks.Test();
if (args.Length == 0) StateChecks.Test();
if (args.Length == 0) DispatchChecks.Test();
if (args.Length == 0) SelfChecks.Test();
if (args.Length == 0) PackageChecks.Test();
if (args.Length == 0) RetainedRecordChecks.Test();
if (args.Length == 0) ReceiverDemandChecks.Test();
if (args.Length == 0) UnifiedEntryChecks.Test();
if (args.Length == 0) PublicationChecks.Test();
if (args.Length == 0) PortableChecks.Test();
foreach (var probe in probes.Where(p => args.Length == 0 || p.Id == args[0]))
{
    var tree = SyntaxTree.ParseText(probe.Source);
    var flow = new Compilation(tree).Emit();
    // These fixtures fit Flow's expansion budget, so no post-bind diagnostic is expected.
    if (!SemanticModel.Create(tree).Diagnostics.SequenceEqual(flow.Diagnostics))
        throw new InvalidOperationException($"Semantic model disagrees with Flow in {probe.Id}.");
    var plan = TextCompiler.Analyze(tree);
    var data = DataCompiler.Analyze(tree);
    foreach (var mode in new[] { "auto", "integer", "text", "data" })
    {
        var analysis = SourceProfile.Analyze(tree, mode);
        var expected = analysis.Execution switch
        {
            "integer" => flow.Diagnostics,
            "text" => plan.Diagnostics,
            "data" => data.Diagnostics,
            _ => throw new InvalidOperationException("Unknown profile.")
        };
        if (!analysis.Diagnostics.SequenceEqual(expected) || mode != "auto" && mode != analysis.Execution)
            throw new InvalidOperationException($"Profile mismatch in {probe.Id} for {mode}.");
    }
    var library = DataCompiler.AnalyzeLibrary(tree, [probe.Export],
        probe.Import ? [new ClrImport("Rate", TextKind.Int, TextKind.Int, ClrEffect.Read)] : []);
    var results = new Dictionary<string, string>();
    // Rejections must not leak partial artifacts. Syntax failures propagate verbatim.
    string Diagnostic(ImmutableArray<Diagnostic> errors, bool emitted)
    {
        if (errors.IsEmpty != emitted || (!tree.Diagnostics.IsEmpty && !tree.Diagnostics.SequenceEqual(errors)))
            throw new InvalidOperationException($"Inconsistent syntax or emission diagnostics in {probe.Id}.");
        return errors.IsEmpty ? "ok" : errors[0].Code + " " + errors[0].Message;
    }

    if ((flow.Source == null) != (flow.Graph == null) || library.Functions.Length > 1)
        throw new InvalidOperationException($"Unexpected result shape in {probe.Id}.");
    results["Flow"] = Diagnostic(flow.Diagnostics, flow.Graph != null);
    results["Apps"] = "requires Flow";
    if (flow.Graph is { } graph)
    {
        Verifier.Verify(graph);
        Manifest manifest = probe.Io
            ? new("Test", "Test", [new("price", "Price", 1)], new() { ["total"] = "Total" })
            : new("Test", "Test", [], []);
        try { manifest.Validate(graph); results["Apps"] = "ok"; }
        catch (InvalidDataException error) { results["Apps"] = error.Message; }
    }
    results["Text"] = Diagnostic(plan.Diagnostics, plan.Plan != null);
    results["Data"] = Diagnostic(data.Diagnostics, data.Graph != null);
    if (data.Graph != null) DataVerifier.Verify(data.Graph);
    results["Library"] = Diagnostic(library.Diagnostics, library.Functions.Length == 1);
    foreach (var export in library.Functions)
    {
        DataVerifier.VerifyLibrary(export);
        if (export.Name != probe.Export || export.IsAsync != probe.Import) throw new InvalidOperationException($"Callback ABI mismatch in {probe.Id}.");
    }

    string accepted = string.Join(' ', results.Where(r => r.Value == "ok").Select(r => r.Key));
    string syntax = tree.Diagnostics.IsEmpty ? "ok" : tree.Diagnostics[0].Code + " " + tree.Diagnostics[0].Message;
    string? reason = probe.Layer == "Syntax" ? syntax : probe.Layer == null ? null : results[probe.Layer];
    bool pass = tree.ToFullString() == probe.Source && tree.Diagnostics.IsEmpty == (probe.Layer != "Syntax") &&
        accepted == probe.Accepted && (reason == null || reason.Contains(probe.Expected!, StringComparison.Ordinal));
    cases++;
    if (!pass) failed++;
    if (args.Length == 1 || !pass)
    {
        Console.WriteLine($"{probe.Id}   {probe.Source}");
        Console.WriteLine($"Syntax   {syntax}");
        foreach (var result in results) Console.WriteLine($"{result.Key,-8} {result.Value}");
        if (!pass) Console.Error.WriteLine($"Expected [{probe.Accepted}] and {probe.Layer} {probe.Expected}.");
    }
}
Console.WriteLine($"{cases - failed}/{cases} language probes passed across Flow, Apps, Text, Data and Library.");
return failed == 0 ? 0 : 1;

internal sealed record Probe(string Id, string Source, string Accepted, string? Layer = null,
    string? Expected = null, string Export = "main", bool Io = false, bool Import = false);
