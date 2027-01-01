// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class LexerLiteralChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Give literal: " + message);
    }

    private static SyntaxTree Parse(string text)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(text, "Literal.gv"));
        Check(tree.ToFullString() == text, "source lost");
        int next = 0;
        foreach (var token in tree.Tokens)
        {
            foreach (var trivia in token.LeadingTrivia)
            {
                Check(trivia.Span == new TextSpan(next, trivia.Text.Length), "trivia gap");
                next = trivia.Span.End;
            }
            Check(token.Span == new TextSpan(next, token.Text.Length), "token gap");
            next = token.Span.End;
        }
        Check(tree.Tokens[^1].Span == new TextSpan(text.Length, 0), "bad EOF");
        return tree;
    }

    public static void Run()
    {
        // Only the bad escape should be marked, even after decoded braces,
        // a valid escaped surrogate pair, a hole and a literal astral scalar.
        const string head = "namespace Test;\r\npublic string main(int n){\r" +
            "var alias=n;\nreturn if(false){\r\n";
        const string prefix = "$\"{{\\uD83D\\uDCA1}}{alias}💡";
        const string tail = "\"}else{\"ok\"};}\nint Later(){return 1;}";
        string[] bad = ["\\q", "\\💡", "\\u", "\\u01", "\\u00💡", "\\u123z",
            "\\uD800", "\\uDFFF", "\t"];
        foreach (string error in bad)
        {
            var tree = Parse(head + prefix + error + tail);
            var issue = tree.Diagnostics.Single();
            Check(issue.Code == "GV2020" && issue.Span == new TextSpan(head.Length + prefix.Length, error.Length),
                $"wrong escape range for {error}");
            var source = tree.SourceText;
            Check(source.GetLinePosition(issue.Span.Start) == (4, prefix.Length) &&
                source.Format(issue).StartsWith($"Literal.gv(5,{prefix.Length + 1}): error GV2020:", StringComparison.Ordinal),
                "wrong UTF-16 column");
            Check(tree.Tokens.Any(t => t.Text == "Later") &&
                DataCompiler.BindGive(tree).Diagnostics.Contains(issue), "dormant invalid template escaped validation");
            var repaired = tree.WithChanges([new(issue.Span, "\\n")]);
            Check(repaired.ToFullString() == head + prefix + "\\n" + tail &&
                DataCompiler.BindGive(repaired).Diagnostics.IsEmpty, "repair or alias failed");
        }

        foreach (string symbol in new[] { "a", "💡", "\ud800" })
        {
            const string margin = "string main(){return \"\"\"\r\n \tgood\r ";
            var raw = Parse(margin + symbol + "\n \t\"\"\";}");
            var issue = raw.Diagnostics.Single();
            Check(issue.Code == "GV2027" && issue.Span == new TextSpan(margin.Length, symbol.Length) &&
                raw.SourceText.GetLinePosition(issue.Span.End) == (2, 1 + symbol.Length), "split margin scalar");
        }

        const string broken = "string main(){return $\"💡\\";
        var unfinished = Parse(broken + "\r\nLater();}");
        Check(unfinished.Diagnostics.Any(d => d.Code == "GV2025" &&
            d.Span == new TextSpan(broken.IndexOf('$'), 2)) &&
            unfinished.Tokens.Single(t => t.Text == "Later").LeadingTrivia is
                [{ Kind: TriviaKind.LineBreak, Text: "\r\n" }], "unfinished escape ate the next line");

        // Ordinary quoted tokens are still validated by the binder, including
        // unused helpers. Both spellings of the text type keep the same span.
        foreach (string type in new[] { "text", "string" })
        {
            const string literal = "\"💡\\uD800\"";
            string before = type + " Unused(){return ";
            var tree = Parse(before + literal + ";}\r\nint main(){return 0;}");
            Check(tree.Diagnostics.IsEmpty && DataCompiler.BindGive(tree).Diagnostics.Any(d =>
                d.Code == "GV2020" && d.Span == new TextSpan(before.Length + 3, 6)), "ordinary escape");
            Check(DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion).Diagnostics.Any(d =>
                d.Code == "GV2020" && d.Span == new TextSpan(before.Length, literal.Length)), "legacy literal");
        }
        const string valid = "string main(){return $\"💡\\n\";}";
        Check(Lexer.Lex(valid).Diagnostics is [{ Code: "MS1001" }] &&
            DataCompiler.BindGive(Parse(valid), GiveTextMode.LegacyExpansion).Diagnostics.Any(d => d.Code == "GV2028"),
            "template leaked into old profiles");
        Console.WriteLine("PASS Give literal spans, mixed line endings, dormant errors, alias repair and old profiles");
    }
}
