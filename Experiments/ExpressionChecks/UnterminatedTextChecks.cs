// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class UnterminatedTextChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Unterminated Give text: " + message);
    }

    public static void Run()
    {
        const string head = "namespace Demo;\r\npublic string main(){return ";
        const string later = "int Later(){return 1;}";
        foreach (string value in new[] { "💡", "a;}\\\"b", "end\\\\" })
        foreach (string tail in new[] { ";}" + later, "; \t}\r\n" + later, ";}/* 🌱\r\n} */" + later })
        {
            string left = head + "\"" + value;
            var source = new SourceText(left + "\"" + tail, "Demo.gv");
            var original = SyntaxTree.ParseGiveText(source);
            Check(DataCompiler.BindGive(original).Diagnostics.IsEmpty, "valid quote rejected");
            var broken = original.WithChanges([new(new(left.Length, 1), "")]);
            Check(broken.ToFullString() == left + tail && broken.MissingTokens.IsEmpty &&
                broken.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "Later" } laterFunction] &&
                laterFunction.Name.Span.Start == left.Length + tail.IndexOf("Later", StringComparison.Ordinal),
                "lost declaration or delimiter");
            Check(broken.Diagnostics is [{ Code: "MS1003" } issue] && issue.Span == new TextSpan(head.Length, 1) &&
                !DataCompiler.BindGive(broken).Diagnostics.IsEmpty, "missing quote accepted or wrong diagnostic");
            Check(broken.Tokens.Single(t => t.Kind == TokenKind.QuotedText).Span ==
                TextSpan.FromBounds(head.Length, left.Length) &&
                broken.Tokens.First(t => t.Kind == TokenKind.Semicolon && t.Span.Start >= head.Length).Span.Start == left.Length,
                "split literal or swallowed terminator");
            var repaired = broken.WithChanges([new(new(left.Length, 0), "\"")]);
            Check(repaired.ToFullString() == source.Text && DataCompiler.BindGive(repaired).Diagnostics.IsEmpty,
                "repair changed the program");
        }

        const string outer = "string main(){return $\"{ ";
        const string nested = outer + "\"💡";
        const string suffix = ";}" + later;
        var hole = SyntaxTree.ParseGiveText(new(nested + suffix));
        Check(hole.ToFullString() == nested + suffix && hole.Root.Functions is [_, { Name.Text: "Later" }] &&
            hole.Diagnostics.Any(d => d.Code == "MS1003" && d.Span == new TextSpan(outer.Length, 1)) &&
            hole.MissingTokens is [{ Kind: TokenKind.HoleEnd }, { Kind: TokenKind.TemplateEnd }] &&
            hole.MissingTokens.All(t => t.Span == new TextSpan(nested.Length, 0)), "lost nested hole boundary");
        Check(DataCompiler.BindGive(hole.WithChanges([new(new(nested.Length, 0), "\"}\"")])).Diagnostics.IsEmpty,
            "nested repair failed");

        foreach (string literal in new[] { "\"💡;}int B(){return 1;}\"", "\"\\\"; }\"",
            "$\"{ \"💡;}\" }\"", "$\"{ $\"{ \"x;}\" }\" }\"" })
        {
            var tree = SyntaxTree.ParseGiveText(new(head + literal + suffix));
            Check(tree.ToFullString() == head + literal + suffix &&
                DataCompiler.BindGive(tree).Diagnostics.IsEmpty, "closed text recovered as a statement");
        }
        const string legacy = "\"💡;}" + later;
        Check(Lexer.Lex(legacy) is { Tokens: [{ Kind: TokenKind.QuotedText } token, { Kind: TokenKind.EndOfFile }],
            Diagnostics: [{ Code: "MS1003" }] } && token.Text == legacy, "changed legacy tape");
        Console.WriteLine("PASS Give quote deletion, same-line declaration, interpolation, trivia and legacy spelling");
    }
}
