// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class GiveForeachRecoveryTests
{
    private const string Start =
        "record Box<T>{T value;} T Id<T>(T x){return x;} int Bad(int[] xs){var state=0;foreach";
    private const string Gap = " // unfinished 🍄\r\n/* next */ ";
    // Two writes keep the full block shape instead of the historical accumulator projection.
    private const string Body = "{state=state+1;state++;}";
    private const string Tail = "int kept=state;return kept;}";
    private const string Next = "T Kept<T>(T x){return x;}";

    public static void Test()
    {
        foreach (string header in new[]
        {
            "(Item x Id<Box<int>>(xs))", "(Item x xs[0..])", "(int x xs)", " Item x in xs)",
            "(int[] x in xs)", "(int[ x in xs)", "(Box<Box<int>> x in xs)", "(Box<Box<int> x in xs)",
            "(var x, in xs)", "(var x in xs,\n)", "(var x in Id<Box<int>>(xs)", "(var x in xs[0)"
        })
        {
            var tree = Recover(header, Body + Tail + Gap + Next);
            var loop = CheckTail(tree);
            Require(loop.Name.Text == "x" && loop.Body.Statements is [AssignmentSyntax, AssignmentSyntax] &&
                Slice(tree, loop.Body) == Body, tree);
            if (header.StartsWith("(Item x ", StringComparison.Ordinal))
                Require(loop.DeclaredType?.Text == "Item" && tree.Diagnostics is [{ Code: "GV2033" }] &&
                    tree.MissingTokens is [{ Kind: TokenKind.Identifier }], tree);
        }

        foreach (string header in new[]
        {
            "(", "(var", "(int", "(Item x", "(var x in", "(Item x in", "(var x in xs[0",
            "(var x in Id<Box<int>", "(var x in Id<int>(xs)", "(var x in xs)"
        })
        {
            var tree = Recover(header, Tail + Gap + Next);
            var loop = CheckTail(tree);
            Require(loop.Body.Name.IsMissing && loop.Body.Statements.IsEmpty && loop.Body.Span.Length == 0, tree);
            var exit = Recover(header, "return state;}" + Gap + Next);
            Require(exit.Root.Functions[^2].Body is [BlockSyntax { Statements:
                [LetSyntax, RepeatSyntax, TransferSyntax { Kind: Transfer.Return }] }], exit);
            foreach (string function in new[] { Next, "int[] Kept(int[] xs){return xs;}" })
            {
                var following = Recover(header, function);
                Require(Slice(following, following.Root.Functions[^1]) == function, following);
            }
        }

        // Preserve contextual names, comparisons and nested multiline argument lists.
        foreach (string header in new[]
        {
            "(Item x in Id<Box<int>>(xs,\n))", "(var\n in\n in\n (xs))", "(char x in xs[0..])",
            "(var x in Id < Box<int>(xs))", "(var x in F(a < b, c > d,\n))", "(int x in xs)"
        })
        {
            var tree = SyntaxTree.ParseGiveText(new(Start + header + Body + Tail + Next));
            Require(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty &&
                tree.Root.UsesTrailingComma == header.Contains(",\n", StringComparison.Ordinal), tree);
            CheckTail(tree);
        }
    }

    private static SyntaxTree Recover(string header, string tail)
    {
        string prefix = Start + header;
        string source = prefix + Gap + tail;
        var tree = SyntaxTree.ParseGiveText(new(source));
        Require(tree.ToFullString() == source && !tree.Root.UsesTrailingComma &&
            !tree.Diagnostics.IsEmpty && tree.Diagnostics.All(d => d.Span.End <= prefix.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= prefix.Length), tree);
        return tree;
    }

    private static RepeatSyntax CheckTail(SyntaxTree tree)
    {
        Require(Slice(tree, tree.Root.Functions[^1]) == Next, tree);
        if (tree.Root.Functions[^2].Body is [BlockSyntax { Statements:
            [LetSyntax, RepeatSyntax loop, LetSyntax { Name.Text: "kept" }, TransferSyntax { Kind: Transfer.Return }] }])
            return loop;
        throw new InvalidOperationException($"Lost the outer statements in {tree.SourceText.Text}");
    }

    private static string Slice(SyntaxTree tree, SyntaxNode node) => tree.SourceText.Text[node.Span.Start..node.Span.End];

    private static void Require(bool ok, SyntaxTree tree)
    {
        if (!ok) throw new InvalidOperationException($"Unexpected foreach recovery in {tree.SourceText.Text}");
    }
}
