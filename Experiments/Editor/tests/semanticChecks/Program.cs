// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Editor;
using G = Monad.Compiler.GiveSyntax;

// Exercise the editor on real constructed trees. A text-only round trip
// would miss a replaced root and cannot test old and new readers together.
const string library = "file:///generated/Lib.gv";
const string caller = "file:///generated/App.gv";
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static Document Open(SyntaxTree tree, int version, PackageSession package) =>
    new(tree.SourceText.Path, version, tree.SourceText.Text, package: package, inputTree: tree);

static JsonElement At(SyntaxTree tree, string text, bool last = false)
{
    string source = tree.SourceText.Text;
    int offset = last ? source.LastIndexOf(text, StringComparison.Ordinal) : source.IndexOf(text, StringComparison.Ordinal);
    Check(offset >= 0, source);
    var (line, character) = tree.SourceText.GetLinePosition(offset);
    return JsonSerializer.SerializeToElement(new { line, character });
}

static SyntaxTree Library(int increment, bool move = false)
{
    var get = new G.Function("int", "Get", [], new G.Binary(
        new G.Field(new G.Name("self"), "value"), TokenKind.Plus, new G.Number(increment)));
    var record = new G.Record("Meter", [new("int", "value")], [get], G.Access.Public);
    var helper = new G.Function("int", "Other", [], new G.Number(5));
    return new G.Document("Measures", move ? [helper, record] : [record]).ToSyntaxTree(library);
}

var read = new G.Call("Get", [], Receiver: new G.Call("Meter", [new G.Name("n")]));
var shared = new G.Call("Id", [read]);
var id = new G.Function("T", "Id", [new("T", "x")], new G.Name("x"), "T", G.Access.Private);
var main = new G.Function("int", "main", [new("int", "n")],
    new G.Binary(shared, TokenKind.Plus, shared), Visibility: G.Access.Public);
var app = new G.Document("Survey", [id, main], ["Measures"]);
var generated = app.ToSyntaxTree(caller);
var origin = Library(1);
var first = new PackageSession([caller, library], null, null);
var files = new Dictionary<string, Document> { [caller] = Open(generated, 1, first), [library] = Open(origin, 1, first) };
first.Check(files, caller);

static void CheckSnapshot(PackageSession session, Dictionary<string, Document> selection, SyntaxTree tree, SyntaxTree declaration)
{
    var document = selection[caller];
    Check(session.Valid, string.Join(" ", selection.Values.SelectMany(d => d.Diagnostics())));
    Check(ReferenceEquals(document.Tree, tree) && ReferenceEquals(selection[library].Tree, declaration),
        "The editor replaced a supplied tree.");
    var view = session.Semantics(tree)!;
    var symbol = session.Semantics(declaration)!.GetDeclaredSymbol(declaration.Root.Types.Single().Members.Single());
    var calls = tree.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.Name.Text == "Get").ToArray();
    Check(calls.Length == 2 && calls[0].Span != calls[1].Span, "Shared input needs two distinct occurrences.");
    foreach (var call in calls)
    {
        var site = view.GetCall(call);
        Check(site?.Symbol != null && ReferenceEquals(site.Symbol, symbol) &&
            site.Symbol.Document == declaration.SourceText && site.Binding.ResultType == "int", "Wrong declaring tree.");
        Check(tree.SourceText.Text.Substring(site!.Syntax.Span.Start, site.Syntax.Span.Length) == "Meter(n).Get()",
            "The generated occurrence does not cover the written operation.");
    }
    var references = document.References(At(tree, "Get()"), false, selection).Select(r => JsonSerializer.SerializeToElement(r)).ToArray();
    Check(references.Length == 2, "Expected two calls in the generated document.");
    for (int i = 0; i < 2; i++)
    {
        var position = At(tree, "Get()", i == 1);
        var location = JsonSerializer.SerializeToElement(document.Lookup(position, true));
        Check(location.GetProperty("uri").GetString() == library &&
            JsonElement.DeepEquals(location.GetProperty("range").GetProperty("start"), At(declaration,"Get()")),
            "Definition escaped the selected generated document.");
        Check(references[i].GetProperty("uri").GetString() == caller &&
            JsonElement.DeepEquals(references[i].GetProperty("range").GetProperty("start"), position),
            "References collapsed a repeated call.");
    }
    var hover = JsonSerializer.SerializeToElement(document.Lookup(At(tree, "Id(Meter"), false));
    Check(hover.GetProperty("contents").GetProperty("value").GetString() == "Give · int Id<int>(int x) · inferred",
        "Wrong inferred argument in a generated caller.");
}

CheckSnapshot(first, files, generated, origin);
var moved = Library(2, move: true);
var second = first.Next();
var edited = new Dictionary<string, Document>(files) { [library] = Open(moved, 2, second) };
second.Check(edited, library);
CheckSnapshot(second, edited, generated, moved);
CheckSnapshot(first, files, generated, origin);

