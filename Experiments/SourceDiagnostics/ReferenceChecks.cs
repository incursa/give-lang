// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using G = Monad.Compiler.GiveSyntax;

internal static class ReferenceChecks
{
    private static GiveCompilation Compile(SyntaxTree tree, GiveCompilation? previous = null) =>
        new([tree], entries: [tree.Namespace + ".main"], previous: previous);

    internal static void Run()
    {
        foreach (var example in Example.All)
        {
            var file = example.Source;
            var tree = SyntaxTree.ParseGiveText(file);
            Check.That(tree.ToFullString() == file.Text, $"{example.Name}: source changed during recovery.");
            var result = Compile(tree);
            if (example.Code == null)
            {
                Check.That(result.Diagnostics.IsEmpty && result.Model != null, $"{example.Name}: valid source rejected.");
                continue;
            }
            var issue = result.Diagnostics.Single();
            var diagnostic = issue.Diagnostic;
            Check.That(result.Package == null && ReferenceEquals(issue.Document, file) &&
                diagnostic.Code == example.Code && diagnostic.Span == new TextSpan(example.Start, example.Width),
                $"{example.Name}: expected {example.Code} at ({example.Start}, {example.Width}), got {diagnostic}.");
            if (example.Code == "MS5103" && example.Body.Contains("Sum", StringComparison.Ordinal))
                Reserved(tree, result);
        }
        Ordering();
        Edit();
        Construct();
        MultipleFiles();
        MissingEntry();
        Console.WriteLine($"Passed {Example.All.Length} reference cases plus edit, construction and document checks.");
    }

    private static void Reserved(SyntaxTree tree, GiveCompilation result)
    {
        var issue = result.Diagnostics.Single();
        var declaration = tree.Root.Functions.Single(f => f.Name.Text == "Sum");
        var name = declaration.Name;
        Check.That(tree.Diagnostics.IsEmpty && name.Kind == TokenKind.Identifier &&
            issue.Diagnostic is { Code: "MS5103", Message: "Reserved function name 'Sum'." } &&
            issue.Diagnostic.Span == name.Span && ReferenceEquals(issue.Document, tree.SourceText),
            "Expected a binding error at the declaration identifier.");
        Check.That(result.GetSemanticModel(tree).GetDeclaredSymbol(declaration) == null,
            "A failed binding published a function symbol.");
    }

    private static void Ordering()
    {
        var example = Example.CallBeforeDeclaration;
        var tree = SyntaxTree.ParseGiveText(example.Source);
        var diagnostics = SourceProfile.Analyze(tree, "give").Diagnostics;
        Check.That(diagnostics is [{ Code: "MS5107", Span: { Start: 44, Length: 3 } },
            { Code: "MS5103", Span: { Start: 59, Length: 3 } }],
            "The earlier call and later declaration must each retain their source location.");
        var repaired = tree.WithChanges([new(diagnostics[0].Span, "sum"), new(diagnostics[1].Span, "sum")]);
        Check.That(repaired.ToFullString() == Example.ForwardCall.Source.Text &&
            Compile(repaired, Compile(tree)).Model != null, "Repairing both names should restore a valid forward call.");
    }

    private static void Edit()
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(Example.Header + Example.Helper, "Sample.gv"));
        var failed = Compile(tree);
        var declaration = tree.Root.Functions[0].Name.Span;
        var call = tree.Root.DescendantNodes().OfType<InvocationSyntax>().Single(i => i.Name.Text == "Sum");
        var diagnostics = SourceProfile.Analyze(tree, "give").Diagnostics;
        Check.That(diagnostics is [{ Code: "MS5103" }, { Code: "MS5107" }] &&
            diagnostics[0].Span == declaration && diagnostics[1].Span == call.Name.Span,
            "The editor must distinguish the reserved declaration from the invalid built-in call.");
        Check.That(tree.SourceText.Format(diagnostics[0]).StartsWith("Sample.gv(2,5): error MS5103:", StringComparison.Ordinal),
            "Wrong display position.");

        var edited = tree.WithChanges([new(declaration, "sum"), new(call.Name.Span, "sum")]);
        var fixedResult = Compile(edited, failed);
        var model = fixedResult.GetSemanticModel(edited);
        var editedCall = edited.Root.DescendantNodes().OfType<InvocationSyntax>().Single(i => i.Name.Text == "sum");
        Check.That(fixedResult.Diagnostics.IsEmpty && fixedResult.Model != null && model.GetCall(call) == null &&
            ReferenceEquals(model.GetCall(editedCall)?.Symbol?.Declaration, edited.Root.Functions[0]),
            "The repaired call must resolve to the new declaration only.");
        var restored = edited.WithChanges([new(declaration, "Sum"), new(call.Name.Span, "Sum")]);
        Reserved(restored, Compile(restored, fixedResult));
        Reserved(tree, failed);
    }

    private static void Construct()
    {
        var built = new G.Document("Sample",
        [
            new G.Function("int", "Sum", [new("int", "a"), new("int", "b")],
                new G.Binary(new G.Name("a"), TokenKind.Plus, new G.Name("b"))),
            new G.Function("int", "main", [], new G.Call("Sum", [new G.Number(7), new G.Number(3)]),
                Visibility: G.Access.Public)
        ]).ToSyntaxTree("Sample.gv");
        var parsed = SyntaxTree.ParseGiveText(new SourceText(built.ToFullString(), "Sample.gv"));
        Reserved(built, Compile(built));
        Reserved(parsed, Compile(parsed));
        Check.That(built.Root.Functions[0].Name.Span == parsed.Root.Functions[0].Name.Span,
            "Printing and reparsing moved the reserved name.");
    }

    private static void MissingEntry()
    {
        var valid = SyntaxTree.ParseGiveText(new SourceText(Example.Header + "public int main(){return 0;}", "Sample.gv"));
        var result = new GiveCompilation([valid], entries: ["Sample.missing"]);
        Check.That(result.Diagnostics is [{ Document: null, Diagnostic.Code: "MS5299" }],
            "A project entry failure must not point at offset zero of an unrelated source.");
    }

    private static void MultipleFiles()
    {
        var first = SyntaxTree.ParseGiveText(new SourceText(Example.Header + "int Add(){return 1;}", "First.gv"));
        var second = SyntaxTree.ParseGiveText(new SourceText(Example.Header + Example.Helper, "Second.gv"));
        Check.That(first.Root.Functions[0].Name.Span == second.Root.Functions[0].Name.Span, "Expected coincident spans.");
        Reserved(second, new([first, second], entries: ["Sample.main"]));
        Reserved(second, new([second, first], entries: ["Sample.main"]));
    }
}
