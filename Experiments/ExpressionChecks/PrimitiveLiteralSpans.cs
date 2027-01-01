// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class PrimitiveLiteralSpans
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Primitive literal: " + message);
    }

    public static void Run()
    {
        const string head = "char main(){return ";
        const string next = "}char Later(){return ';';}";
        foreach (string value in new[] { "💡", ";", "\\'", "\\\\", "\\u0041", "\\U0001F4A1" })
        foreach (string gap in new[] { "", " \t", "\r\n" })
        {
            string partial = head + "'" + value;
            string tail = ";" + gap + next;
            var tree = SyntaxTree.ParseGiveText(new(partial + tail));
            var span = TextSpan.FromBounds(head.Length, partial.Length);
            Check(tree.Diagnostics is [{ Code: "GV2070" } issue] && issue.Span == span &&
                tree.ToFullString() == partial + tail && tree.MissingTokens.IsEmpty &&
                tree.Root.Functions is [{ Name.Text: "main" }, { Name.Text: "Later" }], "lost declaration");
            Check(tree.Tokens.Any(t => t.Kind == TokenKind.Character && t.Span == span) &&
                tree.Tokens.Any(t => t.Kind == TokenKind.Semicolon && t.Span == new TextSpan(partial.Length, 1)),
                "lost statement boundary");
            var repaired = tree.WithChanges([new(new(partial.Length, 0), "'")]);
            Check(repaired.ToFullString() == partial + "'" + tail &&
                DataCompiler.BindGive(repaired).Diagnostics.IsEmpty, "failed quote repair");
        }

        foreach (string invalid in new[] { "'", "'\\", "'\\u", "'\\U0001", "'\\uD800'", "'\\;'", "';}'" })
        {
            var tree = SyntaxTree.ParseGiveText(new(head + invalid + ";" + next));
            Check(tree.Diagnostics is [{ Code: "GV2070" } issue] &&
                issue.Span == new TextSpan(head.Length, invalid.Length) &&
                tree.Root.Functions.Length == 2, $"bad character range for {invalid}");
        }

        var eof = SyntaxTree.ParseGiveText(new(head + "'💡;"));
        Check(eof.Diagnostics.Any(d => d.Code == "GV2070" && d.Span == new TextSpan(head.Length, 3)) &&
            eof.Tokens[^2].Kind == TokenKind.Semicolon, "lost semicolon at EOF");

        const string start = "int main(){return ";
        foreach (string number in new[] { "0x", "0b2", "0b102", "1__2", "1ULl" })
        {
            var tree = SyntaxTree.ParseGiveText(new(start + number + ";" + next));
            Check(tree.Diagnostics.IsEmpty && tree.Root.Functions.Length == 2 &&
                DataCompiler.BindGive(tree).Diagnostics is [{ Code: "MS5116" } issue] &&
                issue.Span == new TextSpan(start.Length, number.Length), "changed numeric rejection");
        }
        var adjacent = SyntaxTree.ParseGiveText(new(start + "0x💡;" + next));
        Check(adjacent.Diagnostics.Any(d => d.Code == "MS1001" && d.Span == new TextSpan(start.Length + 2, 2)),
            "split supplementary scalar");
        Check(Lexer.Lex("'💡;").Diagnostics is [{ Code: "MS1001" }, { Code: "MS1001", Span.Length: 2 }],
            "changed legacy lexing");
        Console.WriteLine("PASS Give character recovery, quote repair, numeric and UTF-16 spans");
    }
}