// Same path, text and offsets, different occurrence identities.
var written = SyntaxTree.ParseGiveText(new(generated.SourceText.Text, caller));
var parsed = second.Next();
var reparsed = new Dictionary<string, Document>(edited) { [caller] = Open(written, 2, parsed) };
parsed.Check(reparsed, caller);
CheckSnapshot(parsed, reparsed, written, moved);
var priorCall = generated.Root.DescendantNodes().OfType<InvocationSyntax>().First(c => c.Name.Text == "Get");
Check(parsed.Semantics(written)!.GetCall(priorCall) == null, "An old occurrence was matched by its coordinates.");
try
{
    _ = new Document(caller, 3, generated.SourceText.Text + " ", package: parsed, inputTree: generated);
    throw new InvalidOperationException("Document accepted stale source text.");
}
catch (ArgumentException error) when (error.ParamName == "inputTree") { }

var missingScope = first.Next();
var unscoped = SyntaxTree.ParseGiveText(new("int main(){return 1;}", library));
var mixed = new Dictionary<string, Document>(files) { [library] = Open(unscoped, 2, missingScope) };
missingScope.Check(mixed, library);
Check(!missingScope.Valid && missingScope.Problem(library)?.Code == "GV4001" &&
    ReferenceEquals(mixed[caller].Tree, generated), "Invalid peer replaced a constructed input or lost its diagnostic.");

var broken = second.Next();
var badMain = main with { Result = read with { Function = "Missing" } };
var badTree = (app with { Declarations = [id, badMain] }).ToSyntaxTree(caller);
var invalid = new Dictionary<string, Document>(edited) { [caller] = Open(badTree, 2, broken) };
broken.Check(invalid, caller);
Check(!broken.Valid && broken.Current == null && broken.Semantics(badTree) == null, "Invalid build retained semantic facts.");
Check(broken.Problem(caller) is { } issue && issue.Span.Start == badTree.SourceText.Text.IndexOf("Missing", StringComparison.Ordinal),
    "Expected a diagnostic on the generated selector.");
Check(invalid[caller].Lookup(At(badTree, "Missing"), true) == null, "Invalid call acquired a source location.");
CheckSnapshot(second, edited, generated, moved);

// The debug observation and the editor must use the very same generated
// text, even when one expression object occurs twice in the function.
var advance = new G.Function("int", "Advance", [new("int", "x")],
    new G.Binary(new G.Name("x"), TokenKind.Plus, new G.Number(1)), Visibility: G.Access.Private);
var repeated = new G.Call("Advance", [new G.Name("n")]);
var entry = main with { Result = new G.Binary(repeated, TokenKind.Plus, repeated) };
var unit = new G.Document("Survey", [advance, entry], ["Give.Console"]);
var relocated = unit with { Declarations = [new G.Function("int", "Other", [], new G.Number(5)), advance, entry] };
ApplicationSites? priorSites = null;
foreach (var snapshot in new[] { unit, relocated })
{
    var tree = snapshot.ToSyntaxTree(caller);
    string text = tree.SourceText.Text;
    var document = new Document(caller, snapshot == unit ? 1 : 2, text, inputTree: tree);
    var observation = DataCompiler.ObserveApplication(tree, out var sites);
    Check(observation.Diagnostics.IsEmpty, string.Join(" ", observation.Diagnostics));
    var package = observation.Entries ?? throw new InvalidOperationException("Expected a retained Console application.");
    Check(package.Definitions.All(body => priorSites == null || priorSites.For(body.Plan).Count == 0),
        "A rebuilt plan acquired locations from a previous snapshot.");
    priorSites = sites;
    var locations = package.Definitions.SelectMany(body => sites.For(body.Plan));
    const string invocation = "Advance(n)";
    int[] expected = [text.IndexOf(invocation, StringComparison.Ordinal), text.LastIndexOf(invocation, StringComparison.Ordinal)];
    var actual = locations.Where(span => span.Length == invocation.Length && text.Substring(span.Start, span.Length) == invocation)
        .Select(span => span.Start).Order().ToArray();
    Check(expected[0] >= 0 && expected[0] != expected[1] && actual.SequenceEqual(expected),
        $"Wrong generated debug locations. Expected {string.Join(',', expected)}, got {string.Join(',', actual)}.");

    // The scalar plan expands both helpers. No runtime call slot survives.
    var inlineTree = (snapshot with { Imports = [] }).ToSyntaxTree(caller);
    var inline = DataCompiler.ObserveApplication(inlineTree, out _);
    Check(inline.Diagnostics.IsEmpty && inline.Scalar != null &&
        inline.Locations["main"].All(span => inlineTree.SourceText.Text.Substring(span.Start, span.Length) != invocation),
        "An expanded helper acquired a runtime call site.");
    foreach (bool last in new[] { false, true })
    {
        var target = JsonSerializer.SerializeToElement(document.Lookup(At(tree, invocation, last), true));
        Check(JsonElement.DeepEquals(target.GetProperty("range").GetProperty("start"), At(tree, "Advance(int")),
            "A generated debug position selected the wrong declaration.");
    }
}
Console.WriteLine("PASS constructed documents, repeated debug locations, dependency edits, old readers and refusal");
