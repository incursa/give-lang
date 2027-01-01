// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    private static void OperatorPairs()
    {
        // Check the requested operand relationships independently of the writer's
        // precedence table. Some pairs are legal syntax but deliberately ill-typed.
        TokenKind[] operators =
        [
            Plus, Minus, Star, Slash, Percent, ShiftLeft, ShiftRight, UnsignedShiftRight,
            Ampersand, Caret, Pipe, Less, LessEqual, Greater, GreaterEqual, EqualEqual, NotEqual, AndAlso, OrElse
        ];
        var a = new GiveSyntax.Number(2);
        var b = new GiveSyntax.Number(3);
        var c = new GiveSyntax.Number(4);
        foreach (var outer in operators)
        foreach (var inner in operators)
        foreach (bool right in new[] { false, true })
        {
            var expression = right
                ? new Binary(a, outer, new Binary(b, inner, c))
                : new Binary(new Binary(a, inner, b), outer, c);
            var direct = new Document("Demo", [MainFunction(expression)]).ToSyntaxTree();
            var parsed = Read(direct.ToFullString(), "");
            Check(parsed.Diagnostics.IsEmpty && parsed.ToFullString() == direct.SourceText.Text,
                $"Failed to parse {direct.ToFullString()}");
            Verify(direct);
            Verify(parsed);

            void Verify(SyntaxTree tree)
            {
                var result = (BinaryExpressionSyntax)tree.Root.Functions.Single().ReturnExpression!;
                var nested = right ? result.Right : result.Left;
                if (nested is ParenthesizedExpressionSyntax group) nested = group.Expression;
                Check(result.Operator.Kind == outer && nested is BinaryExpressionSyntax pair && pair.Operator.Kind == inner &&
                    result.DescendantNodes().OfType<IntegerSyntax>().Select(n => n.Number.Text).SequenceEqual(["2", "3", "4"]),
                    $"Wrong grouping in {tree.ToFullString()}");
            }
        }

        foreach (var kind in Enum.GetValues<TokenKind>().Except(operators))
            Reject<ArgumentException>(() =>
                new Document("Demo", [MainFunction(new Binary(a, kind, b))]).ToSyntaxTree(), $"Invalid operator {kind}");
    }

    private static void InvalidDocuments()
    {
        var main = MainFunction(new Name("n"));
        foreach (var invalid in new Document[]
        {
            new("", [main]), new("A..B", [main]), new("Demo.", [main]), new("A; import B", [main]),
            new("Demo", default), new("Demo", []), new("Demo", [null!]),
            new("Demo", [main], ["Demo"]), new("Demo", [main], ["Lib", "Lib"]),
            new("Demo", [main], ["Lib.", "Other"]), new("Demo", [main], [null!]),
            new("Demo", [main with { Parameters = default }]),
            new("Demo", [main with { Parameters = [null!] }]),
            new("Demo", [main with { Parameters = [new("int", "n, int x")] }]),
            new("Demo", [main with { Visibility = (Access)123 }]),
            new("Demo", [main with { Result = null! }]),
            new("Demo", [main with { ReturnType = "int public" }]),
            new("Demo", [main with { Name = "main()" }]),
            new("Demo", [new Record("Missing", [])]),
            new("Demo", [Foo with { Operations = [Identity] }]),
            new("Demo", [Foo with { Fields = [new("int", "value;")] }])
        })
            Reject<ArgumentException>(() => invalid.ToSyntaxTree(), "Invalid document was published");

        var hidden = Foo with { Operations = [Foo.Operations.Single() with { Visibility = Access.Private }] };
        var tree = new Document("Demo", [hidden, Identity, MainFunction(Apply)]).ToSyntaxTree("Hidden.gv");
        var direct = new GiveCompilation([tree]);
        var parsed = new GiveCompilation([Printed(tree)]);
        Check(direct.Package == null && direct.Model == null && !direct.Diagnostics.IsEmpty &&
            direct.Diagnostics.Select(d => d.Diagnostic).SequenceEqual(parsed.Diagnostics.Select(d => d.Diagnostic)) &&
            !direct.GetSemanticModel(tree).HasBinding, "Constructed syntax bypassed private access");
    }
}
