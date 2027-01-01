// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    private static void Groups()
    {
        static SyntaxTree Create(Expression body) =>
            new Document("Demo", [MainFunction(body)]).ToSyntaxTree("Demo.gv");
        static Expression N(int n) => new GiveSyntax.Number(n);

        void Case(Expression expr, string expected, int result)
        {
            var tree = Create(expr);
            var bytes = Execute(new([tree]), result);
            Check(tree.ToFullString().Contains("return " + expected + ";"), tree.ToFullString());
            Check(Execute(new([Printed(tree)]), result).SequenceEqual(bytes), expected);
        }
        Case(new Binary(new Binary(N(2), Plus, N(3)), Star, N(4)), "(2 + 3) * 4", 20);
        Case(new Binary(N(9), Minus, new Binary(N(4), Minus, N(1))), "9 - (4 - 1)", 6);
        Case(new Binary(N(int.MaxValue), Plus, new Binary(N(1), Minus, N(1))), "2147483647 + (1 - 1)", int.MaxValue);
        Case(new Binary(N(1), Plus, new Binary(N(2), Plus, N(3))), "1 + (2 + 3)", 6);
        Case(new Group(new Group(new Name("n"))), "((n))", 7);
        Case(new Binary(new Name("n"), Minus, N(-1)), "n - -1", 8);
        Case(N(int.MinValue), "-2147483648", int.MinValue);

        var shared = new Call("Value", [new Name("n")]);
        var twice = new Call("CombineValues", [shared, shared]);
        static Document Pair(Call call) => new("Demo", [
            new Function("int", "Value", [new("int", "a")], new Name("a")),
            new Function("int", "CombineValues", [new("int", "x"), new("int", "y")], new Binary(new Name("x"), Plus, new Name("y"))),
            MainFunction(call)]);
        var original = Pair(twice).ToSyntaxTree("pair.gv");
        var pair = new GiveCompilation([original]);
        Execute(pair, 14);
        var model = pair.GetSemanticModel(original);
        var occurrences = original.Root.DescendantNodes().OfType<InvocationSyntax>().Where(c => c.Name.Text == "Value")
            .Select(model.GetCall).ToArray();
        Check(occurrences is [{ } a, { } b] && a.Syntax.Span != b.Syntax.Span &&
            a.Symbol != null && ReferenceEquals(a.Symbol, b.Symbol), "Shared child has two occurrences");
        var edit = Pair(twice with { Arguments = twice.Arguments.SetItem(1, N(9)) }).ToSyntaxTree("pair.gv");
        Execute(new([edit], previous: pair), 16);
        Execute(pair, 14);

        foreach (var malformed in new Expression[] { new Name("x y"), new Name("return"), new Name("a;"),
            new Binary(N(1), OpenBrace, N(2)), new Call("Bad", default), new Field(null!, "value") })
        {
            try { Create(malformed); }
            catch (ArgumentException) { checks++; continue; }
            throw new Exception("Malformed syntax accepted");
        }
    }

    private static void Imports()
    {
        var measure = Foo with { Name = "Distance", Visibility = Access.Public };
        var api = new Document("Metric", [measure]);
        var call = new Call("Get", [], Receiver: new Call("Distance", [new Name("n")]));
        var other = ChangeLiteral(Foo, 27);
        var client = new Document("Survey", [other, Identity, MainFunction(new Call("Id", [call]))], ["Metric"]);
        var lib = api.ToSyntaxTree("lib/Main.gv");
        var app = client.ToSyntaxTree("app/Main.gv");
        var first = new GiveCompilation([app, lib]);
        var bytes = Execute(first, 8, "Survey.main");
        var metric = first.GetSemanticModel(lib);
        var use = first.GetSemanticModel(app).GetCall(Use(app, "Get"));
        Check(use?.Binding is { Namespace: "Metric", DeclaringType: "Distance", ReceiverType: "Distance" } &&
            use.Symbol?.Document == lib.SourceText &&
            ReferenceEquals(use.Symbol, metric.GetDeclaredSymbol(lib.Root.Types.Single().Members.Single())), "Cross-file method");
        Check(Execute(new([Printed(lib), Printed(app)]), 8, "Survey.main").SequenceEqual(bytes), "Parsed imports");
        var artifact = GiveModule.Create("Metric", [lib.SourceText]).Write();
        var pin = GiveModule.Read(artifact, Convert.ToHexStringLower(SHA256.HashData(artifact)));
        var linked = new GiveCompilation([app], [pin]);
        Check(Execute(linked, 8, "Survey.main").SequenceEqual(bytes), "Pinned imports");
        Check(linked.GetSemanticModel(app).GetCall(Use(app, "Get"))?.Symbol is
            { Pinned: true, Namespace: "Metric", DeclaringType: "Distance" }, "Pinned method");

        var edited = (api with { Declarations = [ChangeLiteral(measure, 12)] }).ToSyntaxTree("lib/Main.gv");
        var warm = new GiveCompilation([edited, app], previous: first);
        Check(Execute(warm, 19, "Survey.main").SequenceEqual(Execute(new([app, edited]), 19, "Survey.main")), "Warm imports");
        Check(warm.GetSemanticModel(app).GetCall(Use(app, "Get"))?.Symbol?.Document == edited.SourceText, "Old origin");
        Check(Execute(first, 8, "Survey.main").SequenceEqual(bytes), "Mutated source dependency");
        var missing = (client with { Declarations = [Identity, MainFunction(new Call("Id", [call with { Function = "Missing" }]))] })
            .ToSyntaxTree("app/Main.gv");
        Refuse(missing, "GV2011", "Missing", lib);
    }
}
