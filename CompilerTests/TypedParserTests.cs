// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class TypedParserTests
{
    public static void Test()
    {
        TypedDeclarations();
        LegacyNames();
        ProfileBoundaries();
        Recovery();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Typed parser: {message}");
    }

    private static SyntaxTree Read(string text, bool valid = true)
    {
        var tree = SyntaxTree.ParseText(text);
        Require(tree.ToFullString() == text, "source changed during parsing");
        Require(tree.Diagnostics.IsEmpty == valid, $"unexpected diagnostics for {text[..Math.Min(100, text.Length)]}");
        Require(tree.Diagnostics.All(d => d.Code.StartsWith("MS2", StringComparison.Ordinal) && d.Span.End <= text.Length),
            "unexpected phase or span");
        Require(tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.End <= text.Length),
            "invalid recovery token");
        if (valid) Require(tree.MissingTokens.IsEmpty, "inserted token in a valid file");
        return tree;
    }

    private static void TypedDeclarations()
    {
        const string text = """
            /*😀*/type OrderId(int);
            type CustomerId(int);
            int main() {
                var raw = 1;
                var order = OrderId(raw);
                var result = ProcessOrder(order, raw);
                return result;
            }
            serial /*policy*/ int ProcessOrder(OrderId order, int count) {
                var raw = value(order);
                serial commit { var ok = check(raw); var save = write(audit, raw); }
                if branch(count) { par p { var copy = add(count, raw); } } else {}
                return save;
            }
            """;
        var root = Read(text).Root;
        string Slice(TextSpan span) => text[span.Start..span.End];
        Require(root.Types is [{ Name.Text: "OrderId", UnderlyingType.Text: "int" }, { Name.Text: "CustomerId" }] &&
            Slice(root.Types[0].Span) == "type OrderId(int);", "type order or span");
        var main = root.Functions[0];
        var process = root.Functions[1];
        Require(main is { SerialKeyword: null, ReturnType.Text: "int", ParameterTypes.IsEmpty: true,
            ScalarReturn.Name.Text: "result", Returns.IsEmpty: true }, "typed entry");
        Require(main.Body[1] is LetSyntax { Expression: InvocationSyntax { IsCall: false, Name.Text: "OrderId" } } &&
            main.Body[2] is LetSyntax { Expression: InvocationSyntax { IsCall: false, Name.Text: "ProcessOrder",
                Arguments: [{ Name.Text: "order" }, { Name.Text: "raw" }] } }, "direct invocations");
        Require(process.SerialKeyword?.Kind == Serial && process.Span.Start == process.SerialKeyword.Span.Start &&
            process.Span.End == text.Length && process.ReturnType?.Text == "int" &&
            process.ParameterTypes is [{ Text: "OrderId" }, { Text: "int" }] &&
            process.Parameters is [{ Text: "order" }, { Text: "count" }], "serial typed signature");
        Require(process.Body is [LetSyntax, RegionSyntax { Keyword.Kind: Serial, Body: [LetSyntax, LetSyntax] },
            IfSyntax { Body: [RegionSyntax { Keyword.Kind: Par }], Else.IsEmpty: true }] &&
            process.ScalarReturn is { } scalar && Slice(scalar.Span) == "save", "nested body and return");

        var tokens = Lexer.Lex(text).Tokens;
        var spaced = string.Join("/*gap*/\r\n", tokens.Select(t => t.Text));
        Require(Read(spaced).Root.Functions[1].ParameterTypes.Length == 2, "trivia changed signature");
    }

    private static void LegacyNames()
    {
        const string text = "serial fn type(var,int,value){let type=call var(int,value);return{var=type.value};}" +
            "fn var(type,value){let int=add(type,value);return{value=int};}";
        var root = Read(text).Root;
        var first = root.Functions[0];
        Require(root.Types.IsEmpty && first.SerialKeyword?.Kind == Serial && first.Span.Start == 0 &&
            first.ReturnType is null && first.ParameterTypes.IsEmpty && first.ScalarReturn is null &&
            first.Returns.Single().Name.Text == "var" && first.Body.Single() is LetSyntax
            { Expression: InvocationSyntax { IsCall: true, Name.Text: "var" } }, "changed legacy syntax");
        Require(root.Functions[1].SerialKeyword is null, "serial leaked to sibling");
        Read("int f(int var){var type=add(var,var);return type;}");
    }

    private static void ProfileBoundaries()
    {
        Read("int f(){return 1;}");
        Read("int f(){return g();}");
        // Binder owns mixed profiles, unknown type names, underlying types and qualification.
        Read("type T(Other);fn f(){return{};} T g(Unknown x){return x.port;}");
        Read("type type(int);type var(int);int main(){var n=0;return n;}");
        foreach (string text in new[]
        {
            "type T(int);", "type T(); int f(){return x;}", "type T(int) int f(){return x;}",
            "serial serial fn f(){return{};}", "int f(x){return x;}", "int f(int x,){return x;}",
            "int f(){let x=1;return x;}", "int f(){var x=call g();return x;}",
            "fn f(){var x=1;return{x=x};}", "int f(){return{};}", "int f(){return g(x,);}",
            "int f(){return 1+;}", "int f(){var x=add(a,);return x;}", "int f(){return x,y;}"
        }) Read(text, valid: false);

        var late = Read("int f(){return x;}type T(int);int g(){return y;}");
        Require(late.Root.ChildNodes().ToArray() is [FunctionSyntax, TypeDeclarationSyntax, FunctionSyntax] &&
            late.FindNode(late.Root.Types[0].Name.Span.Start) == late.Root.Types[0] &&
            late.FindNode(late.Root.Functions[0].Name.Span.Start) == late.Root.Functions[0],
            "late type disturbed declaration order");
    }

    private static void Recovery()
    {
        const string broken = "serial int f(int,Id arg){let a=call g(arg);var x=;return ;}";
        var damaged = Read(broken, valid: false);
        var function = damaged.Root.Functions.Single();
        Require(function.ParameterTypes.Length == 2 && function.Parameters is [{ IsMissing: true }, { Text: "arg" }] &&
            function.ScalarReturn is { Name.IsMissing: true, Span.Length: 0 }, "damaged signature or return");
        Require(damaged.Diagnostics.Select(d => d.Code).SequenceEqual(
            ["MS2001", "MS2008", "MS2008", "MS2004", "MS2001"]), "profile diagnostic sequence");

        var resumed = Read("int f(){var lost= var kept=1;return kept;}", valid: false);
        Require(resumed.Root.Functions.Single().Body is [LetSyntax, LetSyntax { Name.Text: "kept" }],
            "missing expression swallowed the next binding");

        string[] suffixes = ["serial fn next(){return{};}", "int next(){return x;}", "serial Id next(Id x){return x;}"];
        string[] prefixes = ["type Broken(", "fn bad(){let a=call ", "int bad(int x,",
            "int bad(){serial s{var y=f(", "int bad(){return ", "int bad(){return x.",
            "int bad(){" + string.Concat(Enumerable.Repeat("par p{", 4096))];
        foreach (var prefix in prefixes)
        foreach (var suffix in suffixes)
        {
            var tree = Read(prefix + suffix, valid: false);
            var last = tree.Root.Functions[^1];
            Require(last.Name.Text == "next" && last.Span == new TextSpan(prefix.Length, suffix.Length),
                "recovery consumed the following declaration");
            Require(tree.Diagnostics.All(d => d.Span.End <= prefix.Length), "error leaked into next function");
        }
    }
}
