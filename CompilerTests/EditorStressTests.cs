// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class EditorStressTests
{
    public static void Test()
    {
        TypeBetweenFunctions(
            "/* 📎 */\r\nint main(){var n=1;var answer=Last(n);return answer;}\r\n",
            "int Draft(int arg){// 🪶\r\nvar same=Last(arg);if(arg){return same*2;}else{return arg;}}",
            "\nint Last(int arg){var same=arg+1;return same;}");
        TypeBetweenFunctions(
            "fn main(){let n=1;let answer=call Last(n);return{value=answer.x};}\n",
            "fn Draft(arg){let same=call Last(arg);return{x=same.x};}",
            "\rfn Last(arg){let same=add(arg,arg);return{x=same};}");
        RecoveryBoundaries();
        AmbiguousHelper();
        ScopeAtHoles();
        ConcurrentEdits();
    }

    // Strict binding on the two intact functions is an independent oracle.
    // A forward use in main and its target (including v0 result ports) shift differently.
    private static void TypeBetweenFunctions(string before, string draft, string after)
    {
        var tree = SyntaxTree.ParseText(before + after, "typing.msf");
        var baseline = SemanticModel.Create(tree);
        Require(baseline.Diagnostics.IsEmpty, "Invalid editor baseline");
        for (int length = 1; length <= draft.Length; length++)
        {
            int at = before.Length + length - 1;
            tree = tree.WithChanges([new(new(at, 0), draft[(length - 1)..length])]);
            var editor = Inspect(tree, before + draft[..length] + after);
            Require(tree.Root.Functions is [{ Name.Text: "main" }, .., { Name.Text: "Last" }] &&
                tree.Diagnostics.All(d => d.Span.Start >= before.Length && d.Span.End <= at + 1),
                $"Typing prefix {length} damaged a neighbor");

            for (int i = 0; i < before.Length + after.Length; i++)
            {
                int offset = Shift(i);
                var expected = baseline.GetSymbolInfo(i);
                if (expected is { Definition: var definition })
                    expected = expected with { Definition = new(Shift(definition.Start), definition.Length) };
                if (editor.GetSymbolInfo(offset) != expected)
                    throw new InvalidOperationException($"Lost binding at {offset} after typing '{draft[..length]}'");
            }

            int Shift(int position) => position < before.Length ? position : position + length;
        }
        Require(new Compilation(tree).Emit().Success, "Finished draft did not compile");
    }

    private static void RecoveryBoundaries()
    {
        // Without '=', "x F(" resembles a second typed declaration. The real F
        // must stay unique and the assignment after the hole must stay in main.
        const string call = "int main(){var a=1; var x F(a); var kept=2;return kept;}int F(int x){return x;}";
        var tree = SyntaxTree.ParseText(call);
        var model = Inspect(tree, call);
        int kept = call.LastIndexOf("kept", StringComparison.Ordinal);
        Require(!tree.Diagnostics.IsEmpty && tree.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "F" }] &&
            model.GetSymbolInfo(call.IndexOf("F(", StringComparison.Ordinal))?.Definition == tree.Root.Functions[1].Name.Span &&
            model.GetSymbolInfo(kept)?.Definition == tree.Root.Functions[0].Body[^1].Name.Span,
            "Missing '=' split the caller or obscured the real helper");

        // A recovered closing brace is still a lexical scope boundary.
        const string branch = "int main(){var a=1;if g(a){var inner=1;\nif(a){return inner;}else{return inner;}}";
        var split = SyntaxTree.ParseText(branch);
        var editor = Inspect(split, branch);
        Require(split.Root.Functions.Single().ConditionalReturn != null &&
            split.MissingTokens.Any(t => t.Kind == TokenKind.CloseBrace), "Missing branch delimiter went unnoticed");
        int first = branch.IndexOf("inner;", StringComparison.Ordinal);
        int last = branch.LastIndexOf("inner;", StringComparison.Ordinal);
        foreach (int offset in new[] { first, last })
        {
            Require(split.FindNode(offset) is ReferenceSyntax, "Recovered return lost its reference");
            Require(editor.GetSymbolInfo(offset) == null && !editor.GetVisibleSymbols(offset).Any(s => s.Name == "inner"),
                "Branch-private local escaped a recovered brace");
        }
    }

    private static void AmbiguousHelper()
    {
        const string source = """
            int main(){var n=2;var answer=Twice(n);return answer;}
            int Twice(int x){return x*2;}
            int Twice(int x){return x*3;}
            """;
        int call = source.IndexOf("Twice", StringComparison.Ordinal);
        int duplicate = source.LastIndexOf("Twice", StringComparison.Ordinal);
        var tree = SyntaxTree.ParseText(source);
        var broken = Inspect(tree, source);
        Require(broken.GetSymbolInfo(call) == null && !broken.GetVisibleSymbols(call).Any(s => s.Name == "Twice"),
            "Ambiguous helper was offered as a unique definition");
        var fixedTree = tree.WithChanges([new(new(duplicate, 5), "Triple")]);
        var repaired = Inspect(fixedTree, source[..duplicate] + "Triple" + source[(duplicate + 5)..]);
        Require(repaired.GetSymbolInfo(call)?.Definition == tree.Root.Functions[1].Name.Span &&
            broken.GetSymbolInfo(call) == null, "Repair did not isolate helper signatures by snapshot");
    }

    private static void ScopeAtHoles()
    {
        const string source = """
            int main(){var start=2;var result=Work(start);return result;}
            int Work(int arg){
                serial group {var outer=arg;}
                if gate(arg){
                    var left=outer; var first=left+;
                }else{
                    var right=outer; var second=right+;
                }
                var third=outer+; return outer;
            }
            int Other(int arg){var outer=arg;return outer;}
            """;
        var tree = SyntaxTree.ParseText(source);
        var editor = Inspect(tree, source);
        Require(!tree.Diagnostics.IsEmpty && !new Compilation(tree).Emit().Success,
            "Tolerant analysis accepted incomplete expressions");
        int outer = source.IndexOf("outer=", StringComparison.Ordinal);
        foreach (string name in new[] { "left", "right", "outer" })
        {
            int hole = source.IndexOf(name + "+;", StringComparison.Ordinal) + name.Length + 1;
            var visible = editor.GetVisibleSymbols(hole);
            var locals = visible.Where(s => s.Kind is SymbolKind.Local or SymbolKind.Parameter).ToArray();
            string[] expected = name == "outer" ? ["arg", "outer"] : ["arg", "outer", name];
            Require(locals.Select(s => s.Name).Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)) &&
                locals.Single(s => s.Name == "outer").Definition == new TextSpan(outer, 5),
                $"Wrong scope at {name}+ in partial function: {string.Join(", ", locals.Select(s => s.Name))}");
            Require(visible.Any(s => s is { Kind: SymbolKind.Function, Name: "Other" }),
                "Independent helper missing from completion");
        }
    }

    private static void ConcurrentEdits()
    {
        const string head = "int main(){var a=3;var b=4;var pending=";
        const string tail = ";\r\nreturn pending;}\nint Square(int x){return x*x;}";
        const string expression = "Square(a)";
        var original = SyntaxTree.ParseText(head + expression + tail);
        var model = EditorModel.Create(original);
        var use = new SymbolInfo("Square", SymbolKind.Function, original.Root.Functions[^1].Name.Span);

        // A block comment can hide the following declaration altogether. Closing
        // it with one edit must restore the target at its new UTF-16 position.
        int gap = head.Length + expression.Length + 1;
        const string comment = "/*🦋";
        var open = original.WithChanges([new(new(gap, 0), comment)]);
        var hidden = Inspect(open, original.SourceText.Text.Insert(gap, comment));
        Require(open.Diagnostics.Any(d => d.Code == "MS1002" && d.Span == new TextSpan(gap, 2)) &&
            hidden.GetSymbolInfo(head.Length) == null && !hidden.GetVisibleSymbols(gap).Any(s => s.Name == "Square"),
            "Unterminated comment left a phantom helper");
        var closed = open.WithChanges([new(new(gap + comment.Length, 0), "*/")]);
        var restored = Inspect(closed, original.SourceText.Text.Insert(gap, comment + "*/"));
        Require(restored.GetSymbolInfo(head.Length)?.Definition.Start == use.Definition.Start + comment.Length + 2,
            "Closing a comment did not restore the shifted helper");

        string[] replacements = ["", "?", "😀", "\ud800", "\udfff", "\0", "/*", "/*\ud800*/", "//\r\n", "(", "b", "a+", "b.", "Square("];
        Parallel.For(0, expression.Length * replacements.Length, i =>
        {
            int at = head.Length + i / replacements.Length;
            string replacement = replacements[i % replacements.Length];
            var changed = original.WithChanges([new(new(at, 1), replacement)]);
            string text = original.SourceText.Text.Remove(at, 1).Insert(at, replacement);
            var editor = Inspect(changed, text);
            var fresh = SyntaxTree.ParseText(text);
            var freshEditor = EditorModel.Create(fresh);
            var visible = editor.GetVisibleSymbols(at);
            Require(changed.Diagnostics.SequenceEqual(fresh.Diagnostics) &&
                visible.SequenceEqual(freshEditor.GetVisibleSymbols(at)) &&
                visible.All(s => editor.GetSymbolInfo(s.Definition.Start) == s),
                $"Edited and fresh snapshots disagree at mutation {i}");
            for (int j = 0; j <= text.Length; j++)
                if (editor.GetSymbolInfo(j) != freshEditor.GetSymbolInfo(j))
                    throw new InvalidOperationException($"Stale symbol at {j} for mutation {i}");
            Require(model.GetSymbolInfo(head.Length) == use && original.ToFullString() == head + expression + tail,
                "An edit changed the shared original");
        });

        foreach (string suffix in new[] { "Square(", "(a+", "a/* 🧩 */+", "a+\ud800", "a+\r\n" })
        {
            var partial = SyntaxTree.ParseText(head + suffix);
            var editor = Inspect(partial, head + suffix);
            var visible = editor.GetVisibleSymbols(partial.SourceText.Text.Length);
            Require(visible.Where(s => s.Kind == SymbolKind.Local).Select(s => s.Name)
                .Order(StringComparer.Ordinal).SequenceEqual(["a", "b"]), $"Wrong locals at EOF after {suffix}");
        }
    }

    private static EditorModel Inspect(SyntaxTree tree, string text)
    {
        Require(tree.ToFullString() == text && tree.SourceText.Text == text &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= text.Length),
            "Recovery changed the original UTF-16 source or inserted a real token");
        var strict = SemanticModel.Create(tree);
        var editor = EditorModel.Create(tree);
        Require(tree.Diagnostics.IsEmpty || strict.Diagnostics.SequenceEqual(tree.Diagnostics),
            "Partial syntax changed strict diagnostics");
        var owners = new SyntaxNode[text.Length + 1];
        Array.Fill(owners, tree.Root);
        foreach (var node in tree.Root.DescendantNodes())
            Array.Fill(owners, node, node.Span.Start, node.Span.Length);

        for (int i = 0; i <= text.Length; i++)
        {
            var info = editor.GetSymbolInfo(i);
            var bound = strict.GetSymbolInfo(i);
            if (strict.Diagnostics.IsEmpty ? bound != info : bound != null)
                throw new InvalidOperationException($"Strict/editor contract broken at {i} in '{text}'");
            if (!ReferenceEquals(owners[i], tree.FindNode(i)))
                throw new InvalidOperationException($"Wrong syntax owner at {i} in '{text}'");
            if (info == null) continue;
            var token = tree.FindToken(i);
            var definition = tree.FindToken(info.Definition.Start);
            if (i < token.Span.Start || token.Kind != TokenKind.Identifier || token.Text != info.Name ||
                definition.Span != info.Definition || definition.Text != info.Name || definition.Kind != TokenKind.Identifier)
                throw new InvalidOperationException($"Phantom binding {info} at {i} in '{text}'");
        }
        return editor;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
