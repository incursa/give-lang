// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class ParserTests
{
    private const string Next = "fn next(){return{};}";

    public static void Test()
    {
        ShapesAndSpans();
        Lists();
        Recovery();
        TokenTape();
        Depth();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Parser: {message}");
    }

    private static ParseResult Parse(string text, bool valid = false)
    {
        var lex = Lexer.Lex(text);
        Require(lex.Diagnostics.IsEmpty, "unexpected lexical error in fixture");
        var result = Parser.Parse(lex);
        Require(result.Root.Span == new TextSpan(0, text.Length), "file span");
        Require(result.Diagnostics.IsEmpty == valid, $"unexpected acceptance or rejection for {text[..Math.Min(80, text.Length)]}");
        Require(result.Diagnostics.All(d => d.Code.StartsWith("MS2", StringComparison.Ordinal) &&
            d.Span.End <= text.Length), "parser diagnostics");
        Require(result.MissingTokens.All(t => t.IsMissing && t.Text == "" && t.LeadingTrivia.IsEmpty &&
            t.Span.Length == 0 && t.Span.Start <= text.Length), "invalid insertion");
        if (valid) Require(result.MissingTokens.IsEmpty, "insertion in valid program");
        return result;
    }

    private static void ShapesAndSpans()
    {
        const string text = """
            /*😀*/ fn main() {
              let n = - /*gap*/ 2147483648;
              let pair = call split(n, n);
              serial s { par p { let x = read(db); } }
              if b(pair.late) { let save = write(audit, pair.early); } else {}
              if c(n) {}
              return {first = pair.early, last = pair.late};
            }
            fn split(x,y) { let sum=add(x,y); return {early=sum,late=y}; } // tail
            """;
        string Slice(SyntaxNode node) => text[node.Span.Start..node.Span.End];

        var functions = Parse(text, valid: true).Root.Functions;
        Require(functions.Length == 2 && functions[0].Name.Text == "main" && functions[0].Parameters.IsEmpty &&
            functions[1].Parameters.Select(p => p.Text).SequenceEqual(["x", "y"]), "headers");
        Require(Slice(functions[1]) == "fn split(x,y) { let sum=add(x,y); return {early=sum,late=y}; }", "function span");
        var body = functions[0].Body;
        Require(body.Length == 5 && Slice(body[0]) == "let n = - /*gap*/ 2147483648;", "statement span");
        var number = (IntegerSyntax)((LetSyntax)body[0]).Expression;
        Require(number.Minus?.Kind == Minus && number.Number.Text == "2147483648" &&
            Slice(number) == "- /*gap*/ 2147483648", "signed integer");
        var call = (InvocationSyntax)((LetSyntax)body[1]).Expression;
        Require(call.IsCall && call.Name.Text == "split" && call.Arguments.Length == 2 &&
            Slice(call) == "call split(n, n)", "call shape");
        Require(body[2] is RegionSyntax { Keyword.Kind: Serial, Body: [RegionSyntax { Keyword.Kind: Par,
            Body: [LetSyntax { Expression: InvocationSyntax { IsCall: false, Name.Text: "read" } }] }] },
            "nested regions");
        var branch = (IfSyntax)body[3];
        Require(Slice(branch.Condition) == "pair.late" && branch.Condition.Port?.Text == "late" &&
            branch.Else is { IsEmpty: true } && ((IfSyntax)body[4]).Else is null, "optional else");
        var write = (InvocationSyntax)((LetSyntax)branch.Body.Single()).Expression;
        Require(write.Arguments[0].Port is null && Slice(write.Arguments[1]) == "pair.early", "reference spans");
        var returns = functions[0].Returns;
        Require(returns.Length == 2 && Slice(returns[0]) == "first = pair.early" &&
            returns[1].Value.Port?.Text == "late", "independent output references");

        // These forms need semantic checks, but all satisfy the grammar.
        Parse("fn add(add,add){let x=unknown();let y=read(x.p);let z=999999999999;return{};}", valid: true);
    }

    private static void Lists()
    {
        const string broken = "fn f(a b,){let v=call g(a,,b.);return{v=a w=b,};}";
        var parsed = Parse(broken);
        var f = parsed.Root.Functions.Single();
        Require(parsed.MissingTokens.Select(t => t.Kind).SequenceEqual(
            [Comma, Identifier, Identifier, Identifier, Comma, Identifier]), "list insertions");
        Require(f.Parameters.Length == 2 && f.Returns.Length == 2 &&
            f.Body.Single() is LetSyntax { Expression: InvocationSyntax { Arguments: [_, { Port.IsMissing: true }] } },
            "lost recoverable list elements");

        foreach (var text in new[]
        {
            "fn f(,x){return{};}", "fn f(x,){return{};}", "fn f(){let x=g(x,);return{};}",
            "fn f(){return{a=x,};}", "fn f(){return{a=x.y.z};}", "fn f(){let x=g(1);return{};}",
            "fn f(){let x=call g(a(b));return{};}", "fn f(){if b(x,y){}return{};}"
        }) Parse(text);
    }

    private static void Recovery()
    {
        const string text = "fn bad(){let = ;let ok=1 if c(ok){let x=-; else{} return {out=ok};" + Next;
        var parsed = Parse(text);
        var first = parsed.Root.Functions[0];
        Require(first.Body is [LetSyntax { Name.IsMissing: true }, LetSyntax { Name.Text: "ok" },
            IfSyntax { Else.IsEmpty: true }] && first.Returns.Single().Name.Text == "out", "statement recovery");
        Require(parsed.MissingTokens.Select(t => t.Kind).SequenceEqual(
            [Identifier, Number, Semicolon, Number, CloseBrace, CloseBrace]), "wrong repair sequence");
        Require(parsed.Diagnostics.Select(d => d.Span.Start).SequenceEqual(
            new[] { "=", ";", "if", "; else", "else", "fn next" }.Select(s => text.IndexOf(s, StringComparison.Ordinal))),
            "diagnostic anchors");
        Require(parsed.Root.Functions[1].Name.Text == "next" && first.Span.End == parsed.Root.Functions[1].Span.Start,
            "new declaration consumed by recovery");

        foreach (string prefix in new[]
        {
            "junk ; ", "fn ", "fn bad(a,", "fn bad(){let x=call f(",
            "fn bad(){if b(x){par p{", "fn bad(){return{out=x.", "fn bad(){return{};"
        })
        {
            var last = Parse(prefix + Next).Root.Functions[^1];
            Require(last.Name.Text == "next" && last.Span == new TextSpan(prefix.Length, Next.Length), "lost next function");
        }

        Parse("");
        Parse(" // no function");
        Parse("fn f(){}");
        Parse("fn f(){let x=y;return{};}");
        Parse("fn f(){par p{return{};}return{};}");
        Parse("fn f(){return{};let x=1;}");
        var junk = Parse("fn f(){garbage ( 2 ); let x=1;return{};}");
        Require(junk.Diagnostics.Single().Code == "MS2003" && junk.Root.Functions.Single().Body.Single().Name.Text == "x",
            "failed to synchronize after junk");
    }

    private static void TokenTape()
    {
        const string text = "fn f() {😀\ud800 /*";
        var input = Lexer.Lex(text);
        var before = input.Tokens.ToArray();
        var result = Parser.Parse(input);
        Require(input.Tokens.SequenceEqual(before) && input.Tokens.Count(t => t.Kind == Bad) == 2, "modified token tape");
        Require(result.Diagnostics is [{ Code: "MS2001" }] && result.MissingTokens.Length == 5 &&
            result.MissingTokens.All(t => t.Span == new TextSpan(text.Length, 0)), "trailing trivia or cascaded EOF errors");
        var bad = Parser.Parse(Lexer.Lex("fn f(){@return{};}"));
        Require(bad.Diagnostics.IsEmpty && bad.MissingTokens.IsEmpty, "duplicated lexical error");
    }

    private static void Depth()
    {
        static string Open(int count) => "fn f(){" + string.Concat(Enumerable.Repeat("serial s{", count));
        Parse(Open(128) + new string('}', 128) + "return{};}", valid: true);
        var deep = Parse(Open(4096) + new string('}', 4096) + "let x=1;return{};}" + Next, valid: true);
        Require(deep.Root.DescendantNodes().OfType<RegionSyntax>().Count() == 4096 &&
            deep.Root.Functions[0].Body[^1].Name.Text == "x" && deep.Root.Functions[1].Name.Text == "next",
            "balanced nesting lost a declaration");
        var cut = Parse(Open(4096) + Next);
        Require(cut.Diagnostics is [{ Code: "MS2001" }] && cut.Root.Functions[1].Name.Text == "next", "truncated depth recovery");
    }
}
