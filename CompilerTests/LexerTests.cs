// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class LexerTests
{
    public static void Test()
    {
        Check("");
        Check("fn let call serial par if else return", Fn, Let, Call, Serial, Par, If, Else, Return);
        Check("(){},;.=-", OpenParen, CloseParen, OpenBrace, CloseBrace, Comma, Semicolon, Dot, Equal, Minus);
        Check("add check fail read write opaque", Identifier, Identifier, Identifier, Identifier, Identifier, Identifier);
        Check("Fn FN _ _x0 x_9 fn2 let_ callback serial0 parallel iffy else1 returnValue",
            Enumerable.Repeat(Identifier, 13).ToArray());

        var numbers = Check("-2147483648 000123abc9.42_0", Minus, Number, Number, Identifier, Dot, Number, Identifier);
        Require(numbers[2].Text == "000123" && numbers[3].Text == "abc9" && numbers[5].Text == "42",
            "Decimal boundaries or leading zeros changed");
        CheckTrivia();
        CheckRecovery();
        CheckLongInputs();
        CheckMixedInputs();
    }

    private static void CheckTrivia()
    {
        var tokens = Check(" \t\v\ffn/**//** **/x// hi\r\n\r\n\n\r//end", Fn, Identifier);
        Require(tokens[0].LeadingTrivia is [{ Kind: TriviaKind.Whitespace, Text: " \t\v\f" }],
            "Whitespace run split or lost");
        Require(tokens[1].LeadingTrivia is [
            { Kind: TriviaKind.BlockComment, Text: "/**/" },
            { Kind: TriviaKind.BlockComment, Text: "/** **/" }], "Adjacent comments merged");
        Require(tokens[^1].LeadingTrivia is [
            { Kind: TriviaKind.LineComment, Text: "// hi" },
            { Kind: TriviaKind.LineBreak, Text: "\r\n" },
            { Kind: TriviaKind.LineBreak, Text: "\r\n" },
            { Kind: TriviaKind.LineBreak, Text: "\n" },
            { Kind: TriviaKind.LineBreak, Text: "\r" },
            { Kind: TriviaKind.LineComment, Text: "//end" }], "Trailing trivia or line boundaries changed");

        var only = Check("// /*\u2028\0\ud800\r/*\n // /* \udc00 */");
        Require(only[0].LeadingTrivia is [
            { Kind: TriviaKind.LineComment }, { Kind: TriviaKind.LineBreak }, { Kind: TriviaKind.BlockComment }],
            "Trivia-only input split incorrectly");
        Check("a/* outer /* inner */b", Identifier, Identifier);
    }

    private static void CheckRecovery()
    {
        foreach (var comment in new[] { "/*", "/*/", "/**", "/*\r\nx\ud800*" })
        {
            var result = Scan("x " + comment);
            Require(result.Diagnostics is [{ Code: "MS1002", Span: { Start: 2, Length: 2 } }] &&
                result.Tokens is [{ Kind: Identifier }, { LeadingTrivia: [
                    { Kind: TriviaKind.Whitespace }, { Kind: TriviaKind.BlockComment }] }],
                "Unterminated block must reach EOF and diagnose only its opener");
        }

        var mixed = Scan("fn f() {\U0001F600\ud800 /*");
        Require(mixed.Diagnostics is [
            { Code: "MS1001", Span: { Start: 8, Length: 2 }, Message: "Unexpected character U+1F600." },
            { Code: "MS1001", Span: { Start: 10, Length: 1 }, Message: "Unexpected character U+D800." },
            { Code: "MS1002", Span: { Start: 12, Length: 2 } }] &&
            mixed.Tokens[^1].Span == new TextSpan(14, 0), "Unexpected UTF-16 diagnostic sequence");

        const string invalid = "\0\u001a\ufeff\u00a0\u0085\u2028\u2029é٣@\udc00?\ud800#~";
        var resultWithSuffix = Scan(invalid + "return");
        Require(resultWithSuffix.Diagnostics.Length == invalid.Length &&
            resultWithSuffix.Tokens[^2].Kind == Return, "Invalid input swallowed the next token");
        for (int i = 0; i < invalid.Length; i++)
            Require(resultWithSuffix.Diagnostics[i].Span == new TextSpan(i, 1), "Incorrect invalid character span");
        Require(Scan("/").Tokens[0].Kind == Slash && Scan("\ud800").Tokens[0].Kind == Bad,
            "Final invalid code unit lost");
    }

    private static void CheckLongInputs()
    {
        const int size = 250_000;
        string stars = new('*', size);
        var tokens = Check(new string('_', size) + "/*" + stars + "/" + new string('9', size) + "//" + stars,
            Identifier, Number);
        Require(tokens[0].Span.Length == size && tokens[1].Span.Length == size &&
            tokens[^1].LeadingTrivia[0].Span.Length == size + 2, "Long token or comment truncated");
        Require(Scan("/*" + stars).Diagnostics is [{ Code: "MS1002" }], "Long unclosed comment accepted");
        var dense = Scan(new string('-', 32_768) + new string('\n', 32_768));
        Require(dense.Tokens.Length == 32_769 && dense.Tokens[^1].LeadingTrivia.Length == 32_768 &&
            dense.Diagnostics.IsEmpty, "Dense token or trivia run truncated");
    }

    private static void CheckMixedInputs()
    {
        const string alphabet = "fnA_9();=.-/*\r\n \t\v\f\0@\u2028\ud800\udfff";
        var random = new Random(741);
        for (int i = 0; i < 256; i++)
        {
            var buffer = new char[i];
            for (int j = 0; j < i; j++) buffer[j] = alphabet[random.Next(alphabet.Length)];
            string source = new(buffer);
            var first = Scan(source);
            var second = Scan(source);
            Require(first.Diagnostics.SequenceEqual(second.Diagnostics), "Nondeterministic diagnostics");
        }
    }

    private static IReadOnlyList<SyntaxToken> Check(string source, params TokenKind[] kinds)
    {
        var result = Scan(source);
        Require(result.Diagnostics.IsEmpty && result.Tokens.Select(t => t.Kind).SequenceEqual(kinds.Append(EndOfFile)),
            $"Unexpected token sequence for input starting with '{source[..Math.Min(40, source.Length)]}'");
        return result.Tokens;
    }

    // Matching each slice at the running offset proves round-trip equality and detects gaps and overlaps.
    private static LexResult Scan(string source)
    {
        var result = Lexer.Lex(source);
        Require(!result.Tokens.IsDefaultOrEmpty && !result.Diagnostics.IsDefault, "Incomplete result");
        int offset = 0, error = 0;
        foreach (var token in result.Tokens)
        {
            int fullStart = offset;
            Require(!token.IsMissing && !token.LeadingTrivia.IsDefault, "Missing token or default trivia");
            foreach (var trivia in token.LeadingTrivia)
            {
                Require(trivia.Span.Length > 0, "Empty trivia");
                Match(trivia.Text, trivia.Span);
            }
            Require((token.Kind == EndOfFile) == (token.Span.Length == 0), "Unexpected zero-width token");
            Match(token.Text, token.Span);
            Require(token.FullSpan == TextSpan.FromBounds(fullStart, offset), "Incorrect full span");
            if (token.Kind == Bad)
            {
                Require(error < result.Diagnostics.Length && result.Diagnostics[error].Code == "MS1001" &&
                    result.Diagnostics[error].Span == token.Span, "Bad token missing its diagnostic");
                error++;
            }
        }
        Require(result.Tokens[^1].Kind == EndOfFile && result.Tokens.Count(t => t.Kind == EndOfFile) == 1 &&
            offset == source.Length, "Expected a single final EOF");
        if (error < result.Diagnostics.Length)
            Require(error + 1 == result.Diagnostics.Length && result.Diagnostics[error].Code == "MS1002" &&
                result.Tokens[^1].LeadingTrivia is [.., { Kind: TriviaKind.BlockComment } comment] &&
                result.Diagnostics[error].Span == new TextSpan(comment.Span.Start, 2), "Unexpected extra diagnostic");
        return result;

        void Match(string text, TextSpan span)
        {
            Require(span.Start == offset && span.End <= source.Length &&
                source.AsSpan(offset, span.Length).SequenceEqual(text), "Text or span mismatch");
            offset = span.End;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
