// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;

internal sealed partial class Checks
{
    private static int[] LineStarts(string text)
    {
        var source = new SourceText(text);
        var starts = new List<int>();
        for (int i = 0; i <= text.Length; i++)
        {
            var (line, column) = source.GetLinePosition(i);
            if (column == 0) starts.Add(i);
            Require(line == starts.Count - 1 && column == i - starts[line] &&
                source.GetOffset(line, column) == i, $"Invalid source position at {i}.");
        }
        return [.. starts];
    }

    private static void CheckExtents(Seen[] rows)
    {
        var children = Enumerable.Range(1, rows.Length - 1).ToLookup(i => rows[i].Parent);
        int next = 0;
        void Walk(int index)
        {
            var node = rows[index];
            Require(index == next++, $"Non-contiguous traversal at {index}.");
            if (node.Kind == "Token") return;
            Require(children.Contains(index), $"Empty {node.Kind} at {index}.");
            var first = rows[children[index].First()];
            var last = rows[children[index].Last()];
            Require(node.Start == first.Start && node.FullStart == first.FullStart &&
                node.End == last.End && node.FullEnd == last.FullEnd, $"Unexpected {node.Kind} extent at {index}.");
            foreach (int child in children[index]) Walk(child);
        }
        Walk(0);
        Require(next == rows.Length, "Unreachable occurrence.");
    }

    // The parser attaches every gap to the following token. The constructed
    // document can split the very same gap between two adjacent tokens.
    private static SyntaxTree Parse(Observation preview)
    {
        var parsed = SyntaxTree.ParseGiveText(new SourceText(preview.Text));
        Require(parsed.ToFullString() == preview.Text, "Parser changed the document.");
        int index = 0;
        void Token(int start, string text, bool bad)
        {
            var token = parsed.Tokens[index++];
            Require(token.Span.Start == start && token.Span.End == start + text.Length &&
                token.Text == text && (token.Kind == TokenKind.Bad) == bad, $"Token mismatch at {start}: {token}.");
            Require(parsed.FindToken(start) == token, $"Token lookup mismatch at {start}.");
        }
        foreach (var leaf in preview.Events.Where(e => e.Kind == "Token"))
        {
            if (leaf.Token.Skipped != "") Token(leaf.Start - leaf.Token.Skipped.Length, leaf.Token.Skipped, true);
            if (!leaf.Token.Missing) Token(leaf.Start, leaf.Token.Text, false);
        }
        Require(index == parsed.Tokens.Length, "Unmatched parser tokens.");
        return parsed;
    }

    private static void CheckFrontend(Seed frontend, Test test)
    {
        var preview = test.Preview;
        var parsed = Parse(preview);
        using var lex = JsonDocument.Parse(frontend.Compare("Frontend.Lex", preview.Text));
        var tokens = lex.RootElement.GetProperty("tokens");
        Require(tokens.GetArrayLength() == parsed.Tokens.Length, $"{test.Name} lexer count mismatch.");
        for (int i = 0; i < parsed.Tokens.Length; i++)
        {
            var token = parsed.Tokens[i];
            var row = tokens[i];
            Require(row[1].GetInt32() == token.Span.Start && row[2].GetInt32() == token.Text.Length &&
                row[3].GetString() == token.Text, $"{test.Name} lexer mismatch at token {i}.");
            Require(row[4].GetArrayLength() == token.LeadingTrivia.Length, $"{test.Name} trivia count at token {i}.");
            for (int j = 0; j < token.LeadingTrivia.Length; j++)
            {
                var trivia = token.LeadingTrivia[j];
                var gap = row[4][j];
                Require(gap[1].GetInt32() == trivia.Span.Start && gap[2].GetInt32() == trivia.Text.Length &&
                    gap[3].GetString() == trivia.Text, $"{test.Name} trivia mismatch at token {i}.");
            }
        }
        var diagnostics = lex.RootElement.GetProperty("diagnostics");
        var skipped = preview.Events.Where(e => e.Token.Skipped.Length > 0).ToArray();
        Require(diagnostics.GetArrayLength() == skipped.Length, $"{test.Name} lexical diagnostics.");
        for (int i = 0; i < skipped.Length; i++)
        {
            int width = skipped[i].Token.Skipped.Length;
            Require(diagnostics[i][0].GetString() == "MS1001" && diagnostics[i][1].GetInt32() == skipped[i].Start - width &&
                diagnostics[i][2].GetInt32() == width, $"{test.Name} skipped token mismatch.");
        }
        // For a missing final argument, the parser still forms a call.
        // Check all reductions. Compilation must reject its arity at ')'.
        if (test.Name == "nestedHole" || !preview.Events.Any(e => e.Token.Missing || e.Token.Skipped.Length != 0))
        {
            FrontendComparison.CheckTree(frontend, preview);
            return;
        }
        using var parse = JsonDocument.Parse(frontend.Compare("Frontend.main", preview.Text));
        var error = parse.RootElement;
        Require(error.TryGetProperty("error", out _) && error.GetProperty("start").GetInt32() == test.Offset &&
            error.GetProperty("width").GetInt32() == 1, $"{test.Name} parser diagnostic {error}.");
    }
}
