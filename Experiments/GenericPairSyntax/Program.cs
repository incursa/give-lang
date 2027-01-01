// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using Monad.Compiler;
using Names = System.Collections.Immutable.ImmutableHashSet<string>;

// Exercise the declaration tape used after visibility and import resolution.
// No binder, scope or semantic assumptions are needed to inspect syntax.
var lex = typeof(Lexer).GetMethod("LexGive", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<Func<string, LexResult>>();
var parse = typeof(Parser).GetMethod("ParseGive", BindingFlags.NonPublic | BindingFlags.Static,
    [typeof(LexResult), typeof(bool), typeof(Names), typeof(Names)])!
    .CreateDelegate<Func<LexResult, bool, Names, Names, ParseResult>>();
Names none = Names.Empty;
Names records = none.Add("Dictionary").Add("Box");
Names helpers = none.Add("Find").Add("Empty").Add("GetOr");
int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
static IEnumerable<InvocationSyntax> Calls(ParseResult result) =>
    result.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.TypeArgument != null);
static string Slice(string source, SyntaxToken token) => source.Substring(token.Span.Start, token.Span.Length);
static string Snapshot<T>(T data) => JsonSerializer.Serialize(data);
ParseResult Complete(string source, bool imported = false)
{
    var input = lex(source);
    string before = Snapshot(input);
    var result = parse(input, true, imported ? records : none, imported ? helpers : none);
    Check(input.Diagnostics.IsEmpty && result.Diagnostics.IsEmpty && result.MissingTokens.IsEmpty,
        source + "\n" + string.Join("\n", result.Diagnostics));
    Check(before == Snapshot(input), "Changed lexical tape");
    return result;
}

const string library = """
    Dictionary<K,V> Make<K /* parameter */, V>() { return Empty<K,V>(); }
    Dictionary<K,V> Empty<K,V>() { return Dictionary<K,V>(K[](), V[]()); }
    int Find<K,V>(Dictionary<K,V> d, K key) {
        for (var i = 0; i < Count(d.keys); i++) { if (d.keys[i] == key) { return i; } }
        return -1;
    }
    V GetOr<K,V>(Dictionary<K,V> d, K k, V fallback) {
        var at = Find<K,V>(d,k);
        return if(at < 0){fallback}else{d.values[at]};
    }
    record Dictionary<K, /* field */ V>{ K[] keys; V[] values; }
    """;
var local = Complete(library);
var record = local.Root.Types.Single();
Check(record.TypeParameter?.Text == "K,V" && Slice(library, record.TypeParameter) == "K, /* field */ V", "Record span");
Check(record.Fields.Select(f => f.Type.Text).SequenceEqual(["K[]", "V[]"]), "Open array fields");
Check(local.Root.Functions.All(f => f.TypeParameter?.Text == "K,V") &&
    Slice(library, local.Root.Functions[0].TypeParameter!) == "K /* parameter */, V", "Function span");
Check(local.Root.Functions[0].ReturnType?.Text == "Dictionary<K,V>" &&
    local.Root.Functions[2].ParameterTypes[0].Text == "Dictionary<K,V>", "Applied signatures");
Check(Calls(local).Select(c => c.Name.Text).SequenceEqual(["Empty", "Dictionary", "Find"]) &&
    Calls(local).All(c => c.TypeArgument!.Text == "K,V"), "Local forward calls");

const string client = """
    // Client 😀
    const Dictionary<char, int> Digits = Empty< char /* first */, // separator
       int /* trailing */ >();
    int main(int i){return -~+(GetOr<char,int>(Digits,'A',i >>> 1) >> 2);}
    """;
var imported = Complete(client, true);
var first = Calls(imported).First().TypeArgument!;
Check(first.Text == "char,int" && Slice(client, first) == "char /* first */, // separator" + (client.Contains("\r\n") ? "\r\n" : "\n") + "   int", "Argument span");
Check(imported.Root.Functions[0].ReturnType?.Text == "Dictionary<char,int>", "Imported constant");
Check(imported.Root.DescendantNodes().OfType<UnaryExpressionSyntax>().Select(u => u.Operator.Text)
    .SequenceEqual(["-", "~", "+"]), "Unary tokens changed");
Check(imported.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Select(b => b.Operator.Text)
    .SequenceEqual([">>", ">>>"]), "Shift tokens changed");
