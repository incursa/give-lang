// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class SemanticModelTests
{
    public static void Test()
    {
        CheckEveryOffset();
        CheckDiagnostics();
        CheckSnapshots();
        CheckWithoutExpansion();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static SemanticModel Clean(string text)
    {
        var tree = SyntaxTree.ParseText(text);
        var model = SemanticModel.Create(tree);
        Require(ReferenceEquals(tree, model.SyntaxTree), "Model lost the source snapshot");
        Require(model.Diagnostics.IsEmpty, $"Unexpected diagnostics: {string.Join(", ", model.Diagnostics)}");
        return model;
    }

    private static void CheckEveryOffset()
    {
        const string text = "/* 🌿 */\r\n" + """
            fn main() {
                let read = read(read);
                serial region { par group { let pair = call read(read); } }
                if gate(pair /* pair */ . /* item */ item) {
                    let first = check(pair.item);
                    let log = write(first, first);
                } else {
                    let other = call alt(read);
                    let value = check(other.item);
                }
                return { item = pair.item };
            }
            fn read(input) { return { item = input }; }
            fn alt(input) { return { item = input }; }
            // trailing main
            """;
        var model = Clean(text);
        var expected = new SymbolInfo?[text.Length + 1];

        // Each @ marks one occurrence of the name. Unmarked offsets, including
        // resources and builtin operations spelled like declarations, must return null.
        void Symbol(SymbolKind kind, string name, string definition, params string[] uses)
        {
            int Find(string pattern)
            {
                string context = pattern.Replace("@", name);
                int start = text.IndexOf(context, StringComparison.Ordinal);
                Require(start >= 0 && start == text.LastIndexOf(context, StringComparison.Ordinal),
                    $"Ambiguous test occurrence: {context}");
                return start + pattern.IndexOf('@');
            }

            int position = Find(definition);
            var info = new SymbolInfo(name, kind, new(position, name.Length));
            foreach (var start in uses.Select(Find).Prepend(position))
                Array.Fill(expected, info, start, name.Length);
        }

        Symbol(SymbolKind.Function, "main", "fn @");
        Symbol(SymbolKind.Local, "read", "let @", "call read(@)", "call alt(@)");
        Symbol(SymbolKind.Block, "region", "serial @");
        Symbol(SymbolKind.Block, "group", "par @");
        Symbol(SymbolKind.Local, "pair", "let @", "gate(@", "check(@", "item = @");
        Symbol(SymbolKind.Block, "gate", "if @");
        Symbol(SymbolKind.Local, "first", "let @", "first, @");
        Symbol(SymbolKind.Local, "log", "let @");
        Symbol(SymbolKind.Local, "other", "let @", "check(@");
        Symbol(SymbolKind.Local, "value", "let @");
        Symbol(SymbolKind.ResultPort, "item", "return { @ = pair");
        foreach (var helper in new[] { "read", "alt" })
        {
            Symbol(SymbolKind.Function, helper, "fn @", "call @");
            Symbol(SymbolKind.Parameter, "input", $"fn {helper}(@", $"fn {helper}(input) {{ return {{ item = @");
        }
        Symbol(SymbolKind.ResultPort, "item", "read(input) { return { @", "*/ @)", "check(pair.@)", "pair.@ }");
        Symbol(SymbolKind.ResultPort, "item", "alt(input) { return { @", "other.@");

        for (int i = 0; i <= text.Length; i++)
        {
            var actual = model.GetSymbolInfo(i);
            Require(actual == expected[i], $"Symbol at {i}: expected {expected[i]}, got {actual}");
        }
        foreach (int invalid in new[] { -1, text.Length + 1 })
        {
            try { model.GetSymbolInfo(invalid); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException($"Accepted offset {invalid}");
        }
    }

    private static void CheckDiagnostics()
    {
        foreach (string text in new[]
        {
            "",
            "fn main() { let x=?; return {}; }",
            "fn main() { let x=1 return {a=x}; }",
            "fn main() { let x=1; if b(x) { let y=xop(); } else { let z=check(y); } return {a=y}; }",
            "fn main() { let x=check(y); let y=1; let x=2; return {r=x, r=y}; }",
            "fn main() { let p=call f(); return {r=p.bad}; } fn f() {return {};}",
            "fn main() { let x=call main(); return {}; }"
        })
        {
            var tree = SyntaxTree.ParseText(text);
            var expected = tree.Diagnostics.IsEmpty ? Binder.Bind(tree.Root).Diagnostics : tree.Diagnostics;
            var model = SemanticModel.Create(tree);
            Require(!expected.IsEmpty && expected.SequenceEqual(model.Diagnostics), $"Diagnostics changed: {text}");
            for (int i = 0; i <= text.Length; i++)
                Require(model.GetSymbolInfo(i) is null, $"Invalid snapshot exposed a symbol at {i}");
        }
    }

    private static void CheckSnapshots()
    {
        const string text = "fn main() { let x=1; let X=2; return {r=x}; }";
        var before = Clean(text);
        var after = Clean(text.Replace("r=x", "r=X"));
        int use = text.LastIndexOf('x');
        var original = new SymbolInfo("x", SymbolKind.Local, new(text.IndexOf('x'), 1));
        var edited = new SymbolInfo("X", SymbolKind.Local, new(text.IndexOf('X'), 1));
        Parallel.For(0, 128, _ =>
        {
            Require(before.GetSymbolInfo(use) == original && after.GetSymbolInfo(use) == edited,
                "Definition leaked between snapshots");
        });
    }

    private static void CheckWithoutExpansion()
    {
        // Over the v0 expansion budget. Navigation requires binding only.
        string text = "fn main() {" + string.Concat(Enumerable.Range(0, 1025).Select(i => $"let n{i}=1;"))
            + "return {result=n1024};}";
        var model = Clean(text);
        Require(model.GetSymbolInfo(text.LastIndexOf("n1024", StringComparison.Ordinal)) ==
            new SymbolInfo("n1024", SymbolKind.Local, new(text.IndexOf("n1024", StringComparison.Ordinal), 5)),
            "An expansion budget prevented navigation");
    }
}
