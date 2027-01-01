// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class UnfinishedSingleRawChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Single-dollar raw recovery: " + message);
    }

    public static void Run()
    {
        const string head = "string A(){return $\"\"\"{1}";
        const string tail = "; }int B(){return 1;}";
        var missing = SyntaxTree.ParseGiveText(new(head + tail));
        Check(missing.Root.Functions is [_, { Name.Text: "B" }] &&
            missing.Diagnostics is [{ Code: "GV2025", Span: { Start: 18, Length: 4 } },
                { Code: "MS2001", Span: { Start: 25, Length: 0 } }] &&
            missing.MissingTokens is [{ Kind: TokenKind.TemplateEnd, Span: { Start: 25, Length: 0 } }],
            "the next function became another hole");

        foreach (string fence in new[] { "\"\"\"", "\"\"\"\"\"" })
        {
            Delete(fence, "{n}", "; }");
            Delete(fence, "{n}💡" + fence[..^1], tail, keep: fence.Length - 1);
            Delete(fence, "{ \"quoted ; }\" } {n}", "; \t}string B(){return \"ok\";}");
            Delete(fence, "{ $\"💡{n}; }}\" }", tail);
            foreach (string line in new[] { "\r", "\n", "\r\n" })
            {
                Delete(fence, "{n}💡", "; }" + line + "int B(){return 1;}");
                Delete(fence, line + "  {n}" + line + "  ", tail);
            }
        }

        // Keep actual brace errors on closed strings, ambiguous tails and longer brace runs.
        foreach (var (suffix, length) in new[] { ("; }text\"\"\"", 1), ("; }int B()\"\"\"", 1),
            ("; }text {2}", 1), ("; }}", 2), ("; }Call()", 1) })
        {
            var tree = SyntaxTree.ParseGiveText(new(head + suffix + tail));
            Check(tree.ToFullString() == head + suffix + tail &&
                tree.Diagnostics.Any(d => d.Code == "GV2026" && d.Span == new TextSpan(head.Length + 2, length)),
                "removed an unrelated brace error");
        }
        Console.WriteLine("PASS single-dollar raw fence recovery and preserved brace errors");
    }

    private static void Delete(string fence, string body, string tail, int keep = 0)
    {
        const string head = "namespace Test;\r\npublic string main(int n){return ";
        string left = head + "$" + fence + body;
        string removed = fence[keep..];
        var clean = SyntaxTree.ParseGiveText(new(left + removed + tail, "Single.gv"));
        var broken = clean.WithChanges([new(new(left.Length, removed.Length), "")]);
        int later = tail.IndexOf('B');
        Check(broken.ToFullString() == left + tail && broken.Root.Functions.Length == (later < 0 ? 1 : 2) &&
            (later < 0 || broken.Root.Functions[1].Name.Span == new TextSpan(left.Length + later, 1)),
            "lost source or following declaration");
        Check(broken.Diagnostics is [{ Code: "GV2025" } issue] && issue.Span == new TextSpan(head.Length, fence.Length + 1) &&
            broken.MissingTokens is [{ Kind: TokenKind.TemplateEnd } end] && end.Span == new TextSpan(left.Length, 0) &&
            broken.Tokens.Any(t => t.Kind == TokenKind.Semicolon && t.Span == new TextSpan(left.Length, 1)) &&
            !DataCompiler.BindGive(broken).Diagnostics.IsEmpty, "wrong delimiter span or acceptance");

        var repaired = broken.WithChanges([new(new(left.Length, 0), removed)]);
        var expected = DataCompiler.AnalyzeGive(clean).Scalar;
        Check(expected != null && repaired.ToFullString() == clean.ToFullString() &&
            DataCompiler.AnalyzeGive(repaired).Scalar?.Write() == expected.Write() &&
            new GivePackage([clean.SourceText]).Model.Write().SequenceEqual(new GivePackage([repaired.SourceText]).Model.Write()),
            "changed the repaired plan or package");
    }
}
