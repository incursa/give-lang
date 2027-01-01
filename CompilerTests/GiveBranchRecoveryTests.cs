// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GiveBranchRecoveryTests
{
    // Two updates keep the full loop block visible instead of projecting an accumulator.
    private const string Start = "record Box<T>{T v;} int Bad(int[] xs){var n=0;foreach(var x in xs){n++;n++;";
    private const string Gap = " // unfinished 🌻\r\n/* next */ ";
    private const string End = "}int kept=n;return kept;}";
    private const string Next = "T Kept<T>(T a){return a;}";

    public static void Test()
    {
        foreach (string branch in new[]
        {
            "if(", "if(x <", "if(xs[", "if(F(x,", "if(x)", "if x)", "if(x){}else",
            "if(x)break;else if", "if(x){}else if(y &&", "if(x) continue;else if(y)"
        })
        {
            foreach (string statement in new[] { "int mark=x;", "var mark=x;", "n=1;", "n[1]=1;", "n++;", "n+=x;" })
            {
                var tree = Broken(branch, statement + End + Next);
                var loop = RetainedLoop(tree);
                Require(loop.Body.Statements is [_, _, BranchSyntax, var sibling] &&
                    Slice(tree, sibling) == statement && sibling.Span.Start == Start.Length + branch.Length + Gap.Length,
                    tree);
            }

            var close = Broken(branch, End + Next);
            var last = RetainedLoop(close).Body.Statements[^1];
            Require(last is BranchSyntax && last.Span.End == Start.Length + branch.Length, close);

            foreach (string function in new[] { Next, "int[] Kept(int[] a){return a;}", "Box<int> Kept(int x){return Box<int>(x);}" })
            {
                var tree = Broken(branch, function);
                Require(Slice(tree, tree.Root.Functions[^1]) == function, tree);
                foreach (var test in tree.Root.DescendantNodes().OfType<ConditionSyntax>())
                    Require(test.Left.Name.Span.End <= test.Span.End, tree);
            }
        }

        foreach (var (fragment, exit, kind) in new[]
        {
            ("if(", "break;", Transfer.Break), ("if(x &&", "continue;", Transfer.Continue),
            ("if(x){}else if(", "return n;", Transfer.Return)
        })
        {
            var tree = Broken(fragment, exit + End + Next);
            Require(RetainedLoop(tree).DescendantNodes().OfType<TransferSyntax>().Single().Kind == kind, tree);
        }

        const string damaged = "if(x)\nn++; else {n++;}";
        var paired = Parse(damaged);
        Require(!paired.Diagnostics.IsEmpty && RetainedLoop(paired).Body.Statements[^1] is
            BranchSyntax { Then.Name.IsMissing: true, Else.Statements: [AssignmentSyntax] }, paired);

        foreach (string valid in new[]
        {
            "if flag(x){n++;}else{n--;}", "if(x)break;else if(y)continue;else return n;",
            "if(\nx + +y){n++;}", "if(\nx++y){n++;}", "if(\nxs[0] == x)continue;",
            "if(F(x,\n))break;", "if(x\n is Box) return x;"
        })
        {
            var tree = Parse(valid);
            Require(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty, tree);
            RetainedLoop(tree);
        }
    }

    private static SyntaxTree Parse(string branch) => SyntaxTree.ParseGiveText(new(Start + branch + End + Next));

    private static SyntaxTree Broken(string branch, string tail)
    {
        string prefix = Start + branch;
        string text = prefix + Gap + tail;
        var tree = SyntaxTree.ParseGiveText(new(text));
        Require(tree.ToFullString() == text && !tree.Root.UsesTrailingComma &&
            !tree.Diagnostics.IsEmpty && tree.Diagnostics.All(d => d.Span.End <= prefix.Length) &&
            !tree.MissingTokens.IsEmpty && tree.MissingTokens.All(t => t.IsMissing &&
                t.Span.Length == 0 && t.Span.Start <= prefix.Length), tree);
        return tree;
    }

    private static RepeatSyntax RetainedLoop(SyntaxTree tree)
    {
        Require(Slice(tree, tree.Root.Functions[^1]) == Next, tree);
        if (tree.Root.Functions[^2].Body is [BlockSyntax { Statements:
            [LetSyntax, RepeatSyntax loop, LetSyntax { Name.Text: "kept" }, TransferSyntax { Kind: Transfer.Return }] }])
            return loop;
        throw new InvalidOperationException($"Lost an enclosing statement in {tree.SourceText.Text}");
    }

    private static string Slice(SyntaxTree tree, SyntaxNode node) => tree.SourceText.Text[node.Span.Start..node.Span.End];

    private static void Require(bool ok, SyntaxTree tree)
    {
        if (!ok) throw new InvalidOperationException($"Unexpected branch recovery in {tree.SourceText.Text}");
    }
}
