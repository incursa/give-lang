// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using Monad.Compiler;
using static Monad.Compiler.TokenKind;
using static Monad.Compiler.TriviaKind;

namespace Monad;

/// <summary>Exercise the same UTF-16 input in code, comments and diagnostic excerpts.</summary>
public static class LexerBoundaryTests
{
    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        int unicode = Unicode(stress);
        int breaks = LineEndings(stress ? 13 : 9);
        int edits = EditSeams();
        int escapes = EscapedDiagnostics();
        Console.WriteLine($"PASS lexer boundaries unicode={unicode} lineSequences={breaks} edits={edits} escapes={escapes}");
    }

    private static int Unicode(bool stress)
    {
        // Every non-ASCII code unit, including isolated surrogate halves. Striding
        // by 1025 covers all high and low halves paired once, including both ends.
        int count = 0;
        for (int value = 128; value <= 0x10ffff; value += value < 0x10000 || stress ? 1 : 1025)
        {
            string symbol = value < 0x10000 ? ((char)value).ToString() : char.ConvertFromUtf32(value);
            string text = "if" + symbol + "fn//" + symbol + "\r\n/*" + symbol + "*/";
            var result = Lexer.Lex(text);
            var span = new TextSpan(2, symbol.Length);
            if (result.Tokens is not [{ Kind: If, Text: "if", Span: { Start: 0, Length: 2 } },
                { Kind: Bad } bad, { Kind: Fn, Text: "fn" } fn, { Kind: EndOfFile, Text: "" } eof] ||
                fn.Span != new TextSpan(span.End, 2) || eof.Span != new TextSpan(text.Length, 0) ||
                bad.Span != span || bad.Text != symbol || result.Diagnostics is not [{ Code: "MS1001" } error] ||
                error.Span != span || !error.Message.Contains($"U+{value:X4}", StringComparison.Ordinal) ||
                eof.LeadingTrivia is not [{ Kind: LineComment } line, { Kind: LineBreak, Text: "\r\n" } crlf,
                    { Kind: BlockComment } block] || line.Text != "//" + symbol || block.Text != "/*" + symbol + "*/" ||
                line.Span != new TextSpan(fn.Span.End, line.Text.Length) || crlf.Span != new TextSpan(line.Span.End, 2) ||
                block.Span != new TextSpan(crlf.Span.End, block.Text.Length))
                throw new InvalidOperationException($"Lexer boundary at U+{value:X4}");
            count++;
        }
        return count;
    }

    private static int LineEndings(int maxLength)
    {
        const string comment = "//\0\u0085\u2028\u2029\ud800";
        const string spaces = " \t\v\f";
        const string invalid = "\ud800\ud800\udfff\udfff";
        int count = 0;
        // The highest bit is a sentinel. Lower bits enumerate every nonempty
        // CR/LF sequence, so CRLF and adjacent empty lines arise naturally.
        for (int bits = 2; bits < (2 << maxLength); bits++)
        {
            string endings = Convert.ToString(bits, 2)[1..].Replace('0', '\r').Replace('1', '\n');
            string block = "/*" + endings + "*/";
            string prefix = "let" + block + comment + endings + spaces;
            string text = prefix + invalid + "return" + endings + "/*/";
            var tree = SyntaxTree.ParseText(text, "breaks.msf");
            int start = prefix.Length;
            if (tree.Tokens is not [{ Kind: Let }, { Kind: Bad } a, { Kind: Bad } b, { Kind: Bad } c,
                { Kind: Return }, { Kind: EndOfFile } eof] || a.Span != new TextSpan(start, 1) ||
                b.Span != new TextSpan(start + 1, 2) || c.Span != new TextSpan(start + 3, 1) ||
                tree.ToFullString() != text)
                throw new InvalidOperationException($"Lexer tape for CR/LF mask {bits}");

            // Parsing these fragments also produces syntax errors. Keep lexical locations distinct.
            var errors = tree.Diagnostics.Where(d => d.Code.StartsWith("MS1", StringComparison.Ordinal)).ToArray();
            if (errors is not [{ Code: "MS1001" }, { Code: "MS1001" }, { Code: "MS1001" }, { Code: "MS1002" }] ||
                errors[0].Span != a.Span || errors[1].Span != b.Span || errors[2].Span != c.Span ||
                errors[3].Span != new TextSpan(text.Length - 3, 2))
                throw new InvalidOperationException($"Lexical diagnostics for CR/LF mask {bits}");

            var breaks = Regex.Matches(endings, "\r\n|[\r\n]");
            var first = a.LeadingTrivia;
            var last = eof.LeadingTrivia;
            if (first.Length != breaks.Count + 3 || last.Length != breaks.Count + 1 ||
                first[0] != new SyntaxTrivia(BlockComment, block, new(3, block.Length)) ||
                first[1] != new SyntaxTrivia(LineComment, comment, new(3 + block.Length, comment.Length)) ||
                first[^1] != new SyntaxTrivia(Whitespace, spaces, new(start - spaces.Length, spaces.Length)) ||
                last[^1] != new SyntaxTrivia(BlockComment, "/*/", new(text.Length - 3, 3)))
                throw new InvalidOperationException($"Comment or whitespace ownership for CR/LF mask {bits}");
            for (int i = 0; i < breaks.Count; i++)
            {
                var m = breaks[i];
                var before = new TextSpan(3 + block.Length + comment.Length + m.Index, m.Length);
                var after = new TextSpan(text.Length - 3 - endings.Length + m.Index, m.Length);
                if (first[i + 2] != new SyntaxTrivia(LineBreak, m.Value, before) ||
                    last[i] != new SyntaxTrivia(LineBreak, m.Value, after))
                    throw new InvalidOperationException($"Line break {i} for CR/LF mask {bits}");
            }
            CheckCoordinates(tree, bits);
            CheckDisplay(tree.SourceText, errors, breaks.Count);
            count++;
        }
        return count;
    }

    private static void CheckDisplay(SourceText source, Diagnostic[] errors, int breaks)
    {
        // Header columns count UTF-16 units. The excerpt expands tabs and
        // controls, substitutes isolated halves and marks a pair as one scalar.
        const string excerpt = "    \\u000B\\u000C\ufffd\U000103ff\ufffdreturn";
        for (int i = 0; i < errors.Length; i++)
        {
            var error = errors[i];
            int column = i switch { 0 => 5, 1 => 6, 2 => 8, _ => 1 };
            int line = (i == 3 ? 3 : 2) * breaks + 1;
            string display = i == 3 ? "/*/\n^~" : excerpt + "\n" + new string(' ', 16 + i) + "^";
            string expected = FormattableString.Invariant(
                $"breaks.msf({line},{column}): error {error.Code}: {error.Message}\n{display}");
            if (source.Format(error) != expected)
                throw new InvalidOperationException($"Diagnostic display at {error.Span}");
        }
    }

    // A single bad token can occupy one or two source units and six or ten
    // display cells. Test actual lexer diagnostics, including a supplementary tag.
    private static int EscapedDiagnostics()
    {
        (string Symbol, string Visible)[] cases =
        [
            ("\0", "\\u0000"), ("\u001b", "\\u001B"), ("\u007f", "\\u007F"), ("\u0085", "\\u0085"),
            ("\u2028", "\\u2028"), ("\u2029", "\\u2029"), ("\u202e", "\\u202E"), ("\ufeff", "\\uFEFF"),
            ("\U000e0001", "\\U000E0001")
        ];
        foreach (var (symbol, visible) in cases)
        {
            var source = new SourceText("x" + symbol + "y");
            var result = Lexer.Lex(source.Text);
            if (result.Diagnostics is not [{ Code: "MS1001" } error] || error.Span != new TextSpan(1, symbol.Length) ||
                !source.Format(error).EndsWith("\nx" + visible + "y\n ^" + new string('~', visible.Length - 1),
                    StringComparison.Ordinal))
                throw new InvalidOperationException($"Diagnostic escape {visible}");
        }
        return cases.Length;
    }

    private static void CheckCoordinates(SyntaxTree tree, int bits)
    {
        var source = tree.SourceText;
        int line = 0, column = 0, token = 0;
        for (int i = 0; i <= source.Text.Length; i++)
        {
            if (i > 0 && (source.Text[i - 1] == '\n' ||
                (source.Text[i - 1] == '\r' && (i == source.Text.Length || source.Text[i] != '\n'))))
            {
                line++;
                column = 0;
            }
            if (tree.Tokens[token].Span.End == i && i < source.Text.Length) token++;
            if (source.GetLinePosition(i) != (line, column) || source.GetOffset(line, column) != i ||
                !ReferenceEquals(tree.FindToken(i), tree.Tokens[token]))
                throw new InvalidOperationException($"Coordinate {i} for CR/LF mask {bits}");
            column++;
        }
    }

    // Remove a separating X at each seam and restore it in the edited coordinates.
    // Verify the changed interpretation as well as lossless storage of both versions.
    private static int EditSeams()
    {
        int count = 0;
        void Join(string text, Func<SyntaxTree, bool> matches)
        {
            int i = text.IndexOf('X');
            var original = SyntaxTree.ParseText(text);
            var joined = original.WithChanges([new(new(i, 1), "")]);
            var restored = joined.WithChanges([new(new(i, 0), "X")]);
            if (!matches(joined) || joined.ToFullString() != text.Remove(i, 1) || restored.ToFullString() != text ||
                !restored.Diagnostics.SequenceEqual(original.Diagnostics) || original.ToFullString() != text)
                throw new InvalidOperationException($"Lexer seam {count / 2 + 1} at offset {i}");
            count += 2;
        }

        Join("fXn", t => t.Tokens is [{ Kind: Fn }, { Kind: EndOfFile }]);
        Join("01X2", t => t.Tokens is [{ Kind: Number, Text: "012" }, { Kind: EndOfFile }]);
        Join("\ud800X\udfff", t => t.Tokens is [{ Kind: Bad, Span.Length: 2 }, { Kind: EndOfFile }]);
        Join("\rX\n", t => t.Tokens is [{ LeadingTrivia: [{ Kind: LineBreak, Text: "\r\n" }] }]);
        Join("/X/hidden\nreturn", t => t.Tokens is [{ Kind: Return, LeadingTrivia: [{ Kind: LineComment }, _] }, _]);
        Join("/X*hidden*/fn", t => t.Tokens is [{ Kind: Fn, LeadingTrivia: [{ Kind: BlockComment }] }, _]);
        Join("/*hidden*X/fn", t => t.Tokens is [{ Kind: Fn, LeadingTrivia: [{ Kind: BlockComment }] }, _]);
        Join("/X*/", t => t.Tokens is [{ Kind: EndOfFile, LeadingTrivia: [{ Kind: BlockComment, Text: "/*/" }] }]);
        return count;
    }
}