Check(!parse(lex(client), true, none, none).Diagnostics.IsEmpty, "Imported names leaked");

const string mixed = """
    int f(){return Build<char,string>();}
    R<Box<A>,R<B,A>> Build<A,B>(){return R<Box<A>,R<B,A>>(0);}
    record R<A,B>{A one; B two;}
    record Box<T>{T item;}
    """;
var forward = Complete(mixed);
Check(Calls(forward).Select(c => c.TypeArgument!.Text).SequenceEqual(["char,string", "Box<A>,R<B,A>"]),
    "Forward reference with nested result");
Check(forward.Root.Types.Last().TypeParameter?.Text == "T", "Lost unary declaration");

var array = Complete("int f(){return New<char,int>();} K[] New<K,V>(){return K[]();}");
Check(Calls(array).Single().TypeArgument?.Text == "char,int" &&
    array.Root.Functions.Last().ReturnType?.Text == "K[]", "Array result header");
var legacy = lex("int f(){return H<char,int>();} int H<K,V>(){return 1;}");
Check(!Calls(Parser.Parse(legacy)).Any(), "Pair syntax escaped Give mode");
var unknownType = parse(lex("Find<int,int> f(){return 0;}"), false, records, helpers);
Check(!unknownType.Diagnostics.IsEmpty, "Helper enabled an applied type");

foreach (var group in new[] { "T", "X,Y", "Box<X,Y>", "Box<X>,Box<Y>", "X,R<Y,Z>",
    "R<Box<X>,Y>,Box<R<A,B>>", "X,Box<Box<Y> >", "Box<X> /* c */,Y", "Box<X>,Y", "Box<X>,Box<Y> " })
{
    string source = $"int f(){{return Empty<{group}>();}}";
    var call = Calls(Complete(source, true)).Single();
    string spelling = group.Replace("/* c */", "").Replace(" ", "");
    Check(call.TypeArgument!.Text == spelling && Slice(source, call.TypeArgument) == group.Trim(),
        "Wrong nested spelling or span " + group);
}

// A comparison separated by a real argument comma must stay an expression
// when the apparent template name is unknown, or the call is incomplete.
foreach (string expression in new[] { "Use(Other<x,y>(z))", "Use(empty<x,y>(z))", "Use(Find<x,y>+z)",
    "-~+(x>>1)", "x>>>2", "x<y>(z)", "Find<x>>(z)", "(Find<x)>(z)", "x<(y>>1)", "x<=y", "x>=y" })
{
    var tape = lex($"int f(int x,int y,int z){{return {expression};}}");
    var baseline = parse(tape, false, none, none);
    var result = parse(tape, false, records, helpers);
    // Even a pre-existing comparison diagnostic must survive unchanged.
    Check(!Calls(result).Any() && Snapshot(baseline) == Snapshot(result), expression);
}

foreach (string bad in new[] { "", ",T", "T,", "T,,U", "T,U,V", "T[]", "A<T>,", "A<>,B", "A<B,C,D>,Y",
    "A<B><C>,Y", "X Y", "A<T,B", "T,U>", "T,U>>", "T,U>>>", "X,(Y)", "K,123", "X+Y" })
{
    var result = parse(lex($"int f(){{return Empty<{bad}>();}}"), false, records, helpers);
    Check(!Calls(result).Any(c => c.Name.Text == "Empty") && !result.Diagnostics.IsEmpty, "Malformed call " + bad);
}
foreach (string bad in new[] { "", ",B", "A,", "A,,B", "A,B,C", "A<B>", "A,B[]", "A,0", "A B" })
foreach (string head in new[] { $"record R<{bad}>{{int x;}}", $"int H<{bad}>(){{return 0;}}" })
{
    var result = parse(lex(head + " int tail(){return 3;}"), false, none, none);
    Check(!result.Diagnostics.IsEmpty && result.Root.Functions.LastOrDefault()?.Name.Text == "tail", head);
}

