// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class InterpolationRecoveryChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Give interpolation recovery: " + message);
    }

    public static void Run()
    {
        const string prefix = "namespace Label;\r\npublic string main(int n){return $\"💡";
        const string later = "int Later(){return 1;}";
        foreach (string operand in new[] { "n", "42", "';'", "\";\"", "$\"{n}\"", "n[0]", "if(true){1}else{2}" })
        foreach (string suffix in new[] { "\";}" + later, "\" \t;}string Later(){return \"next\";}" })
        {
            string before = prefix + "{" + operand;
            var tree = SyntaxTree.ParseGiveText(new(before + suffix));
            Check(tree.ToFullString() == before + suffix &&
                tree.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "Later" }], "lost same-line declaration");
            Check(tree.Diagnostics is [{ Code: "GV2026" } issue] && issue.Span == new TextSpan(prefix.Length, 1) &&
                tree.MissingTokens is [{ Kind: TokenKind.HoleEnd } missing] &&
                missing.Span == new TextSpan(before.Length, 0), "expected one missing brace at the quote");
            Check(tree.Tokens.Any(t => t.Kind == TokenKind.TemplateEnd && t.Span == new TextSpan(before.Length, 1)) &&
                tree.Tokens.Any(t => t.Kind == TokenKind.Semicolon &&
                    t.Span.Start == before.Length + suffix.IndexOf(';')), "lost real delimiter or semicolon");
            Check(!DataCompiler.BindGive(tree).Diagnostics.IsEmpty, "accepted unfinished interpolation");
            var repaired = tree.WithChanges([new(new(before.Length, 0), "}")]);
            Check(repaired.ToFullString() == before + "}" + suffix &&
                DataCompiler.BindGive(repaired).Diagnostics.IsEmpty, $"failed repair after {operand}");
        }

        foreach (string body in new[] {
            "quoted\\\";still text", "{\";start\\\";end\"}", "{\"a\" + \";b\"}",
            "{if(true){\";\"}else{\";b\"}}", "{$\"{n};\\\";\"}", "{(\";inside\")}"
        })
        {
            string source = prefix + body + "\";}" + later;
            var tree = SyntaxTree.ParseGiveText(new(source));
            Check(tree.ToFullString() == source && tree.MissingTokens.IsEmpty &&
                DataCompiler.BindGive(tree).Diagnostics.IsEmpty, $"damaged valid literal {body}");
        }

        const string broken = "string main(int n){return $\"{n\";}" + later;
        var recovery = SyntaxTree.ParseGiveText(new(broken));
        Check(recovery.Root.Functions is [_, { Name.Text: "Later" }] &&
            recovery.Diagnostics is [{ Code: "GV2026", Span: { Start: 28, Length: 1 } },
                { Code: "MS2001", Span: { Start: 30, Length: 0 } }], "wrong unscoped recovery or spans");

        // A cast can precede a string syntactically. Leave its type to the binder.
        Check(SyntaxTree.ParseGiveText(new(prefix + "{(int)\";\"}\";}")).Diagnostics.IsEmpty, "premature cast recovery");
        Console.WriteLine("PASS Give interpolation recovery, declarations, nested quotes and semicolons");
    }
}
