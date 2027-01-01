// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    public static void Services(string[] selected)
    {
        int before = checks;
        if (selected.Contains("construction"))
        {
            Construction();
            OperatorPairs();
            InvalidDocuments();
            AuthoredTrivia();
        }
        if (selected.Contains("editing"))
        {
            DetachedEdits();
            OccurrencesAndEdits();
            ContextualEdits();
        }
        if (selected.Contains("incremental")) IncrementalParsing();
        if (selected.Contains("semantics")) SemanticViews();
        if (selected.Contains("packages")) PackageSnapshots();
        if (checks != before) Console.WriteLine($"PASS {checks - before} syntax and semantic service checks");
    }

    // Serializing only the root omits the concrete fields of abstract children.
    // Check the runtime type and payload at every occurrence, including wrappers.
    private static void SameSyntax(SyntaxTree actual, SyntaxTree expected)
    {
        Check(actual.SourceText.Path == expected.SourceText.Path && actual.ToFullString() == expected.SourceText.Text &&
            actual.SourceText.Text == expected.SourceText.Text, "Document text or path");
        Check(actual.Namespace == expected.Namespace && actual.Imports.SequenceEqual(expected.Imports) &&
            actual.ImportsConsole == expected.ImportsConsole, "Header");
        Check(actual.Diagnostics.SequenceEqual(expected.Diagnostics) &&
            actual.MissingTokens.SequenceEqual(expected.MissingTokens), "Recovery");
        Check(JsonSerializer.Serialize(actual.Tokens) == JsonSerializer.Serialize(expected.Tokens), "Token and trivia tape");
        using var right = expected.Root.DescendantNodes().Prepend(expected.Root).GetEnumerator();
        foreach (var node in actual.Root.DescendantNodes().Prepend(actual.Root))
        {
            Check(right.MoveNext() && node.GetType() == right.Current.GetType() &&
                JsonSerializer.Serialize(node, node.GetType()) == JsonSerializer.Serialize(right.Current, right.Current.GetType()),
                $"Different {node.GetType().Name} at {node.Span} in {actual.SourceText.Path}");
        }
        Check(!right.MoveNext(), "Lost a syntax occurrence");
    }

    private static void Reject<T>(Action action, string reason) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new Exception(reason);
    }

    private static void Construction()
    {
        var member = new Call("Get", [], Receiver: new Field(new Name("item"), "part"));
        var tree = new Document("Demo", [
            Foo,
            new Record("Parcel", [new("Foo", "part")]),
            new Function("int", "Price", [new("Parcel", "item")], member),
            MainFunction(new Call("Price", [new Call("Parcel", [Instance])]))
        ]).ToSyntaxTree("Parcel.gv");
        var text = Printed(tree);
        SameSyntax(tree, text);
        Check(Use(tree, "Get").Arguments[0] is ComputedArgumentSyntax { Expression: ReferenceExpressionSyntax },
            "A selected field is a computed method receiver");
        Check(Execute(new([tree]), 8).SequenceEqual(Execute(new([text]), 8)), "Field receiver execution");

        static SyntaxTree Build(Expression value) =>
            new Document("Demo", [MainFunction(value)]).ToSyntaxTree("Expression.gv");
        static Expression N(int value) => new GiveSyntax.Number(value);
        var n = new Name("n");
        var sum = new Binary(n, Plus, N(1));
        foreach (var (expression, spelling, result) in new (Expression, string, int)[]
        {
            (new Unary(Minus, sum), "-(n + 1)", -8),
            (new Unary(Minus, N(9)), "-(9)", -9),
            (new Unary(Minus, N(-9)), "-(-9)", 9),
            (new Unary(Minus, new Unary(Minus, n)), "--n", 7),
            (new Binary(n, Minus, new Unary(Minus, n)), "n - -n", 14),
            (new Binary(N(3), Star, sum), "3 * (n + 1)", 24)
        })
        {
            var direct = Build(expression);
            Check(direct.ToFullString().Contains($"return {spelling};"), direct.ToFullString());
            var parsed = Printed(direct);
            SameSyntax(direct, parsed);
            Check(Execute(new([direct]), result).SequenceEqual(Execute(new([parsed]), result)), spelling);
        }

        // These shapes exercise the syntax boundary independently of type checking.
        foreach (var expression in new Expression[]
        {
            new Unary(Not, new Binary(n, Less, N(9))), new Unary(Tilde, n),
            new Element(sum, n), new Element(new Call("Items", []), sum, true),
            new Field(new Element(new Field(n, "parts"), N(1)), "value"),
            new Call("Read", [n], Receiver: new Element(new Unary(Minus, n), N(0))),
            new Call("Size", [], Receiver: new Text("quote \" \\ // \r\n 🐦")),
            new Text(""), new Text("one\0two"), new Text("𝄞\tend")
        })
        {
            var direct = Build(expression);
            SameSyntax(direct, Printed(direct));
        }
        foreach (var invalid in new Expression[]
        {
            new Unary(Star, n), new Unary(Minus, null!), new Element(n, null!), new Element(null!, n),
            new Text(null!), new Text("\ud800"), new Text("a\udc00"), new Name(null!),
            new Call("F", [null!]), new Call("F", [], "int", n)
        })
            Reject<ArgumentException>(() => Build(invalid), "Malformed expression accepted");

        var escaped = new Document("Demo", [new Function("string", "main", [new("int", "n")],
            new Text("one \" // \\ \r\n 🐦"), Visibility: Access.Public)]).ToSyntaxTree("Escapes.gv");
        Check(Execute(new([escaped]), "one \" // \\ \r\n 🐦").SequenceEqual(
            Execute(new([Printed(escaped)]), "one \" // \\ \r\n 🐦")), "Text literal changed value");
    }

    private static void DetachedEdits()
    {
        var shared = new Call("Value", [new Name("n")]);
        var pair = new Call("Join", [shared, shared]);
        var document = new Document("Demo", [
            new Function("int", "Value", [new("int", "x")], new Name("x")),
            new Function("int", "Join", [new("int", "x"), new("int", "y")],
                new Binary(new Name("x"), Minus, new Name("y"))),
            MainFunction(pair)]);
        Check(ReferenceEquals(document, document.RewriteExpressions(value => value)), "Identity rebuilt the document");
        int visits = 0;
        var changed = document.RewriteExpressions(value =>
            ReferenceEquals(value, shared) && ++visits == 2 ? new GiveSyntax.Number(4) : value);
        var args = ((Call)((Function)changed.Declarations[2]).Result).Arguments;
        Check(visits == 2 && ReferenceEquals(args[0], shared) && args[1] is GiveSyntax.Number { Value: 4 } &&
            ReferenceEquals(document.Declarations[0], changed.Declarations[0]) &&
            ReferenceEquals(document.Declarations[1], changed.Declarations[1]), "Sibling sharing or occurrence order");
        var original = new GiveCompilation([document.ToSyntaxTree("Pair.gv")]);
        var second = changed.ToSyntaxTree("Pair.gv");
        Check(Execute(new([second], previous: original), 3).SequenceEqual(Execute(new([Printed(second)]), 3)), "Second use");
        Execute(original, 0);

        var demo = new Document("Demo", [Foo, Identity, MainFunction(Apply)]);
        var edit = demo.RewriteExpressions(x => x is GiveSyntax.Number { Value: 1 } ? new GiveSyntax.Number(2) : x);
        var old = new GiveCompilation([demo.ToSyntaxTree("Demo.gv")]);
        var revised = edit.ToSyntaxTree("Demo.gv");
        Execute(old, 8);
        Execute(new([revised], previous: old), 9);
        SameSyntax(revised, Printed(revised));
        Execute(old, 8);

        var nested = new Document("Demo", [MainFunction(new Call("Read",
            [new Unary(Minus, new Group(new Name("c"))), new Text("d")],
            Receiver: new Element(new Field(new Name("a"), "items"), new Name("b"))))]);
        var order = new List<string>();
        var renamed = nested.RewriteExpressions(node =>
        {
            if (node is Name name)
            {
                order.Add(name.Text);
                return new Name(name.Text + "2");
            }
            return node;
        });
        Check(order.SequenceEqual(["a", "b", "c"]) &&
            renamed.ToSyntaxTree().ToFullString().Contains("a2.items[b2].Read(-(c2), \"d\")"), "Child order");
        Reject<ArgumentException>(() => document.RewriteExpressions(_ => null!), "Null rewrite");
        Reject<OperationCanceledException>(() => document.RewriteExpressions(x => x, new(true)), "Canceled rewrite");
        Expression deep = new GiveSyntax.Number(1);
        for (int i = 0; i < 12000; i++) deep = new Group(deep);
        var deepDocument = new Document("Demo", [MainFunction(deep)]);
        var deepEdit = deepDocument.RewriteExpressions(x => x is GiveSyntax.Number ? new GiveSyntax.Number(2) : x);
        Check(deepEdit.ToSyntaxTree().Root.DescendantNodes().OfType<IntegerSyntax>().Single().Number.Text == "2",
            "Lost a nested expression");
    }
}
