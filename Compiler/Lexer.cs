// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Scans .msf text without normalizing line endings or UTF-16 code units.</summary>
public static partial class Lexer
{
    public static LexResult Lex(string text) => new Scanner(text).Read(give: false);
    internal static LexResult LexGive(string text) => new Scanner(text).Read(give: true);

    private sealed partial class Scanner(string text)
    {
        private readonly ImmutableArray<SyntaxToken>.Builder tokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        private readonly ImmutableArray<Diagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        private readonly ImmutableArray<SyntaxTrivia>.Builder trivia = ImmutableArray.CreateBuilder<SyntaxTrivia>();
        private int position;

        internal LexResult Read(bool give)
        {
            ArgumentNullException.ThrowIfNull(text);
            while (position < text.Length)
            {
                if (Trivia() || give && (PrimitiveToken() || IndexPunctuation() || AtTemplate() && Template().Run())) continue;
                Ordinary(give);
            }
            Add(TokenKind.EndOfFile, position);
            return new(tokens.DrainToImmutable(), diagnostics.DrainToImmutable());
        }

        private bool Trivia()
        {
            int start = position;
            if (ScanTrivia(text, ref position, diagnostics) is { } triviaKind)
            {
                // Reuse common exact spellings without interning user text or normalizing line endings.
                string value = text.AsSpan(start, position - start) switch
                {
                    " " => " ",
                    "\t" => "\t",
                    "\n" => "\n",
                    "\r" => "\r",
                    "\r\n" => "\r\n",
                    _ => text[start..position]
                };
                trivia.Add(new(triviaKind, value, TextSpan.FromBounds(start, position)));
                return true;
            }
            return false;
        }

        private void Ordinary(bool give)
        {
            int start = position;
            Add(ScanToken(text, ref position, diagnostics, give), start);
        }

        private void Add(TokenKind kind, int start)
        {
            string spelling = SyntaxFacts.GetText(kind) ?? text[start..position];
            tokens.Add(new(kind, spelling, TextSpan.FromBounds(start, position), trivia.ToImmutable()));
            trivia.Clear();
        }
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\v' or '\f';

    private static TriviaKind? ScanTrivia(string text, ref int position, ImmutableArray<Diagnostic>.Builder diagnostics)
    {
        if (position == text.Length) return null;
        if (IsWhitespace(text[position]))
        {
            do { position++; } while (position < text.Length && IsWhitespace(text[position]));
            return TriviaKind.Whitespace;
        }

        switch (text[position])
        {
            case '\r' or '\n':
                position += text.AsSpan(position).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
                return TriviaKind.LineBreak;
            case '/' when position + 1 < text.Length && text[position + 1] == '/':
                position += 2;
                int length = text.AsSpan(position).IndexOfAny('\r', '\n');
                position = length < 0 ? text.Length : position + length;
                return TriviaKind.LineComment;
            case '/' when position + 1 < text.Length && text[position + 1] == '*':
                // Search after the opener so the star in /*/ cannot double as a closer.
                int close = text.IndexOf("*/", position + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    diagnostics.Add(new("MS1002", "Unterminated block comment. Expected '*/'.", new(position, 2)));
                    position = text.Length;
                }
                else position = close + 2;
                return TriviaKind.BlockComment;
            default:
                return null;
        }
    }

    private static TokenKind ScanToken(string text, ref int position, ImmutableArray<Diagnostic>.Builder diagnostics, bool give)
    {
        int start = position;
        char first = text[position++];
        if (SyntaxFacts.IsIdentifierStartCharacter(first))
        {
            while (position < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[position])) position++;
            return SyntaxFacts.GetKeywordKind(text.AsSpan(start, position - start));
        }
        if (first == '"')
        {
            // Keep the exact spelling for edits. A missing quote cannot swallow
            // the next line. Only the binder decodes escapes into a text value.
            while (position < text.Length && text[position] is not ('\r' or '\n'))
            {
                char c = text[position++];
                if (c == '"') return TokenKind.QuotedText;
                if (c == '\\' && position < text.Length && text[position] is not ('\r' or '\n'))
                    position++;
            }
            if (give) position = UnterminatedTextEnd(text, start, position);
            diagnostics.Add(new("MS1003", "Unterminated text literal. Expected a closing double quote.", new(start, 1)));
            return TokenKind.QuotedText;
        }
        if (char.IsAsciiDigit(first))
        {
            while (position < text.Length && char.IsAsciiDigit(text[position])) position++;
            return TokenKind.Number;
        }

        var kind = SyntaxFacts.ScanPunctuation(text.AsSpan(start));
        if (kind != TokenKind.Bad)
            position = start + SyntaxFacts.GetText(kind)!.Length;
        else
        {
            // Consume one scalar when possible, otherwise preserve the isolated code unit.
            int value = first;
            if (char.IsSurrogatePair(text, start)) value = char.ConvertToUtf32(first, text[position++]);
            diagnostics.Add(new("MS1001", $"Unexpected character U+{value:X4}.", TextSpan.FromBounds(start, position)));
        }
        return kind;
    }
}
