// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class UnfinishedRawHoleChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Give raw hole recovery: " + message);
    }

    public static void Run()
    {
        const string head = "string A(){return ";
        const string prefix = head + "$$\"\"\"";
        const string suffix = "; }int B(){return 1;}";
        var missing = SyntaxTree.ParseGiveText(new(prefix + "{{1}}" + suffix));
        Check(missing.Diagnostics is [{ Code: "GV2025", Span: { Start: 18, Length: 5 } },
                { Code: "MS2001", Span: { Start: 28, Length: 0 } }] &&
            missing.MissingTokens is [{ Kind: TokenKind.TemplateEnd, Span: { Start: 28, Length: 0 } }] &&
            missing.Root.Functions is [_, { Name.Text: "B" }], "expected one missing fence at the semicolon");

        // A short hole closer or a stray brace run already has its own lexical error.
        foreach (var (fragment, bad) in new[] { ("{{1}", new TextSpan(26, 1)), ("{{1}}; }} 💡", new TextSpan(30, 2)) })
        {
            var broken = SyntaxTree.ParseGiveText(new(prefix + fragment + suffix));
            Check(broken.Diagnostics is [{ Code: "GV2025" }, { Code: "GV2026" } brace, ..] &&
                brace.Span == bad && broken.ToFullString() == prefix + fragment + suffix, "lost brace error");
        }

        foreach (int width in new[] { 2, 3 })
        foreach (string fence in new[] { "\"\"\"", "\"\"\"\"\"" })
        {
            string open = new string('$', width) + fence;
            string begin = new('{', width), end = new('}', width);
            string hole = begin + "n" + end;
            DeleteFence(open, hole, fence, suffix);
            DeleteFence(open, hole + "; }" + hole + "💡" + fence[..^1], "\"", suffix);
            DeleteFence(open, "\r\n  " + begin + "$\"💡{n /* } */}\"" + end + "\r\n  ", fence,
                "; \t}string B(){return \"ok\";}");
            DeleteFence(open, hole, fence, " }\"" + suffix, nested: true);

            var closed = SyntaxTree.ParseGiveText(new(head + open + begin + "1" + end + suffix + fence + suffix));
            Check(closed.Diagnostics.IsEmpty && closed.Root.Functions.Length == 2 &&
                closed.Tokens.Single(t => t.Kind == TokenKind.TemplateText).Text == suffix, "split valid text");
        }
        Console.WriteLine("PASS unfinished raw interpolation, ordered missing tokens and repaired plan bytes");
    }

    private static void DeleteFence(string open, string body, string removed, string tail, bool nested = false)
    {
        string head = "namespace Test;\r\npublic string main(int n){return " + (nested ? "$\"{ " : "");
        string left = head + open + body;
        var clean = SyntaxTree.ParseGiveText(new(left + removed + tail, "Hole.gv"));
        var broken = clean.WithChanges([new(new(left.Length, removed.Length), "")]);
        int at = left.Length + tail.IndexOf(';');
        Check(broken.ToFullString() == left + tail &&
            broken.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "B" } next] &&
            next.Name.Span.Start == left.Length + tail.IndexOf('B') &&
            broken.Diagnostics.Single(d => d.Code == "GV2025").Span == new TextSpan(head.Length, open.Length) &&
            !DataCompiler.BindGive(broken).Diagnostics.IsEmpty, "lost source, declaration or error");
        int committed = clean.Tokens.Last(t => t.Kind == TokenKind.HoleEnd && t.Span.End <= left.Length).Span.End;
        Check(clean.Tokens.TakeWhile(t => t.Span.End <= committed).Select(t => (t.Kind, t.Text, t.Span))
            .SequenceEqual(broken.Tokens.TakeWhile(t => t.Span.End <= committed).Select(t => (t.Kind, t.Text, t.Span))),
            "changed tokens through the last complete hole");
        Check(broken.Tokens.Any(t => t.Kind == TokenKind.Semicolon && t.Span == new TextSpan(at, 1)) &&
            (nested ? broken.MissingTokens is [{ Kind: TokenKind.TemplateEnd }, { Kind: TokenKind.HoleEnd },
                { Kind: TokenKind.TemplateEnd }] : broken.MissingTokens is [{ Kind: TokenKind.TemplateEnd }]) &&
            broken.MissingTokens.All(t => t.Span == new TextSpan(at, 0)), "incorrect missing token order or span");

        var repaired = broken.WithChanges([new(new(left.Length, 0), removed)]);
        var expected = DataCompiler.AnalyzeGive(clean).Scalar;
        Check(expected != null && repaired.ToFullString() == clean.ToFullString() &&
            DataCompiler.AnalyzeGive(repaired).Scalar?.Write() == expected.Write() &&
            new GivePackage([clean.SourceText]).Model.Write().SequenceEqual(new GivePackage([repaired.SourceText]).Model.Write()),
            "repair changed the plan or package");
    }
}
