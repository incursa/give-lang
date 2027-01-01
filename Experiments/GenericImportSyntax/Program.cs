// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Monad.Compiler;
using Names = System.Collections.Immutable.ImmutableHashSet<string>;

// Exercise the actual internal token-tape APIs without widening compiler visibility.
var lex = typeof(Lexer).GetMethod("LexGive", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<Func<string, LexResult>>();
var parse = typeof(Parser).GetMethod("ParseGive", BindingFlags.NonPublic | BindingFlags.Static,
    [typeof(LexResult), typeof(bool), typeof(Names), typeof(Names)])!
    .CreateDelegate<Func<LexResult, bool, Names, Names, ParseResult>>();
var original = typeof(Parser).GetMethod("Parse", BindingFlags.NonPublic | BindingFlags.Static,
    [typeof(LexResult), typeof(bool), typeof(bool)])!
    .CreateDelegate<Func<LexResult, bool, bool, ParseResult>>();
Names none = Names.Empty;
Names records = none.Add("Page");
Names helpers = none.Add("At").Add("With");
int checks = 0;
void Check(bool condition, string detail)
{
    if (!condition) throw new Exception(detail);
    checks++;
}

static IEnumerable<InvocationSyntax> Calls(ParseResult result) =>
    result.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.TypeArgument != null);
static string Snapshot<T>(T value) => JsonSerializer.Serialize(value);
static string Slice(string source, TextSpan span) => source.Substring(span.Start, span.Length);

// Supply a declaration tape with the original file offsets, as a namespace
// reader would. Import discovery and visibility checks are outside this test.
ParseResult Consumer(string prefix, string body)
{
    string source = prefix + body;
    var tape = lex(source);
    var input = tape with { Tokens = [.. tape.Tokens.Where(t => t.Span.Start >= prefix.Length)] };
    string before = Snapshot(input);
    var result = parse(input, true, records, helpers);
    Check(result.Diagnostics.IsEmpty && result.MissingTokens.IsEmpty, source + "\n" + string.Join("\n", result.Diagnostics));
    Check(before == Snapshot(input) && result.Root.Span.End == source.Length, "Changed the original token tape.");
    Check(result.Root.Types.IsEmpty && !result.Root.UsesClosedGenerics, "An import fabricated a local declaration.");
    foreach (var call in Calls(result))
    {
        Check(Slice(source, call.Name.Span) == call.Name.Text && Slice(source, call.Span).StartsWith(call.Name.Text + "<", StringComparison.Ordinal),
            "Shifted call location.");
        Check(Slice(source, call.TypeArgument!.Span) == call.TypeArgument.Text, "Shifted type argument location.");
    }
    return result;
}
const string digits = "namespace Digits;\r\nimport Give.Collections; // 😀\r\nprivate ";
var app = Consumer(digits, """
    const Page<char> Letters = Page<char>('a','b','c','d','e','f','g','h');
    Page<char> Patch(Page<char> p,int i){return With<char>(p,i,'X');}
    char main(int i){return At<char>(Patch(Letters,i),i,'?');}
    """);
Check(Calls(app).Select(c => c.Name.Text).SequenceEqual(["Page", "With", "At"]), "Missing imports.");
Check(app.Root.Functions[0].ReturnType?.Text == "Page<char>" &&
    app.Root.Functions[1].ParameterTypes[0].Text == "Page<char>", "Lost constant or private signature.");
const string routes = "namespace Routes; import Give.Collections; private ";
var second = Consumer(routes, """
    Page<Page<int>> Select(Page<Page<Page<int>>> xs, Page<Page<int>> fallback, int i){
        return At<Page<Page<int>>>(xs, i >>> 1, fallback);
    }
    """);
Check(Calls(second).Single().TypeArgument!.Text == "Page<Page<int>>" &&
    second.Root.Functions.Single().ParameterTypes[0].Text == "Page<Page<Page<int>>>", "Unbalanced nested slot.");
Check(second.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Single().Operator.Kind == TokenKind.UnsignedShiftRight,
    "Consumed a real shift as a type delimiter.");

const string mixed = """
    Page<T> Update<T>(Page<T> p, int n, T v){return With<T>(p,n,v);}
    int main(Page<int> xs){
        var b = Box<Page<int>>(Update<int>(xs,0,9));
        return Id<int>(At<int>(b.item,0,1));
    }
    record Box<U>{U item;}
    V Id<V>(V x){return x;}
    """;
var local = parse(lex(mixed), false, records, helpers);
Check(local.Diagnostics.IsEmpty && local.Root.UsesGenericRecords &&
    Calls(local).Select(c => c.Name.Text).SequenceEqual(["With", "Box", "Update", "Id", "At"]),
    "Lost a private forward reference or an imported name.");
Check(local.Root.Functions[0].ReturnType?.Text == "Page<T>" && local.Root.Functions[0].TypeParameter?.Text == "T",
    "Lost the distinction between applied result and declared parameter.");
