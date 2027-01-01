// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class CallbackSyntax
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static SyntaxTree Parse(string source, bool valid = true)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(source));
        Check(tree.ToFullString() == source, "Token tape changed.");
        Check(tree.Diagnostics.IsEmpty == valid, $"{source}\n{string.Join("\n", tree.Diagnostics)}");
        Check(!valid || tree.MissingTokens.IsEmpty, "Unexpected recovery.");
        return tree;
    }

    public static void Test()
    {
        const string source = """
            bool Every<T>(T[] xs, bool /* 🪴 */ ( int ) test) {
                for(var n=0; n<Count(xs); n++){if(!test(n)){return false;}}
                return true;
            }
            const bool Built = Every<int>(int[](), (int i) => i >= 0);
            bool Same(int[] xs) {return Every<int>(xs, (int j) => xs[j] == j);}
            theorem Rows(int[] xs, int n) proves xs[n] == n {
                requires Every<int>(xs, (int k) => xs[k] == k);
                requires Valid(xs, n);
                rewrite forward;
            }
            """;
        var tree = Parse(source);
        var type = tree.Root.Functions[0].ParameterTypes[1];
        Check(type is { Kind: TokenKind.Identifier, Text: "bool(int)" } &&
            source[type.Span.Start..type.Span.End] == "bool /* 🪴 */ ( int )", "Callback type span.");
        Check(tree.Tokens.Where(t => t.Span.Start >= type.Span.Start && t.Span.End <= type.Span.End)
            .Select(t => t.Text).SequenceEqual(["bool", "(", "int", ")"]), "Lost type tokens.");
        var calls = tree.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.Name.Text == "Every").ToArray();
        Check(calls.Length == 3 && calls.All(c => c.TypeArgument?.Text == "int" &&
            c.Arguments[1] is ComputedArgumentSyntax { Expression: LambdaSyntax
                { Block: null, Expression: BinaryExpressionSyntax, ParameterTypes: [{ Text: "int" }] } }),
            "Expected the same inline expression shape in a constant, function and theorem.");
        var last = (ComputedArgumentSyntax)calls[2].Arguments[1];
        var lambda = (LambdaSyntax)last.Expression;
        Check(last.Span == lambda.Span && source[lambda.Span.Start..lambda.Span.End] == "(int k) => xs[k] == k" &&
            source[lambda.Arrow.Start..lambda.Arrow.End] == "=>" &&
            ReferenceEquals(tree.FindNode(lambda.Arrow.Start), lambda), "Callback navigation.");
        Check(tree.Root.Theorems.Single() is { Steps.IsEmpty: true, Premises.Length: 2, Rewrite.Text: "forward" } &&
            Parse("theorem Id(int x) proves x==x {}").Root.Theorems.Single() is { Steps.IsEmpty: true, Rewrite: null },
            "Inference candidates must retain an empty step list.");

        // Parentheses, calls named bool, cast labels, and local block lambdas keep their old interpretations.
        var old = Parse("""
            bool Check(int bit) {
                var local = (int n, int m) => {return n==m;};
                return Pick((bit), (bit is T), bool(bit), (int)bit, local(1,2));
            }
            """).Root;
        Check(old.DescendantNodes().OfType<LambdaSyntax>().Single() is { Block: not null, Parameters.Length: 2 } &&
            old.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Count() == 2 &&
            old.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.Name.Text == "bool"), "Grouping or local lambda.");
        var scope = Parse("bool Run(int n){return F((int bit) => (bit)+1 == n, (bit)+1);}").Root;
        Check(scope.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Count() == 1 &&
            scope.DescendantNodes().OfType<UnaryExpressionSyntax>().Any(u => u.Operator.Text == "bit"),
            "Callback binding leaked into the following argument.");
        Check(!SyntaxTree.ParseText(source).Diagnostics.IsEmpty, "Callback syntax escaped Give.");
        foreach (string bad in new[] { "bool()", "bool(bool)", "bool(int,int)", "int(int)", "bool(int" })
            Parse($"bool Run({bad} p){{return p(1);}}", false);
        foreach (string bad in new[] { "()=>true", "(j)=>true", "(bool j)=>true", "(int i,int j)=>true",
            "(int j)=>{return true;}", "(int j) = > true", "(int j)=>", "(int j) => j == " })
            Parse($"bool Run(){{return F({bad});}}", false);

        string deep = string.Concat(Enumerable.Repeat("F((int i)=>", 512)) + "true" + new string(')', 512);
        Check(Parse($"bool Run(){{return {deep};}}").Root.DescendantNodes().OfType<LambdaSyntax>().Count() == 512,
            "Nested callbacks lost a lambda.");
        Console.WriteLine("PASS callback syntax, argument spans, grouping, inference candidates and nested calls.");
    }
}
