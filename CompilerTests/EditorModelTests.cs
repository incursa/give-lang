// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class EditorModelTests
{
    public static void Test()
    {
        CleanParity();
        Snapshots();
        Declarations();
        Scopes();
        Members();
        IncompleteFiles();
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Visible(EditorModel model, int offset, params string[] names)
    {
        var actual = model.GetVisibleSymbols(offset).Select(s => s.Name).ToArray();
        Require(actual.SequenceEqual(names), $"At {offset} expected [{string.Join(", ", names)}], got [{string.Join(", ", actual)}]");
    }

    private static void CleanParity()
    {
        foreach (string text in new[]
        {
            """
            fn main(){let x=read(x);serial s {par p {let q=call read(x);}}
                if gate(q.item){let y=write(y,q.item);}else{let z=opaque(x);}
                return {v=q.item};}
            fn read(i){return {item=i};}
            """,
            """
            type Id(int);
            record Row { Id id; int total; }
            int main(){var n=read(input.total);var id=Id(n);var row=Row(id,n);
                var v=F(row);var w=write(output.total,v);return v+row.total;}
            int F(Row r){if (r.total<2){var i=value(r.id);return i;}else{return r.total;}}
            """
        })
        {
            var tree = SyntaxTree.ParseText(text);
            var strict = SemanticModel.Create(tree);
            Require(strict.Diagnostics.IsEmpty, string.Join(", ", strict.Diagnostics));
            var editor = EditorModel.Create(tree);
            for (int i = 0; i <= text.Length; i++)
                Require(editor.GetSymbolInfo(i) == strict.GetSymbolInfo(i), $"Symbol mismatch at {i}");
        }
    }

    private static void Snapshots()
    {
        const string text = "/* 🌿 */\r\nint main(){var n=1;var x=add(n, ";
        var tree = SyntaxTree.ParseText(text);
        var before = EditorModel.Create(tree);
        int use = text.LastIndexOf('n');
        var expected = new SymbolInfo("n", SymbolKind.Local, new(text.IndexOf("n=1", StringComparison.Ordinal), 1));
        Require(!tree.Diagnostics.IsEmpty && SemanticModel.Create(tree).GetSymbolInfo(use) == null,
            "Strict model accepted a broken file");
        Visible(before, text.Length, "main", "n");
        Require(before.GetSymbolInfo(use) == expected && before.GetSymbolInfo(text.Length) == null,
            "Lost use or bound EOF");
        Require(before.GetSymbolInfo(text.IndexOf('x')) == null, "Published an unfinished declaration");

        var repaired = tree.WithChanges([new(new(0, 0), "// 🪴\n"), new(new(text.Length, 0), "n);return x;}")]);
        var after = EditorModel.Create(repaired);
        int shifted = repaired.SourceText.Text.LastIndexOf('x');
        Require(SemanticModel.Create(repaired).Diagnostics.IsEmpty, "Repair failed");
        Visible(after, shifted, "main", "n", "x");
        Visible(after, repaired.SourceText.Text.Length, "main");
        Require(after.GetSymbolInfo(shifted)?.Definition.Start == repaired.SourceText.Text.IndexOf('x'),
            "Repaired snapshot retained old offsets");
        Require(before.GetSymbolInfo(use) == expected, "Mutation of previous snapshot");
        foreach (int offset in new[] { -1, text.Length + 1 })
        {
            Throws(() => before.GetSymbolInfo(offset));
            Throws(() => before.GetVisibleSymbols(offset));
        }

        static void Throws(Action query)
        {
            try { query(); }
            catch (ArgumentOutOfRangeException) { return; }
            throw new InvalidOperationException("Offset outside snapshot was accepted");
        }
    }

    private static void Declarations()
    {
        const string text = """
            int main(){var a=F(b);var bad=;var b=2;var c=F(b);return c;}
            int F(int n){var d=;return n;}
            int Next(int n){return n;}
            """;
        var model = EditorModel.Create(SyntaxTree.ParseText(text));
        int call = text.IndexOf("F(b)", StringComparison.Ordinal);
        Require(model.GetSymbolInfo(call)?.Definition.Start == text.IndexOf("F(int", StringComparison.Ordinal),
            "Lost forward function signature");
        Require(model.GetSymbolInfo(call + 2) == null, "Resolved a later local");
        int local = text.IndexOf("b=2", StringComparison.Ordinal);
        Visible(model, local, "F", "Next", "a", "main");
        Require(model.GetSymbolInfo(text.LastIndexOf('b'))?.Definition.Start == local, "Lost local after error");
        int last = text.LastIndexOf('n');
        Require(model.GetSymbolInfo(last)?.Definition.Start == text.LastIndexOf("n)", StringComparison.Ordinal),
            "Neighboring parameter resolved in wrong function");
        Visible(model, last, "F", "Next", "main", "n");

        foreach (var partial in new[] { "int Partial(int x,", "type Foo(int", "record Missing" })
            Visible(EditorModel.Create(SyntaxTree.ParseText(partial)), partial.Length);

        const string header = "int F(int a,int b){var F=1;return F;}";
        var collision = EditorModel.Create(SyntaxTree.ParseText(header));
        Visible(collision, header.IndexOf('b'), "F");
        Visible(collision, header.LastIndexOf('F'), "F", "a", "b");
        Require(collision.GetSymbolInfo(header.LastIndexOf('F')) == null, "Resolved an invalid typed shadow");

        const string duplicates = "int main(){var x=1;var x=2;var x=3;return x;}int F(){return 1;}int F(){return 2;}";
        var ambiguous = EditorModel.Create(SyntaxTree.ParseText(duplicates));
        Visible(ambiguous, duplicates.LastIndexOf('x'), "main");
        Require(ambiguous.GetSymbolInfo(duplicates.LastIndexOf('x')) == null &&
            ambiguous.GetSymbolInfo(duplicates.IndexOf('F')) == null, "Guessed ambiguous declaration");
    }

    private static void Scopes()
    {
        const string text = """
            int main(){serial s{par p{var a=1;}}if gate(a){var inner=1;var b=add(inner,a);}
            else{var c=add(inner,a);}if(a){var yes=1;return yes;}else{var no=2;return yes;}}
            """;
        var model = EditorModel.Create(SyntaxTree.ParseText(text));
        int first = text.IndexOf("inner,a", StringComparison.Ordinal);
        int second = text.LastIndexOf("inner,a", StringComparison.Ordinal);
        Visible(model, first, "a", "inner", "main");
        Visible(model, second, "a", "main");
        Require(model.GetSymbolInfo(first)?.Kind == SymbolKind.Local && model.GetSymbolInfo(second) == null,
            "Incorrect named branch visibility");
        int other = text.LastIndexOf("yes", StringComparison.Ordinal);
        Visible(model, other, "a", "main", "no");
        Require(model.GetSymbolInfo(other) == null, "Leaked first return arm");

        const string open = "int main(){var a=1;if g(a){var inner=1;";
        Visible(EditorModel.Create(SyntaxTree.ParseText(open)), open.Length, "a", "inner", "main");
        Visible(EditorModel.Create(SyntaxTree.ParseText(open + "}")), open.Length + 1, "a", "main");
        foreach (var tail in new[] { "return inner;}", "\nif(a){return inner;}else{return inner;}}" })
        {
            var broken = SyntaxTree.ParseText(open + tail);
            var recovered = EditorModel.Create(broken);
            foreach (var token in broken.Tokens.Where(t => t.Text == "inner" && t.Span.Start >= open.Length))
                Require(recovered.GetSymbolInfo(token.Span.Start) == null &&
                    !recovered.GetVisibleSymbols(token.Span.Start).Any(s => s.Name == "inner"),
                    "Leaked a branch local beyond an inserted brace");
        }
    }

    private static void Members()
    {
        const string text = """
            record Row { int cost; }
            int main(){var cost=1;var input=Row(cost);var r=read(input.cost);
            var output=Row(r);var w=write(output.cost,input.cost);var bad=;return output.cost;}
            """;
        var model = EditorModel.Create(SyntaxTree.ParseText(text));
        foreach (var literal in new[] { "input.cost", "output.cost" })
        {
            int host = text.IndexOf(literal, StringComparison.Ordinal);
            int source = text.LastIndexOf(literal, StringComparison.Ordinal);
            Require(model.GetSymbolInfo(host) == null && model.GetSymbolInfo(host + literal.Length - 1) == null,
                "Invented a host symbol");
            Require(model.GetSymbolInfo(source)?.Kind == SymbolKind.Local &&
                model.GetSymbolInfo(source + literal.Length - 1)?.Definition.Start == text.IndexOf("cost", StringComparison.Ordinal),
                "Lost a same-spelled record projection");
        }

        const string legacy = "fn main(){let p=call F();let b=;return {out=p.item};}fn F(){let n=1;return {item=n};}";
        var port = EditorModel.Create(SyntaxTree.ParseText(legacy)).GetSymbolInfo(legacy.IndexOf("item", StringComparison.Ordinal));
        Require(port?.Kind == SymbolKind.ResultPort && port.Definition.Start == legacy.LastIndexOf("item", StringComparison.Ordinal),
            "Lost result port owner");
    }

    private static void IncompleteFiles()
    {
        const string text = "record Pair{int x;int y;}int F(Pair p){var z=p.x+p.y;if(z){return p.x;}else{return z;}}";
        for (int i = 0; i <= text.Length; i++)
        {
            var tree = SyntaxTree.ParseText(text[..i]);
            var model = EditorModel.Create(tree);
            foreach (var symbol in model.GetVisibleSymbols(i))
                Require(symbol.Definition.Length > 0 && model.GetSymbolInfo(symbol.Definition.Start) == symbol,
                    $"Invalid completion after prefix {i}");
            Require(model.GetSymbolInfo(i) == null, $"Missing token at {i} acquired a definition");
        }
    }
}