Check(!parse(lex("Page<int> Echo(Page<int> p){return p;}"), false, none, none.Add("Page")).Diagnostics.IsEmpty,
    "Helper names alone enabled an applied type header.");
Check(parse(lex("record Local<T>{T x;}"), true, records, helpers).Diagnostics.IsEmpty &&
    !parse(lex("record Local<T>{T x;}"), false, records, helpers).Diagnostics.IsEmpty, "Lost allowTypesOnly.");

const string supplied = "record Page<T>{T value;} T At<T>(T x){return x;} T With<T>(T x){return x;}";
foreach (string expression in new[]{
    "At<int>(Page<int>(x))", "With<Page<Page<int> > >(x)", "At<Page</*trivia*/int> >(x)",
    "-~+(At<int>(x)>>2)", "(x < y) > (z)", "x<y>(z)", "At<x>+z", "Page<y>>(z)",
    "At<int>(,x,,)", "With<Page<int>>(x,,)", "At<>(x)", "At<int,int>(x)", "At<int>>>(x)",
    "At<Page<int>(x)", "With<int>((x+),)", "At<int>(x + @, )"
})
{
    string body = $"int main(int x,int y,int z){{return {expression};}}";
    var tape = lex(body);
    var external = parse(tape, false, records, helpers);
    var declared = original(lex(body + supplied), false, true);
    Check(Snapshot(external.Root.Functions[0]) == Snapshot(declared.Root.Functions[0]), "Different syntax for " + expression);
    Check(external.Diagnostics.SequenceEqual(declared.Diagnostics) &&
        Snapshot(external.MissingTokens) == Snapshot(declared.MissingTokens), "Changed recovery or diagnostic order for " + expression);
    var baseline = original(tape, false, true);
    Check(Snapshot(baseline) == Snapshot(parse(tape, false, none, none)), "Empty sets changed " + expression);
    if (!expression.Contains("At<", StringComparison.Ordinal) && !expression.Contains("With<", StringComparison.Ordinal))
        Check(Snapshot(baseline) == Snapshot(external), "Misinterpreted operators in " + expression);
}

// Imported spellings carry no special library meaning.
var renamed = parse(lex("Shelf<int> Copy(Shelf<int> x){return Find<int>(x);}"), false, none.Add("Shelf"), none.Add("Find"));
Check(renamed.Diagnostics.IsEmpty && Calls(renamed).Single().Name.Text == "Find", "Hardcoded import vocabulary.");
var unary = parse(lex("int f(int x){return -~+(At<int>(x)>>2);}"), false, records, helpers);
Check(unary.Root.DescendantNodes().OfType<UnaryExpressionSyntax>().Select(u => u.Operator.Text).SequenceEqual(["-", "~", "+"]) &&
    unary.Root.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Single().Expression is
        BinaryExpressionSyntax { Operator.Kind: TokenKind.ShiftRight, Left: InvocationSyntax { TypeArgument.Text: "int" } },
    "Changed unary, grouping or shift precedence.");
foreach (string operand in new[] { "Page<x>+z", "At<x>+z", "At<x>>z", "At<x>>>(z)", "At<x>", "Other<x>(y)", "at<x>(y)" })
{
    var tape = lex($"int main(){{return {operand};}}");
    var result = parse(tape, false, records, helpers);
    Check(!Calls(result).Any() && Snapshot(result) == Snapshot(original(tape, false, true)),
        "Activated a non-call or unknown name " + operand);
}
var end = lex("int main(){return 1;}");
try
{
    parse(end with { Tokens = end.Tokens.RemoveAt(end.Tokens.Length - 1) }, false, records, helpers);
    throw new Exception("Missing EOF accepted.");
}
catch (ArgumentException e) when (e.ParamName == "input") { checks++; }

var ambiguous = lex("int main(){return At<x>(y);}");
string legacy = Snapshot(Parser.Parse(ambiguous));
var absent = original(ambiguous, false, true);
var present = parse(ambiguous, false, records, helpers);
Check(!Calls(absent).Any() && absent.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().Count() == 2 &&
    Calls(present).Single().Name.Text == "At", "Expected an explicit import to resolve the ambiguity.");
Check(!Calls(parse(ambiguous, false, none, Names.Empty.WithComparer(StringComparer.OrdinalIgnoreCase).Add("at"))).Any(),
    "Imported spelling must match ordinally.");
Check(!Calls(parse(lex("int main(){return Id<x>(y);}"), false, records, helpers)).Any(),
    "Prior file leaked its private declaration.");
Parallel.For(0, 128, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
{
    var current = parse(ambiguous, false, none, i % 2 == 0 ? helpers : none);
    if (Calls(current).Any() != (i % 2 == 0)) throw new Exception("Shared parser state.");
});
Check(legacy == Snapshot(Parser.Parse(ambiguous)) && Snapshot(absent) == Snapshot(original(ambiguous, false, true)),
    "Default parser changed after concurrent use.");
Console.WriteLine($"PASS {checks} import syntax checks and 128 concurrent parses");
