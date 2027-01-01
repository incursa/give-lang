// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GiveNamedRegionRecoveryTests
{
    private const string Start = "int f(int[] xs){var n=0;foreach(var x in xs){n++;n++;";
    private const string Gap = " // next 🌻\r\n/* keep */ ";
    private const string End = "}int kept=n;return kept;}";
    private const string Next = "T Kept<T>(T x){return x;}";

    public static void Test()
    {
        foreach (string fragment in new[] { "if gate(", "if gate(x <", "if gate(F(x,", "if gate(x)", "if gate(x){}else" })
        {
            foreach (string sibling in new[] { "", "int y=x;", "n+=x;", "return n;", "continue;" })
            {
                var tree = Recover(fragment, sibling + End + Next);
                var function = tree.Root.Functions[0];
                Require(function.Body is [BlockSyntax { Statements:
                    [LetSyntax, RepeatSyntax, LetSyntax { Name.Text: "kept" }, TransferSyntax] }], tree);
                var statements = function.DescendantNodes().OfType<RepeatSyntax>().Single().Body.Statements;
                Require(statements.Length == (sibling.Length == 0 ? 3 : 4) &&
                    statements[2] is IfSyntax { Body.IsEmpty: true } region &&
                    region.Else.HasValue == fragment.EndsWith("else", StringComparison.Ordinal), tree);
                if (sibling.Length != 0)
                    Require(statements[^1].Span == new TextSpan(Start.Length + fragment.Length + Gap.Length, sibling.Length), tree);
            }

            foreach (string header in new[] { Next, "int[] Kept(int[] a){return a;}" })
            {
                var tree = Recover(fragment, header);
                Require(tree.Root.Functions[^1].Span == new TextSpan(Start.Length + fragment.Length + Gap.Length, header.Length), tree);
            }
        }

        // Named regions keep shared bindings and require braces. Ordinary
        // branches can still use shorthand exits, including an else-if.
        var valid = Parse("if gate(x){var int=0;}else{n=(int)-x;}if(x)break;else if(y)continue;");
        Require(valid.Diagnostics.IsEmpty && valid.MissingTokens.IsEmpty &&
            valid.Root.DescendantNodes().OfType<IfSyntax>().Single().Else is
                [AssignmentSyntax { Expression: BinaryExpressionSyntax }], valid);
        var paired = Parse("if gate(x)\nn++;else{n+=1;}");
        Require(!paired.Diagnostics.IsEmpty && paired.Root.DescendantNodes().OfType<IfSyntax>().Single() is
            { Body: [AssignmentSyntax], Else: [AssignmentSyntax] }, paired);
        var invalid = Parse("if gate(x){}else if(y)return n;");
        Require(!invalid.Diagnostics.IsEmpty, invalid);
    }

    private static SyntaxTree Parse(string body) => SyntaxTree.ParseGiveText(new(Start + body + End + Next));

    private static SyntaxTree Recover(string fragment, string tail)
    {
        string prefix = Start + fragment;
        string source = prefix + Gap + tail;
        var tree = SyntaxTree.ParseGiveText(new(source));
        Require(tree.ToFullString() == source && tree.Diagnostics is [var issue] &&
            issue.Span == new TextSpan(prefix.Length, 0) && !tree.MissingTokens.IsEmpty &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span == issue.Span), tree);
        var region = tree.Root.DescendantNodes().OfType<IfSyntax>().Single();
        Require(region.Name.Text == "gate" && region.Span == new TextSpan(Start.Length, fragment.Length) &&
            region.Condition.Name.Span.End <= region.Span.End, tree);
        return tree;
    }

    private static void Require(bool ok, SyntaxTree tree)
    {
        if (!ok) throw new InvalidOperationException($"Unexpected named-region recovery in {tree.SourceText.Text}");
    }
}
