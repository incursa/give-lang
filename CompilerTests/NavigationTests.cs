// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class NavigationTests
{
    public static void Test()
    {
        ChildrenAndPreorder();
        TriviaAndBoundaries();
        Recovery();
        WideAndDeep();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Navigation: {message}");
    }

    private static void SameNodes(IEnumerable<SyntaxNode> actual, params SyntaxNode[] expected) =>
        Require(actual.SequenceEqual(expected, ReferenceEqualityComparer.Instance), "wrong node identity or order");

    private static void ChildrenAndPreorder()
    {
        var tree = SyntaxTree.ParseText("""
            fn main(x,y) {
                serial group {
                    if guard(x) { let a=call f(x,y.p); } else { par other { let b=-1; } }
                    if empty(y) {}
                }
                return {left=x, right=y};
            }
            fn f() { return {}; }
            """);
        Require(tree.Diagnostics.IsEmpty, "fixture should parse");
        var main = tree.Root.Functions[0];
        var helper = tree.Root.Functions[1];
        var group = (RegionSyntax)main.Body.Single();
        var branch = (IfSyntax)group.Body[0];
        var empty = (IfSyntax)group.Body[1];
        var a = (LetSyntax)branch.Body.Single();
        var call = (InvocationSyntax)a.Expression;
        var other = (RegionSyntax)branch.Else!.Value.Single();
        var b = (LetSyntax)other.Body.Single();
        var left = main.Returns[0];
        var right = main.Returns[1];

        SameNodes(tree.Root.ChildNodes(), main, helper);
        SameNodes(main.ChildNodes(), group, left, right);
        SameNodes(group.ChildNodes(), branch, empty);
        SameNodes(branch.ChildNodes(), branch.Condition, a, other);
        SameNodes(empty.ChildNodes(), empty.Condition);
        SameNodes(call.ChildNodes(), call.Arguments[0], call.Arguments[1]);
        SameNodes(b.Expression.ChildNodes());
        SameNodes(left.ChildNodes(), left.Value);
        SameNodes(left.Value.DescendantNodes());
        SameNodes(helper.ChildNodes());
        var descendants = tree.Root.DescendantNodes();
        SameNodes(descendants, main, group, branch, branch.Condition, a, call, call.Arguments[0],
            call.Arguments[1], other, b, b.Expression, empty, empty.Condition, left, left.Value,
            right, right.Value, helper);
        SameNodes(descendants.Take(3), main, group, branch);
        SameNodes(other.DescendantNodes(), b, b.Expression);
        CheckEveryOffset(tree);
    }

    private static void TriviaAndBoundaries()
    {
        const string text = "/*😀*/fn main(){\r\n let a=call f( /*pre*/ pair /*inner*/ . port );return{v=a};}//tail";
        var tree = SyntaxTree.ParseText(text);
        var function = tree.Root.Functions.Single();
        var let = (LetSyntax)function.Body.Single();
        var call = (InvocationSyntax)let.Expression;
        var reference = call.Arguments.Single();
        int At(string value) => text.IndexOf(value, StringComparison.Ordinal);
        Require(ReferenceEquals(tree.FindNode(At("😀") + 1), tree.Root), "UTF-16 leading trivia");
        Require(ReferenceEquals(tree.FindNode(At("\n")), function), "CRLF between statements");
        Require(ReferenceEquals(tree.FindNode(At("pre")), call) && tree.FindToken(At("pre")).Text == "pair",
            "leading trivia should not extend the argument span");
        Require(ReferenceEquals(tree.FindNode(At("inner")), reference), "internal trivia");
        Require(ReferenceEquals(tree.FindNode(call.Span.End), let), "half-open expression");
        Require(ReferenceEquals(tree.FindNode(At("tail")), tree.Root), "trailing trivia");
        CheckEveryOffset(tree);
        foreach (int offset in new[] { -1, text.Length + 1 })
        {
            try { tree.FindNode(offset); }
            catch (ArgumentOutOfRangeException e) when (e.ParamName == "offset") { continue; }
            throw new InvalidOperationException("Accepted invalid offset");
        }
    }

    private static void Recovery()
    {
        const string broken = "fn bad(){let a=;let b=call f(x@.p);if c(){}return{v=};";
        var tree = SyntaxTree.ParseText(broken + "fn next(){return{};}");
        var bad = tree.Root.Functions[0];
        var next = tree.Root.Functions[1];
        var hole = ((LetSyntax)bad.Body[0]).Expression;
        Require(hole.Span.Length == 0 && hole is IntegerSyntax { Number.IsMissing: true }, "missing expression");
        SameNodes(bad.Body[0].ChildNodes(), hole);
        Require(ReferenceEquals(tree.FindNode(hole.Span.Start), bad.Body[0]), "insertion claimed semicolon");
        Require(tree.FindNode(broken.IndexOf('@')) is ReferenceSyntax, "bad token inside reference");
        Require(bad.Span.End == next.Span.Start && ReferenceEquals(tree.FindNode(broken.Length), next),
            "recovered function claimed following declaration");
        Require(tree.ToFullString() == tree.SourceText.Text, "recovery changed source");
        CheckEveryOffset(tree);
        for (int end = 0; end <= broken.Length; end++)
            CheckEveryOffset(SyntaxTree.ParseText(broken[..end]));
        CheckEveryOffset(SyntaxTree.ParseText(" // trivia only"));
    }

    private static void CheckEveryOffset(SyntaxTree tree)
    {
        // A linear preorder scan is independent of the indexed descent in FindNode.
        var nodes = tree.Root.DescendantNodes().ToArray();
        for (int offset = 0; offset <= tree.SourceText.Text.Length; offset++)
        {
            var expected = nodes.LastOrDefault(n => n.Span.Start <= offset && offset < n.Span.End) ?? tree.Root;
            Require(ReferenceEquals(tree.FindNode(offset), expected), $"lookup at {offset}");
        }
    }

    private static void WideAndDeep()
    {
        const int width = 4096, depth = 128;
        var wide = SyntaxTree.ParseText("fn f(){" + string.Concat(Enumerable.Repeat("let a=0;", width)) + "return{};}");
        var body = wide.Root.Functions.Single().Body;
        Require(body.Length == width && wide.Root.DescendantNodes().Count() == 1 + 2 * width, "wide traversal");
        foreach (var statement in body)
            Require(ReferenceEquals(wide.FindNode(statement.Span.Start), statement), "wide sibling lookup");

        var deep = SyntaxTree.ParseText("fn f(){" + string.Concat(Enumerable.Repeat("par p{", depth)) +
            "let n=1;" + new string('}', depth) + "return{};}");
        var leaf = deep.Root.DescendantNodes().Last();
        Require(leaf is IntegerSyntax && ReferenceEquals(deep.FindNode(leaf.Span.Start), leaf), "deep traversal");
    }
}
