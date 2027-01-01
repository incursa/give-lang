// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Monad.Compiler;
using static Monad.Compiler.TokenKind;

namespace Monad;

/// <summary>Predict lexical boundaries from a separate grammar, without SyntaxFacts or parser recovery.</summary>
public static class LexerAdversaryTests
{
    // Comments win over division. A block ends at the first non-overlapping closer or EOF.
    // The final alternatives consume one scalar, preserving isolated UTF-16 units verbatim.
    private static readonly Regex Grammar = new(
        @"//[^\r\n]*|/\*.*?(?:\*/|\z)|\r\n|[\r\n]|[ \t\v\f]+|" +
        @"""(?:\\[^\r\n]|[^""\\\r\n])*(?:""|\\?(?=\r|\n|\z))|" +
        @"<<|>>>|>>|<=|>=|==|!=|&&|\|\||[A-Za-z_][A-Za-z_0-9]*|[0-9]+|[\uD800-\uDBFF][\uDC00-\uDFFF]|.",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public static void Test()
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        int cases = 0, units = 0, tokens = 0, trivia = 0, diagnostics = 0;
        foreach (string source in Inputs(stress))
        {
            cases++;
            var result = Lexer.Lex(source);
            Check(source, result, cases);
            units += source.Length;
            tokens += result.Tokens.Length;
            diagnostics += result.Diagnostics.Length;
            foreach (var token in result.Tokens) trivia += token.LeadingTrivia.Length;
        }
        Console.WriteLine($"PASS lexer oracle: {cases} inputs, {units} UTF-16 units, " +
            $"{tokens} tokens including EOF, {trivia} trivia, {diagnostics} diagnostics");
    }

    private static IEnumerable<string> Inputs(bool stress)
    {
        // Every prefix also probes EOF in the middle of a comment, scalar, CRLF or keyword.
        const string edits = "fn/**//*/**/let\r\n\ud800\ud800\udc00\udfff//\0\u2028\r/*/*/return/**";
        for (int i = 0; i <= edits.Length; i++) yield return edits[..i];

        foreach (string word in new[] { "fn", "let", "call", "serial", "par", "if", "else", "return" })
            for (int c = 0; c < 128; c++)
                yield return word + (char)c + word;

        // All ASCII pairs in context, including comment openers and adjacent operators.
        for (int a = 0; a < 128; a++)
            for (int b = 0; b < 128; b++)
                yield return $"9{(char)a}{(char)b}if";

        // Batch probes, separating each code unit from its neighbors with ASCII.
        var buffer = new StringBuilder();
        for (int high = 0; high < 256; high++)
        {
            buffer.Clear();
            for (int low = 0; low < 256; low++)
                buffer.Append("let").Append((char)(high * 256 + low)).Append("0 ");
            yield return buffer.ToString();
        }

        // Exercise repeated pairs as a single stream, including both scalar extrema.
        // Stress mode covers all 1,048,576 combinations of high and low surrogates.
        for (int high = 0xd800; high <= 0xdbff; high += stress ? 1 : 1023)
        {
            buffer.Clear();
            for (int low = 0xdc00; low <= 0xdfff; low++) buffer.Append((char)high).Append((char)low);
            yield return buffer.ToString();
        }

        // Exhaust overlapping delimiters, line endings and all truncations.
        const string alphabet = "/*\r\n";
        for (int length = 1; length <= (stress ? 9 : 7); length++)
        {
            var chars = new char[length];
            for (int code = 0; code < (1 << (2 * length)); code++)
            {
                for (int i = 0; i < length; i++) chars[i] = alphabet[(code >> (2 * i)) & 3];
                yield return new string(chars);
            }
        }

        string[] fragments = [
            "fn", "let", "call", "serial", "par", "if", "else", "return", "read", "opaque", "int", "_",
            "0", "09", "2147483648", "(){},;.", "=-<+*/%", ">>>", ">>", "<<", "&|^", "//", "/*", "*/", "/**/", "/*/", "**", "/",
            "\r\n", "\n", "\r", " \t\v\f", "\0", "\u0085", "\u2028", "\u2029", "\ufeff", "\u0301", "٣",
            "\ud800", "\udbff", "\udc00", "\udfff", "\U00010000", "\U0010ffff", "\ufffd"
        ];
        var random = new Random(2201);
        for (int i = 0; i < (stress ? 8192 : 512); i++)
        {
            buffer.Clear();
            int count = random.Next(1, 129);
            for (int j = 0; j < count; j++) buffer.Append(fragments[random.Next(fragments.Length)]);
            yield return buffer.ToString();
        }
    }

    private static void Check(string source, LexResult result, int number)
    {
        int index = 0, leading = 0, error = 0, fullStart = 0, offset = 0;
        if (result.Tokens.IsDefaultOrEmpty || result.Diagnostics.IsDefault) throw Failure("missing arrays");
        foreach (var match in Grammar.EnumerateMatches(source))
        {
            if (match.Index != offset || match.Length == 0) throw Failure("oracle coverage");
            var text = source.AsSpan(offset, match.Length);
            var span = new TextSpan(offset, text.Length);
            if (Trivia(text) is { } expected)
            {
                var owner = Current();
                if (leading >= owner.LeadingTrivia.Length) throw Failure($"expected {expected}");
                var item = owner.LeadingTrivia[leading++];
                if (item.Kind != expected || item.Span != span || !text.SequenceEqual(item.Text))
                    throw Failure($"expected {expected} {span}, got {item.Kind} {item.Span}");
                if (expected == TriviaKind.BlockComment && !text[2..].EndsWith("*/", StringComparison.Ordinal))
                    Diagnostic("MS1002", "Unterminated block comment. Expected '*/'.", new(offset, 2));
            }
            else
            {
                var kind = Classify(text);
                if (kind == QuotedText)
                {
                    int slash = text.Length - 2;
                    while (slash >= 0 && text[slash] == '\\') slash--;
                    if (text.Length < 2 || text[^1] != '"' || (text.Length - 2 - slash) % 2 != 0)
                        Diagnostic("MS1003", "Unterminated text literal. Expected a closing double quote.", new(offset, 1));
                }
                if (kind == Bad)
                {
                    int value = Rune.DecodeFromUtf16(text, out var rune, out _) == OperationStatus.Done
                        ? rune.Value : text[0];
                    Diagnostic("MS1001", $"Unexpected character U+{value:X4}.", span);
                }
                Token(kind, span);
            }
            offset += match.Length;
        }
        if (offset != source.Length) throw Failure("oracle left a suffix");
        Token(EndOfFile, new(offset, 0));
        if (index != result.Tokens.Length || error != result.Diagnostics.Length)
            throw Failure("extra tokens or diagnostics");

        SyntaxToken Current()
        {
            if (index >= result.Tokens.Length || result.Tokens[index].LeadingTrivia.IsDefault)
                throw Failure("missing token or trivia array");
            return result.Tokens[index];
        }

        void Token(TokenKind kind, TextSpan span)
        {
            var actual = Current();
            if (actual.Kind != kind || actual.IsMissing || actual.Span != span ||
                actual.LeadingTrivia.Length != leading || actual.FullSpan != new TextSpan(fullStart, span.End - fullStart) ||
                !source.AsSpan(span.Start, span.Length).SequenceEqual(actual.Text))
                throw Failure($"expected {kind} {span} with {leading} trivia, got {actual.Kind} {actual.Span}");
            fullStart = span.End;
            leading = 0;
            index++;
        }

        void Diagnostic(string code, string message, TextSpan span)
        {
            if (error >= result.Diagnostics.Length) throw Failure($"missing {code}");
            var actual = result.Diagnostics[error++];
            if (actual.Code != code || actual.Message != message || actual.Span != span)
                throw Failure($"expected {code} {message} {span}, got {actual}");
        }

        InvalidOperationException Failure(string reason)
        {
            int start = Math.Max(0, offset - 16);
            string units = string.Concat(source.Skip(start).Take(40).Select(c => $"\\u{(int)c:X4}"));
            return new($"Lexer oracle case {number} at {offset}: {reason}. UTF-16 from {start}: {units}");
        }
    }

    private static TriviaKind? Trivia(ReadOnlySpan<char> text) => text switch
    {
        ['/', '/', ..] => TriviaKind.LineComment,
        ['/', '*', ..] => TriviaKind.BlockComment,
        ['\r' or '\n', ..] => TriviaKind.LineBreak,
        [' ' or '\t' or '\v' or '\f', ..] => TriviaKind.Whitespace,
        _ => null
    };

    private static TokenKind Classify(ReadOnlySpan<char> text) => text switch
    {
        "fn" => Fn, "let" => Let, "call" => Call, "serial" => Serial,
        "par" => Par, "if" => If, "else" => Else, "return" => Return,
        "(" => OpenParen, ")" => CloseParen, "{" => OpenBrace, "}" => CloseBrace,
        "," => Comma, ";" => Semicolon, "." => Dot, "=" => Equal,
        "-" => Minus, "<" => Less, "+" => Plus, "*" => Star, "/" => Slash, "%" => Percent,
        "&" => Ampersand, "|" => Pipe, "^" => Caret,
        ">" => Greater, "!" => Not, "<=" => LessEqual, ">=" => GreaterEqual, "==" => EqualEqual, "!=" => NotEqual, "&&" => AndAlso, "||" => OrElse,
        "<<" => ShiftLeft, ">>" => ShiftRight, ">>>" => UnsignedShiftRight,
        ['"', ..] => QuotedText,
        [>= '0' and <= '9', ..] => Number,
        [>= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_', ..] => Identifier,
        _ => Bad
    };
}
