// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class DeepSyntaxTests
{
    private const string Next = "\r\nint Next(){return 42;}";

    public static void Test(int depth)
    {
        int cases = 0;
        string Repeat(string text) => string.Concat(Enumerable.Repeat(text, depth));
        string Nest(string outer, string inner, string value = "n") => Repeat(outer) + value + Repeat(inner);
        string Function(string value) => "int Main(int n){return " + value + ";}";

        SyntaxTree Parse(string prefix, string? error = null)
        {
            var source = prefix + Next;
            var tree = SyntaxTree.ParseGiveText(new(source));
            Require(tree.ToFullString() == source && tree.Root.Functions[^1].Name.Text == "Next" &&
                tree.Root.Functions[^1].Span.Start == prefix.Length + 2, "lost text or declaration");
            Require(error == null ? tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty :
                tree.Diagnostics.Any(d => d.Code == error) &&
                tree.Diagnostics.All(d => d.Span.End <= prefix.Length) &&
                tree.MissingTokens.All(t => t.Span.End <= prefix.Length), "unexpected recovery " + error);
            cases++;
            return tree;
        }

        void Expression<T>(string expression) where T : ExpressionSyntax
        {
            var tree = Parse(Function(expression));
            var value = tree.Root.Functions[0].ReturnExpression!;
            Require(value.Span.Length == expression.Length &&
                value.DescendantNodes().Prepend(value).OfType<T>().Count() == depth, typeof(T).Name);
        }

        Expression<ParenthesizedExpressionSyntax>(Nest("(", ")"));
        Expression<UnaryExpressionSyntax>(Repeat("(int)") + "n");
        Expression<BinaryExpressionSyntax>(Nest("1-(", ")"));
        Expression<InvocationSyntax>("n" + Repeat(".Get()"));
        Expression<IndexExpressionSyntax>(Nest("n[^", "]"));
        Expression<IndexExpressionSyntax>("n" + Repeat(".rows[0]"));
        Expression<SwitchExpressionSyntax>(Nest("n switch { Value(v) => ", " }"));
        Expression<ConditionalExpressionSyntax>(Nest("if(", "){1}else{0}"));
        Expression<TemplateSyntax>(Nest("$\"{", "}\""));
        Expression<LambdaSyntax>(Nest("Filter((int i)=>", ")", "true"));

        const string declarations = "record Box<T>{T value;} T Id<T>(T x){return x;} ";
        var type = Nest("Box<", ">", "int");
        var typed = Parse(declarations + type + " Echo(" + type + " x){return Id<" + type + ">(x);}");
        var echo = typed.Root.Functions[^2];
        Require(echo.ReturnType?.Text == type && echo.ParameterTypes.Single().Text == type &&
            echo.ReturnExpression is InvocationSyntax { TypeArgument: { } argument } && argument.Text == type &&
            argument.Span.Length == type.Length, "nested generic closers");
        var nested = Parse("int Main(int n){" + Nest("if(n){", "}else{return n;}", "return 0;") + "}");
        Require(nested.Root.DescendantNodes().OfType<ConditionalReturnSyntax>().Count() == depth, "terminal projection");

        var missing = Parse(Function(Repeat("Id(") + "n"), "MS2001");
        Require(missing.MissingTokens.Count(t => t.Kind == TokenKind.CloseParen) == depth, "missing call delimiters");
        Parse(Function(Nest("(", ")", "n+")), "MS2004");
        Parse(Function(Nest("n[", "]", "^")), "GV2030");
        Parse(Function(Nest("$\"{", "}\"", "")), "GV2026");
        Parse("int Main(int n){" + Repeat("{") + "return n;", "MS2001");
        Parse(declarations + Function("Id<" + type + ">(n)(n)"), "MS2011");
        Console.WriteLine($"PASS {cases} deep syntax and recovery cases at depth {depth}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Deep syntax " + message);
    }
}
