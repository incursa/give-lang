// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.EmbeddedLanguages;

const string header = """
    namespace Cards;
    // give.syntax document json
    string Consume(string document) { return document; }
    string Other(string document) { return document; }
    public string main(int n) { return
    """;
var services = new LanguageServices([new JsonLanguage()]);
var disabled = new LanguageServices([]);
int checkedEdits = 0;

void Require(bool ok, string expected)
{
    if (!ok) throw new Exception(expected);
}

(SyntaxTree tree, GiveBinding binding) Bind(string code)
{
    var tree = SyntaxTree.ParseGiveText(new SourceText(code));
    var binding = DataCompiler.BindGive(tree);
    Require(binding.Diagnostics.IsEmpty, string.Join("; ", binding.Diagnostics) + "\n" + code);
    return (tree, binding);
}

ImmutableArray<Notice> Inspect(string code, LanguageServices? host = null)
{
    var (tree, binding) = Bind(code);
    return (host ?? services).Inspect(tree, binding);
}

void Verify(string expression, string bad = "?", string code = "JSON001", string repair = "0")
{
    string source = header + " Consume(" + expression + "); }";
    int at = source.IndexOf(bad, StringComparison.Ordinal);
    var expected = new TextSpan(at, bad.Length);
    var (tree, binding) = Bind(source);
    var notes = services.Inspect(tree, binding);
    Require(notes is [var n] && n.Span == expected && n.Code == code && n.Delete == (repair == ""),
        $"{string.Join("; ", notes)} expected {code} at {expected} in {source}");
    var edited = tree.WithChanges([new TextChange(expected, repair)]);
    var next = DataCompiler.BindGive(edited);
    Require(next.Diagnostics.IsEmpty && services.Inspect(edited, next).IsEmpty, edited.ToFullString());
    Require(disabled.Inspect(tree, binding).IsEmpty, source);
    Require(Inspect(header + " Other(" + expression + "); }").IsEmpty, source);
    checkedEdits++;
}

foreach (var newline in new[] { "\n", "\r", "\r\n" })
foreach (var margin in new[] { "", "  ", "\t ", " \t  " })
foreach (var label in new[] { "lamp", "💡", "e\u0301", "𐐀💡🎸" })
{
    string json = "{" + newline + newline + "  \"a\":4, \"" + label + "\":?" + newline + "}";
    string escaped = JsonSerializer.Serialize(json);
    Verify(escaped);
    Verify(escaped.Replace(JsonSerializer.Serialize(label)[1..^1], label));
    Verify(escaped.Replace("?", "\\u003f"), "\\u003f");
    foreach (int count in new[] { 3, 4, 7 })
    {
        string fence = new('"', count);
        string raw = fence + newline + margin + json.Replace(newline, newline + margin) + newline + margin + fence;
        Verify(raw);
        Verify("$$" + raw.Replace(":4,", ":{{n}},"));
    }
}
Verify("$\"{{\\\"💡\\\":{n},\\\"b\\\":?}}\"");
Verify("\"\"\"{\"n\":0,\"💡\":?}\"\"\"");
Require(checkedEdits == 434, "incomplete map matrix");
Console.WriteLine($"PASS {checkedEdits} embedded JSON spans, repairs, disabled tool and ordinary call controls");

Verify("\"[💡]\"", "💡");
Verify("\"[\\uD83D\\uDCA1]\"", "\\uD83D\\uDCA1");
Verify("\"[1,]\"", ",", "JSON003", "");
Verify("\"[1\\u002c ]\"", "\\u002c", "JSON003", "");
Verify("$$\"\"\"{\"a\":{{n}},}\"\"\"", ",", "JSON003", "");
Verify("$\"[\\\"{n}\\\"]\"", "{n}", "JSON004", "ok");
Verify("$\"[-{n}]\"", "{n}", "JSON004", "1");
Verify("$\"[{n}1]\"", "{n}", "JSON004", "2");
Verify("$\"[{FormatInt(n)}]\"", "{FormatInt(n)}", "JSON002", "1");
Require(Inspect(header + " Consume($\"[{n}, {Widen(n)}, {n > 0}, {1 / n}]\"); }").IsEmpty,
    "complete JSON values without evaluating a hole");
string deep = new string('[', 96) + "0" + new string(']', 96);
Require(Inspect(header + " Consume(\"" + deep + "\"); }").IsEmpty, "valid nesting beyond default reader depth");
Require(Inspect(header + " Consume(Other(\"not JSON\")); }").IsEmpty, "dynamic text");
Require(Inspect(header.Replace("document json", "document db.sample") + " Consume(\"?\"); }").IsEmpty, "missing plugin");
Require(Inspect(header.Replace("// give.syntax", "// give.syntax document db.sample\n// give.syntax") +
    " Consume(\"?\"); }").IsEmpty, "ambiguous metadata");
Require(Inspect(header + " Consume( (\"?\") ); }").Length == 1, "parenthesized literal");
Require(Inspect(header + " Consume(\"[1,]?\"); }") is [{ Delete: false }], "no partial repair");
Require(Inspect(header + " Consume(\"\"); }") is [{ Span.Length: 0 }], "empty input insertion point");
var incomplete = header + " Consume($\"[{n}\"); }";
Require(Inspect(incomplete) is [{ Code: "JSON001", Span.Length: 0 } missing] &&
    missing.Span.Start == incomplete.LastIndexOf('"'), "insertion after a final interpolation");
Console.WriteLine("PASS typed holes, safe deletions, supplementary characters and dynamic text");

string members = """
    namespace Owners;
    static class Forms {
        // give.syntax document json
        string Read(string ordinary, string document) { return document; }
    }
    static class OtherForms {
        string Read(string ordinary, string document) { return document; }
    }
    record Field {
        int key;
        // give.syntax document json
        operation string Read(string document) { return document; }
    }
    public string main(int key) {
        var first = Forms.Read("a", "?");
        var second = OtherForms.Read("b", "c");
        return first + second + Field(key).Read("!");
    }
    """;
