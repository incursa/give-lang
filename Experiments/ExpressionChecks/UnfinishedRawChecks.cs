// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class UnfinishedRawChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Give raw recovery: " + message);
    }

    public static void Run()
    {
        const string head = "namespace Test;\r\npublic string main(){return ";
        const string tail = ";}int Later(){return 1;}";
        foreach (string fence in new[] { "\"\"\"", "\"\"\"\"\"" })
        {
            DeleteCloser(head, fence, "💡", tail);
            DeleteCloser(head, fence, "💡", tail, keep: fence.Length - 1);
            DeleteCloser(head, fence, "💡", "; \t}string Later(){return \"ok\";}");
            foreach (string line in new[] { "\r", "\n", "\r\n" })
                DeleteCloser(head, fence, line + "  💡" + line + "  ",
                    "; }/*" + line + "🌱 */" + line + "int Later(){return 1;}");
            DeleteCloser(head + "$\"{ ", fence, "💡", " }\"" + tail, nested: true);

            // Brace runs shorter than the dollar count stay literal.
            foreach (string dollars in new[] { "$$", "$$$" })
            {
                string braces = new string('{', dollars.Length - 1) + "💡" + new string('}', dollars.Length - 1);
                DeleteCloser(head, fence, braces, tail, dollars: dollars);
                DeleteCloser(head, fence, braces, tail, keep: fence.Length - 1, dollars: dollars);
                DeleteCloser(head, fence, "\r\n  " + braces + "\r\n  ",
                    "; \t}string Later(){return \"ok\";}", dollars: dollars);
                DeleteCloser(head + "$\"{ ", fence, braces, " }\"" + tail, nested: true, dollars: dollars);

                string literal = braces + "; " + new string('}', dollars.Length - 1) + "int Fake(){return 1;}";
                var closed = SyntaxTree.ParseGiveText(new(head + dollars + fence + literal + fence + tail));
                Check(closed.Root.Functions is [_, { Name.Text: "Later" }] &&
                    closed.Tokens.Single(t => t.Kind == TokenKind.TemplateText).Text == literal &&
                    DataCompiler.BindGive(closed).Diagnostics.IsEmpty, "split closed multi-dollar text");
            }

            // A real fence always wins, even around text that looks like a declaration.
            string content = "💡;}int Fake(){return 1;}";
            var valid = SyntaxTree.ParseGiveText(new(head + fence + content + fence + tail));
            Check(valid.Root.Functions is [_, { Name.Text: "Later" }] &&
                valid.Tokens.Single(t => t.Kind == TokenKind.TemplateText).Text == content &&
                DataCompiler.BindGive(valid).Diagnostics.IsEmpty, "closed raw text split");
        }
        // Earlier lexical errors must not trigger additional zero-hole recovery.
        const string damaged = "@ string A(){return $$\"\"\"text; }int B(){return 1;}";
        var error = SyntaxTree.ParseGiveText(new(damaged));
        Check(error.Diagnostics is [{ Code: "MS1001" }, { Code: "GV2025" }, { Code: "MS2001" } missing] &&
            missing.Span == new TextSpan(damaged.Length, 0) && error.ToFullString() == damaged,
            "changed recovery after an earlier lexical error");
        Console.WriteLine("PASS unfinished raw text, nested operand, UTF-16 edits and repaired plan bytes");
    }

    private static void DeleteCloser(string head, string fence, string body, string tail,
        int keep = 0, bool nested = false, string dollars = "")
    {
        string left = head + dollars + fence + body + fence[..keep];
        string removed = fence[keep..];
        var clean = SyntaxTree.ParseGiveText(new(left + removed + tail, "Raw.gv"));
        var broken = clean.WithChanges([new(new(left.Length, removed.Length), "")]);
        int semicolon = left.Length + tail.IndexOf(';');
        Check(broken.ToFullString() == left + tail &&
            broken.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "Later" } next] &&
            next.Name.Span.Start == left.Length + tail.IndexOf("Later", StringComparison.Ordinal),
            "lost declaration or source text");
        Check(broken.Diagnostics.Single(d => d.Code == "GV2025").Span == new TextSpan(head.Length, dollars.Length + fence.Length) &&
            broken.Tokens.Any(t => t.Kind == TokenKind.Semicolon && t.Span == new TextSpan(semicolon, 1)) &&
            (nested ? broken.MissingTokens is [{ Kind: TokenKind.TemplateEnd }, { Kind: TokenKind.HoleEnd },
                { Kind: TokenKind.TemplateEnd }] : broken.MissingTokens is [{ Kind: TokenKind.TemplateEnd }]) &&
            broken.MissingTokens.All(t => t.Span == new TextSpan(semicolon, 0)) &&
            !DataCompiler.BindGive(broken).Diagnostics.IsEmpty, "wrong recovery spans or acceptance");

        var repaired = broken.WithChanges([new(new(left.Length, 0), removed)]);
        var expected = DataCompiler.AnalyzeGive(clean).Scalar;
        Check(repaired.ToFullString() == clean.ToFullString() && expected != null &&
            DataCompiler.AnalyzeGive(repaired).Scalar?.Write() == expected.Write() &&
            new GivePackage([clean.SourceText]).Model.Write().SequenceEqual(new GivePackage([repaired.SourceText]).Model.Write()),
            "repair changed the plan or package");
    }
}
