// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class TypedNavigationTests
{
    public static void Test()
    {
        DeclarationsAndReturns();
        RecoveryAndEdits();
        SerialFunction();
    }

    private static void DeclarationsAndReturns()
    {
        const string text = "/*🙂*/type OrderId(int);\r\ntype OtherId(/*inside*/int);\n" +
            "int main(){var raw=1;var id=OrderId(raw);var result=ReadId(id);return /*before*/result;}\n" +
            "serial int ReadId(OrderId id){serial group{var n=value(id);}return n;}\n" +
            "OrderId Echo(OrderId id){return id;} // end";
        var tree = SyntaxTree.ParseText(text);
        Require(tree.Diagnostics.IsEmpty, "typed fixture should parse");
        var root = tree.Root;
        var order = root.Types[0];
        var other = root.Types[1];
        var main = root.Functions[0];
        var read = root.Functions[1];
        var echo = root.Functions[2];
        var raw = (LetSyntax)main.Body[0];
        var id = (LetSyntax)main.Body[1];
        var constructor = (InvocationSyntax)id.Expression;
        var result = (LetSyntax)main.Body[2];
        var call = (InvocationSyntax)result.Expression;
        var group = (RegionSyntax)read.Body.Single();
        var number = (LetSyntax)group.Body.Single();
        var extraction = (InvocationSyntax)number.Expression;

        Same(root.ChildNodes(), order, other, main, read, echo);
        Same(order.ChildNodes());
        Same(other.DescendantNodes());
        Same(main.ChildNodes(), raw, id, result, main.ScalarReturn!);
        Same(read.ChildNodes(), group, read.ScalarReturn!);
        Same(group.ChildNodes(), number);
        Same(echo.ChildNodes(), echo.ScalarReturn!);
        Same(root.DescendantNodes(), order, other, main, raw, raw.Expression, id, constructor,
            constructor.Arguments.Single(), result, call, call.Arguments.Single(), main.ScalarReturn!,
            read, group, number, extraction, extraction.Arguments.Single(), read.ScalarReturn!, echo, echo.ScalarReturn!);

        Owns(tree, order.Name.Span.Start, order);
        Owns(tree, other.UnderlyingType!.Span.Start, other);
        Owns(tree, text.IndexOf("inside", StringComparison.Ordinal), other);
        Owns(tree, order.Span.End, root);
        Owns(tree, text.IndexOf("before", StringComparison.Ordinal), main);
        Owns(tree, main.ScalarReturn!.Span.Start, main.ScalarReturn);
        Owns(tree, main.ScalarReturn.Span.End, main);
        Owns(tree, read.SerialKeyword!.Span.Start, read);
        Owns(tree, group.Keyword.Span.Start, group);
        Owns(tree, read.ReturnType!.Span.Start, read);
        Owns(tree, read.ParameterTypes.Single().Span.Start, read);
        Owns(tree, echo.ReturnType!.Span.Start, echo);
        Owns(tree, text.IndexOf("end", StringComparison.Ordinal), root);
        CheckPositions(tree);
    }

    private static void RecoveryAndEdits()
    {
        const string prefix = "type K(int);serial K Echo(K x){return ";
        var broken = SyntaxTree.ParseText(prefix + ";}");
        var function = broken.Root.Functions.Single();
        var missing = function.ScalarReturn!;
        Require(!broken.Diagnostics.IsEmpty && missing is { Name.IsMissing: true, Span.Length: 0 },
            "missing scalar return should be recoverable");
        Same(function.ChildNodes(), missing);
        Owns(broken, prefix.Length, function);
        var repaired = broken.WithChanges([new(new(prefix.Length, 0), "x")]);
        Require(repaired.Diagnostics.IsEmpty, "repair failed");
        Owns(repaired, prefix.Length, repaired.Root.Functions.Single().ScalarReturn!);
        Owns(broken, prefix.Length, function);

        string complete = prefix + "x;}";
        for (int end = 0; end <= complete.Length; end++)
            CheckPositions(SyntaxTree.ParseText(complete[..end]));
        CheckPositions(broken);
        CheckPositions(repaired);
        CheckPositions(SyntaxTree.ParseText("type K(@int) int f(K x){return ;}int g(){return z;}"));
        var late = SyntaxTree.ParseText("int f(){return x;}type Late(int);int g(){return y;}");
        Require(late.Diagnostics.IsEmpty && late.Root.Types is [{ Name.Text: "Late" }], "late declaration moved before the function");
        CheckPositions(late);
    }

    private static void SerialFunction()
    {
        var tree = SyntaxTree.ParseText("serial fn main(){let x=1;return{v=x};}");
        Require(tree.Diagnostics.IsEmpty, "serial fn should parse");
        var function = tree.Root.Functions.Single();
        Owns(tree, 0, function);
        Same(function.ChildNodes(), function.Body.Single(), function.Returns.Single());
        CheckPositions(tree);
    }

    private static void CheckPositions(SyntaxTree tree)
    {
        Require(tree.ToFullString() == tree.SourceText.Text, "token tape changed");
        var root = tree.Root;
        Same(root.ChildNodes(), [.. root.Types.Cast<SyntaxNode>().Concat(root.Functions).OrderBy(n => n.Span.Start)]);
        int end = 0;
        foreach (var child in root.ChildNodes())
        {
            Require(child.Span.Start >= end, "recovered declarations overlap or are out of order");
            end = child.Span.End;
        }
        foreach (var fn in root.Functions)
        {
            if (fn.ScalarReturn is { } scalar)
                Same(fn.ChildNodes(), [.. fn.Body, scalar]);
        }

        var owners = new SyntaxNode[tree.SourceText.Text.Length + 1];
        Array.Fill(owners, root);
        // Write outer spans before inner spans. An empty span cannot win a lookup.
        foreach (var node in root.DescendantNodes())
            Array.Fill(owners, node, node.Span.Start, node.Span.Length);
        for (int offset = 0; offset < owners.Length; offset++) Owns(tree, offset, owners[offset]);
        Owns(tree, tree.SourceText.Text.Length, root);
    }

    private static void Owns(SyntaxTree tree, int offset, SyntaxNode expected)
    {
        if (!ReferenceEquals(tree.FindNode(offset), expected))
            throw new InvalidOperationException($"Unexpected owner at {offset} in {tree.SourceText.Text}");
    }

    private static void Same(IEnumerable<SyntaxNode> actual, params SyntaxNode[] expected) =>
        Require(actual.SequenceEqual(expected, ReferenceEqualityComparer.Instance), "wrong node identity or order");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Typed navigation: {message}");
    }
}