var notices = Inspect(members);
Require(notices.Length == 2 && notices[0].Span.Start == members.IndexOf('?') &&
    notices[1].Span.Start == members.IndexOf('!'), $"owner or slot mismatch {string.Join(", ", notices)}");

var consumer = new SourceText("""
    namespace Shop;
    import Forms;
    public string Send(int id) { return Post("?", "!", id); }
    """, "B.gv");
var neighbor = new SourceText("namespace Shop; int Twice(int n) {return n + n;}", "A.gv");
var api = new SourceText("""
    namespace Forms;
    // give.syntax payload json
    public string Post(string label, string payload, int id) { return payload; }
    """, "Api.gv");
var package = new GivePackage([consumer, neighbor, api]);
var tree = SyntaxTree.ParseGiveText(consumer);
void At(GivePackage snapshot, int? start)
{
    var warnings = services.Inspect(tree, snapshot);
    Require(start is int i ? warnings is [{ Span: var span }] && span.Start == i : warnings.IsEmpty,
        $"expected {start} got {string.Join(", ", warnings)}");
}
At(package, consumer.Text.IndexOf('!'));
var moved = new SourceText(api.Text.Replace("payload json", "label json"), api.Path);
var rebound = new GivePackage([moved, neighbor, consumer], package);
Require(!rebound.Rebound.Contains("Shop"), "metadata-only change forced client rebind");
At(rebound, consumer.Text.IndexOf('?'));
var unknown = new SourceText(api.Text.Replace("payload json", "payload db.next"), api.Path);
var plain = new GivePackage([unknown, consumer, neighbor], rebound);
At(plain, null);
Require(package.Model.Write().SequenceEqual(plain.Model.Write()), "annotation changed the executable");
At(package, consumer.Text.IndexOf('!'));
var renamed = new SourceText(api.Text.Replace("payload", "article"), api.Path);
var sameSignature = new GivePackage([renamed, consumer, neighbor], plain);
At(sameSignature, consumer.Text.IndexOf('!'));
Require(!sameSignature.Rebound.Contains("Shop"), "private parameter name became ABI");

var console = """
    namespace Billing;
    import Give.Console;
    // give.syntax detail json
    string Envelope(string detail){ return detail; }
    public int main(int n) {
        var show = (int i) => Envelope($"[ {i}, ? ]");
        if(n > 0) { Console.WriteLine(show(n)); }
        return 0;
    }
    """;
Require(Inspect(console) is [{ Span: var consoleSpan }] && consoleSpan.Start == console.IndexOf('?'),
    "local function in console project");
Console.WriteLine("PASS resolved classes, receivers, shifted files, metadata-only changes and executable bytes");

const string query = """
    namespace Billing;
    // give.syntax sql db.sample
    string Query(string sql, int orderId) { return sql; }
    public string main(int orderId) { return Query("SELECT total WHERE id = $1", orderId); }
    """;
int calls = 0;
var fields = new HashSet<string> { "total" };
var controlled = new LanguageServices([new LocalTool("db.sample", parts =>
{
    Require(parts is [{ Text: "SELECT total WHERE id = $1", HoleType: null }], "unexpected query text");
    calls++;
    // Fixed local fixture. Editing the offline field set invalidates
    // advice without touching a query, opening a connection or rebinding.
    return fields.Contains("total") ? null : new("DB001", "This offline schema has no total.", 0, 7, 5);
})]);
var current = Bind(query);
Require(controlled.Inspect(current.tree, current.binding).IsEmpty, "schema should admit total");
fields.Remove("total");
Require(controlled.Inspect(current.tree, current.binding) is [{ Span: var target }] && query[target.Start..target.End] == "total" &&
    calls == 2 && Inspect(query).IsEmpty, "local service and unknown dialect");
var wrong = SyntaxTree.ParseGiveText(new SourceText(query.Replace(", orderId);", ", true);")));
var mismatch = DataCompiler.BindGive(wrong);
Require(mismatch.Diagnostics.Any(x => x.Code == "MS5108") && controlled.Inspect(wrong, mismatch).IsEmpty &&
    calls == 2, "typed query parameter");
var probe = new LanguageServices([new LocalTool("json", parts =>
    parts is [{ HoleType: "int" }, { Text: "," }, { HoleType: "long" }, { Text: "," },
        { HoleType: "bool" }, { Text: "," }, { HoleType: "text" }, { Text: "" }]
        ? new("OK", "known result", 0, 0, 0) : null)]);
Require(Inspect(header + " Consume($\"{123 / n},{Widen(n)},{n > 0},{FormatInt(n)}\"); }", probe)
    is [{ Code: "OK" }], "typed holes only");
foreach (var broken in new LocalTool[] {
    new("json", _ => throw new InvalidOperationException("unavailable")),
    new("json", _ => new("X", "out of range", 1, 0, 0)),
    new("json", _ => new("X", "negative", 0, -1, 1)),
    new("json", _ => new("X", "overflow", 0, int.MaxValue, int.MaxValue)),
    new("json", _ => new("X", "half a scalar", 0, 1, 1))
})
    Require(Inspect(header + " Consume(\"💡\"); }", new([broken])).IsEmpty, "bad service response");
Console.WriteLine("PASS open service identifiers, offline schema, typed query arguments and broken provider isolation");

sealed class LocalTool(string id, Func<ImmutableArray<Fragment>, Issue?> check) : IEmbeddedLanguage
{
    public string Id => id;
    public Issue? Inspect(ImmutableArray<Fragment> parts) => check(parts);
}
