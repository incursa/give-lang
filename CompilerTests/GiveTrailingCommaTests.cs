// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class GiveTrailingCommaTests
{
    public static void Test()
    {
        // Only the marked separators vary between the two spellings.
        SamePlan("int main(int n~\n){ return n; }");
        SamePlan("int main(int n){return Twice(\r n~);} int Twice(int x){return x+x;}");
        SamePlan("int main(int n){return Combine(n,\n 3~);} int Combine(int x, int y){return x-y;}");
        SamePlan("int main(int n){return Id(n~ // end\r\n);} int Id(int x){return x;}");
        SamePlan("int main(int n){return Id(n~ /* a\rb */);} int Id(int x){return x;}");
        SamePlan("int main(int n){return n;} int Unused(\nint x~){return x;}");
        SamePlan("""
            int main(int n) {
                var scale = (int x,
                    int k~) => x * k;
                return scale(
                    n, 2~);
            }
            """);
        SamePlan("""
            record Point {
                int x;
                int y;
                operation int Offset(int amount~
                ) { return self.x - self.y + amount; }
            }
            int main(int n) {
                var point = Point(n, 3~
                );
                return point.Offset(
                    n~);
            }
            """);
        SamePlan("T Identity<T>(T x~\n){return x;} int main(int n){return Identity<int>(n~\n);}");
        OrderedPackage();
        Positions();
        Boundaries();
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static SyntaxTree Parse(string source)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(source, "Lists.gv"));
        Require(tree.ToFullString() == source, $"Changed token tape in {source}");
        return tree;
    }

    private static SyntaxTree Valid(string source, bool usesComma = true)
    {
        var tree = Parse(source);
        Require(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty && tree.Root.UsesTrailingComma == usesComma,
            $"Unexpected parse of {source} {string.Join(" ", tree.Diagnostics)}");
        return tree;
    }

    private static void SamePlan(string example)
    {
        static string Plan(SyntaxTree tree)
        {
            var analysis = DataCompiler.AnalyzeGive(tree);
            Require(analysis.Diagnostics.IsEmpty && analysis.Scalar != null,
                $"Cannot lower {tree.SourceText.Text} {string.Join(" ", analysis.Diagnostics)}");
            return analysis.Scalar!.Write();
        }
        string baseline = Plan(Valid(example.Replace("~", ""), false));
        Require(Plan(Valid(example.Replace('~', ','))) == baseline, $"Changed scalar plan for {example}");
        // Check the feature bit independently at each site, even in a dormant helper.
        if (example.Count(c => c == '~') > 1)
            for (int i = 0; i < example.Length; i++)
                if (example[i] == '~') Valid((example[..i] + "," + example[(i + 1)..]).Replace("~", ""));
    }

    private static void OrderedPackage()
    {
        const string source = """
            namespace Api;
            ordered sink int Write(int n);
            public int Send(int n~
            ) {
                var a = Write(n~
                );
                return Write(a + 1~
                );
            }
            """;
        static byte[] Package(string text) => new GivePackage([new SourceText(text, "Api.gv")]).Model.Write();
        Require(Package(source.Replace('~', ',')).SequenceEqual(Package(source.Replace("~", ""))),
            "Ordered package changed");
        Require(!Parse(source.Replace("~", "").Replace("Write(int n)", "Write(int n,\n)")).Diagnostics.IsEmpty,
            "Host declaration accepted a trailing comma");
    }

    private static void Positions()
    {
        const string source = "/* 🌻 */ int main(\nint n,){return Outer(Inner(\r\nn,), /* c */);}";
        var tree = Valid(source);
        var fn = tree.Root.Functions.Single();
        Require(fn.Span == TextSpan.FromBounds(source.IndexOf("int", StringComparison.Ordinal), source.Length) &&
            fn.Parameters is [{ Text: "n" }] && fn.ParameterTypes.Length == 1, "Parameter or declaration span changed");
        var calls = tree.Root.DescendantNodes().OfType<InvocationSyntax>().ToArray();
        Require(calls.Length == 2, "Expected two nested calls");
        foreach (var call in calls)
        {
            string spelling = source[call.Span.Start..call.Span.End];
            Require(spelling == (call.Name.Text == "Outer" ? "Outer(Inner(\r\nn,), /* c */)" : "Inner(\r\nn,)"),
                $"Invocation lost its closing delimiter in {spelling}");
            Require(call.Arguments.Length == 1, "Phantom argument");
            int comma = call.Arguments[0].Span.End;
            Require(tree.FindToken(comma).Kind == Comma && ReferenceEquals(tree.FindNode(comma), call),
                "Comma entered the argument span");
        }
        var lambda = Valid("int f(int n){var a=(int x,\n)=>x;return a(n);}")
            .Root.DescendantNodes().OfType<LambdaSyntax>().Single();
        Require(lambda.Parameters.Length == 1 && lambda.Arrow.Start == lambda.Span.Start + "(int x,\n)".Length,
            "Wrong lambda arrow span");
        const string edited = "int f(int x){return G(x,\r\n);}";
        var oneLine = Valid(edited).WithChanges([new(new(edited.IndexOf('\r'), 2), "")]);
        Require(!oneLine.Root.UsesTrailingComma && oneLine.Diagnostics is [{ Code: "MS2005" }] &&
            oneLine.MissingTokens is [{ Span.Length: 0 }], "Single-line edit retained comma permission");
        Valid("namespace Api; public int Echo(int x,\n){return x;}");
        Valid("bool f(int n){return Check((int i,\n)=>i<n,\n);}");
    }

    private static void Boundaries()
    {
        foreach (string source in new[]
        {
            "int bad(int x,){return x;}", "int bad(,\n){return 0;}", "int bad(int x,,\n){return x;}",
            "int bad(){return F(,\n);}", "int bad(){return F(1,,\n);}", "int bad(){return F(1,,2,\n);}",
            "int bad(){return F(1,\n;}", "int bad(){return F(1,\n];}", "int bad(){return F(1,\n@);}",
            "int bad(){return\n F(1,);}", "int bad(){return F\n(1,);}", "int bad(){return F(1, /*same*/);}",
            "int bad(){return F(\nG(1,));}", "int bad(){return F(\n1,) + G(2,);}",
            "int bad(){var a=(int x,)=>x;return a(1);}", "int bad(){return (1,\n);}",
            "record R { public static R operator +(R a,R b,\n){return a;} }",
            "record R implements I,\n{}", "record R<T,\n>{T value;}",
            "interface I { operation int F(int n,\n); }", "int bad(){return int[](1,\n);}",
            "theorem T(int x,\n) proves x == x {}", "fn bad(a,\n){return {x=a};}"
        })
        {
            var tree = Parse(source + "\nint Kept(int x){return x;}");
            Require(!tree.Diagnostics.IsEmpty && tree.Root.Functions.LastOrDefault()?.Name.Text == "Kept",
                $"Accepted malformed list or lost next declaration in {source}");
        }
        foreach (string source in new[]
        {
            "int f(int x,\n){return x;}", "int f(int x){return G(x,\n);}",
            "fn f(x,\n){return {x=x};}", "fn f(x){let y=call G(x,\n); return {value=y};}"
        })
        {
            var tree = SyntaxTree.ParseText(source);
            Require(tree.Diagnostics.Any(d => d.Code == "MS2005") && !tree.Root.UsesTrailingComma,
                $"Legacy list relaxed in {source}");
        }
        var cut = Parse("int f(int x){return G(x,\n");
        Require(cut.Diagnostics.Any(d => d.Code == "MS2005" && d.Span == new TextSpan(cut.SourceText.Text.Length, 0)),
            "An unfinished list must retain its EOF insertion");
    }
}