string Deep(int n) => "A," + string.Concat(Enumerable.Repeat("R<X,", n)) + "Y" + new string('>', n);
string Use(string args) => $"int f(){{return Find<{args}>(0);}}";
foreach (int depth in new[] { 32, 33, 4096 })
{
    string argument = Deep(depth);
    string source = Use(argument);
    var type = Calls(Complete(source, true)).Single().TypeArgument!;
    Check(type.Text == argument && Slice(source, type) == argument, "Lost nested arguments at " + depth);

    // A missing inner type or unmatched close must not consume a comparison
    // as a generic call, even after a long valid prefix.
    foreach (string invalid in new[] { argument.Replace("Y", ""), argument[..^1], argument + ">" })
    {
        var result = parse(lex(Use(invalid)), false, records, helpers);
        Check(!Calls(result).Any() && !result.Diagnostics.IsEmpty, "Malformed nested call at " + depth);
    }
}

// A complete innermost argument can be followed by a new declaration
// while any number of outer applications are still open.
foreach (int depth in new[] { 1, 2, 3, 65, 4096 })
{
    string prefix = "int f(){return Find<" + string.Concat(Enumerable.Repeat("Box<", depth - 1)) + "int";
    const string next = "\n// Keep this declaration\nint tail(){return 7;}";
    var result = parse(lex(prefix + next), false, records, helpers);
    var closers = result.MissingTokens.Where(t => t.Kind == TokenKind.Greater).ToArray();
    Check(result.Root.Functions is [_, { Name.Text: "tail" }] && !Calls(result).Any(),
        $"Incomplete generic consumed the next declaration at depth {depth}");
    Check(closers.Length == depth && closers.All(t => t.IsMissing && t.Span == new TextSpan(prefix.Length, 0)) &&
        result.Diagnostics is [{ Code: "MS2001" } issue] && issue.Span == closers[0].Span,
        $"Expected {depth} missing closers at {prefix.Length}, got {closers.Length} and {result.Diagnostics.Length} diagnostics");

    // The same lookahead lets a bad foreach annotation stop at the item.
    string annotation = string.Concat(Enumerable.Repeat("Box<", depth)) + "int";
    string loop = "int f(int[] xs){foreach(" + annotation + " item in xs){return item;}return 0;}";
    var invalid = parse(lex(loop), false, records, helpers);
    Check(invalid.Diagnostics is [{ Code: "GV2033" } error] && error.Span.Start == loop.IndexOf("Box", StringComparison.Ordinal) &&
        invalid.Root.DescendantNodes().OfType<RepeatSyntax>().Single().Name.Text == "item",
        "A partial annotation consumed the loop variable at depth " + depth);
}

// A grouped callee retains its own token while the call spans both the
// groups and its arguments. Every nested argument must resume its caller.
const int callDepth = 4096;
const string headOfCall = "((Find))(";
const string startOfBody = "int f(int x){return ";
string nestedCalls = startOfBody + string.Concat(Enumerable.Repeat(headOfCall, callDepth)) +
    "x" + new string(')', callDepth) + ";}";
var nested = Complete(nestedCalls, true).Root.DescendantNodes().OfType<InvocationSyntax>().ToArray();
Check(nested.Length == callDepth, "Lost a nested grouped call");
for (int i = 0; i < nested.Length; i++)
{
    int start = startOfBody.Length + headOfCall.Length * i;
    Check(nested[i] is { Name.Text: "Find", TypeArgument: null, Arguments.Length: 1 } &&
        nested[i].Name.Span == new TextSpan(start + 2, 4) && nested[i].Span.Start == start &&
        nested[i].Span.End == nestedCalls.Length - 2 - i, "Wrong grouped call span at " + i);
}

// Independent recursive grammar for short token sequences. Whitespace keeps
// consecutive names distinct. The implementation instead scans a token tape.
static bool Accept(string text)
{
    int at = 0;
    bool Eat(char c)
    {
        if (at == text.Length || text[at] != c) return false;
        at++;
        return true;
    }
    bool Type() => Eat('T') && (!Eat('<') || List() && Eat('>'));
    bool List() => Type() && (!Eat(',') || Type());
    return List() && at == text.Length;
}
int cases = 0;
void Visit(string spelling)
{
    var tape = lex(Use(string.Join(' ', spelling.ToCharArray())));
    bool actual = Calls(parse(tape, false, records, helpers)).Any(c => c.Name.Text == "Find");
    Check(actual == Accept(spelling), "Grammar disagreement " + spelling);
    cases++;
    if (spelling.Length < 6) foreach (char c in "T<>,") Visit(spelling + c);
}
Visit("");
Console.WriteLine($"PASS {checks} pair syntax checks including {cases} bounded grammar cases");
