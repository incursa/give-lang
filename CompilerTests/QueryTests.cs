// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class QueryTests
{
    public static void Test()
    {
        const string path = "examples/text/sample.msf";
        var original = EditorQuery.Read(path, 9, 38, null);
        Require(original is { NodeKind: nameof(ReferenceSyntax), TokenKind: "Identifier",
            Definition: { Name: "early", Kind: "ResultPort", Line: 16, Column: 14 } },
            "Call result should resolve to the declared output");
        var updated = EditorQuery.Read(path, 10, 38, "fixtures/edits/insert-line.json");
        Require(updated.Definition is { Name: "early", Line: 17, Column: 14 },
            "Unsaved change must shift both reference and definition");
        Require(EditorQuery.Read(path, 9, 38, null).Definition == original.Definition, "Query changed the input file");

        var tree = SyntaxTree.ParseText("fn main() { let a = read(a); return { x = a }; }");
        var value = EditorQuery.At(tree, 1, tree.SourceText.Text.LastIndexOf('a') + 1);
        Require(value.Definition is { Name: "a", Kind: "Local", Column: 17 }, "Local declaration");
        var resource = EditorQuery.At(tree, 1, tree.SourceText.Text.IndexOf("(a)", StringComparison.Ordinal) + 2);
        Require(resource.TokenKind == "Identifier" && resource.Definition is null, "Resource is a literal name");
        Require(EditorQuery.At(tree, 1, 3) is { Definition: null, TokenKind: null }, "No token inside trivia");
        Require(EditorQuery.At(tree, 1, tree.SourceText.Text.Length + 1) is
            { NodeKind: nameof(CompilationUnitSyntax), Definition: null, TokenKind: null }, "EOF lookup");

        var damaged = tree.WithChanges([new(new(tree.SourceText.Text.IndexOf(';'), 1), "")]);
        var query = EditorQuery.At(damaged, 1, 17);
        Require(!query.Diagnostics.IsEmpty && query.Definition is null, "Incomplete document exposed a symbol");
        Require(EditorQuery.At(tree, 1, 17).Definition != null, "Old snapshot changed");

        // The source is well-bound but beyond the expansion limit. Editor lookup must avoid lowering.
        string large = "fn main() { " + string.Concat(Enumerable.Range(0, 1025).Select(i => $"let n{i} = 0; "))
            + "return { v = n1024 }; }";
        var last = EditorQuery.At(SyntaxTree.ParseText(large), 1, large.LastIndexOf("n1024", StringComparison.Ordinal) + 1);
        Require(last.Definition?.Name == "n1024" && last.Diagnostics.IsEmpty, "Query attempted expansion");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
