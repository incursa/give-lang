// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class FragmentBoundaryChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Give fragment boundary: " + message);
    }

    public static void Run()
    {
        const string head = "string main(){\rreturn ";
        const string pair = "\\uD83D\\uDCA1";
        const string nested = "{$\"💡{1/*}*/}\"}";
        foreach (var (left, right) in new[] {
            ("\"", pair + "\""),
            ("$\"\\u0024", "\\u007B{1}\\u007D\""),
            ("\"💡", "\\\"\""),
            ("$\"{ /*🙂\r*/ \"", pair + "\" }\""),
            ("$\"{1/*\r}*/}", "\\\"\""),
            ("$\"", "{{" + nested + "\""),
            ("$\"" + nested, "}}\""),
            ("$\"{$\"{1}💡", "\\n\"}\"")
        })
        foreach (string bad in new[] { "\\u", "\\u0", "\\u12", "\\u123" })
        {
            string prefix = head + left;
            string suffix = right + ";}";
            var file = new SourceText(prefix + bad + suffix, "Literal.gv");
            var tree = SyntaxTree.ParseGiveText(file);
            var issue = DataCompiler.BindGive(tree).Diagnostics.Single();
            Check(tree.ToFullString() == file.Text && issue.Code == "GV2020" &&
                issue.Span == new TextSpan(prefix.Length, bad.Length), $"split escape in {file.Text}");
            var fixedTree = tree.WithChanges([new(issue.Span, "")]);
            Check(fixedTree.ToFullString() == prefix + suffix &&
                DataCompiler.BindGive(fixedTree).Diagnostics.IsEmpty, "removing the error damaged adjacent text");
        }

        // The parser can still be waiting for a semicolon and closing brace at EOF.
        var eof = SyntaxTree.ParseGiveText(new(head + "$\"\\u{{\""));
        Check(eof.Diagnostics.Single(d => d.Code == "GV2020").Span == new TextSpan(head.Length + 2, 2) &&
            eof.Tokens[^1].Span == new TextSpan(eof.SourceText.Text.Length, 0), "doubled brace at EOF");

        // The margin error after a nested hole must cover both UTF-16 units.
        string margin = head + "$$\"\"\"\r  {" + nested + "}\r ";
        var raw = SyntaxTree.ParseGiveText(new(margin + "💡\r  \"\"\";}"));
        Check(raw.Diagnostics is [{ Code: "GV2027" } issueAtMargin] &&
            issueAtMargin.Span == new TextSpan(margin.Length, 2) &&
            raw.SourceText.GetLinePosition(issueAtMargin.Span.End) == (3, 3), "margin after nested hole");

        // Braces in a plain quoted string are independent characters. A
        // dollar sign has no short JSON escape in either spelling.
        foreach (var (literalText, start, length) in new[] {
            ("\"\\u{{\"", 1, 3), ("\"\\$\"", 1, 2), ("$\"\\$\"", 2, 2)
        })
        {
            var invalid = SyntaxTree.ParseGiveText(new(head + literalText + ";}"));
            Check(DataCompiler.BindGive(invalid).Diagnostics is [{ Code: "GV2020" } failure] &&
                failure.Span == new TextSpan(head.Length + start, length), "unrelated invalid escape");
        }

        // Templates report lexical errors before binding selects a mode.
        // Historical plain-string errors still use the full token span.
        const string literal = "\"\\u" + pair + "\"";
        var plain = SyntaxTree.ParseGiveText(new(head + literal + ";}"));
        foreach (var (mode, replay) in new[] { (GiveTextMode.LegacyExpansion, false), (GiveTextMode.Inline, true) })
            Check(DataCompiler.BindGive(plain, mode, replay).Diagnostics is [{ Code: "GV2020" } old] &&
                old.Span == new TextSpan(head.Length, literal.Length), "historical whole-token span");
        Console.WriteLine("PASS incomplete Unicode escapes, nested holes, CR-only margins and EOF");
    }
}
