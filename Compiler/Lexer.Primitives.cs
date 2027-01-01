// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Globalization;
using System.Text;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Lexer
{
    private sealed partial class Scanner
    {
        // Give-only. Do not alter legacy token tapes, or consume the dot
        // starting a range or a member access after an integer.
        private bool PrimitiveToken()
        {
            int start = position;
            char c = text[start];
            if (c == '~')
            {
                position++;
                Add(Tilde, start);
                return true;
            }
            if (char.IsAsciiDigit(c))
            {
                position++;
                if (c == '0' && position < text.Length && text[position] is 'b' or 'B' or 'x' or 'X')
                {
                    position++;
                    while (position < text.Length && (char.IsAsciiHexDigit(text[position]) || text[position] == '_'))
                        position++;
                }
                else
                    while (position < text.Length && (char.IsAsciiDigit(text[position]) || text[position] == '_'))
                        position++;
                int suffix = position;
                while (position < text.Length && text[position] is 'U' or 'u' or 'L' or 'l') position++;
                if (position < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[position]))
                    position = suffix;
                Add(Number, start);
                return true;
            }
            if (c != '\'') return false;
            position++;
            while (position < text.Length && text[position] is not ('\r' or '\n'))
            {
                // Keep a likely statement terminator outside a broken literal.
                // Preserve ';' and keep the closed, invalid ';}' in one token.
                if (text[position] == ';')
                {
                    int next = position + 1;
                    while (next < text.Length && IsWhitespace(text[next])) next++;
                    if (next == text.Length || text[next] is '\r' or '\n' ||
                        text[next] == '}' && (next + 1 == text.Length || text[next + 1] != '\'')) break;
                }
                char ch = text[position++];
                if (ch == '\'') break;
                if (ch == '\\' && position < text.Length && text[position] is not ('\r' or '\n' or ';')) position++;
            }
            Add(Character, start);
            if (!TryCharacter(tokens[^1].Text, out _))
                diagnostics.Add(new("GV2070", "Expected exactly one Unicode scalar in single quotes. Use '\\u0041' or '\\U0001F3B8' for a scalar escape.",
                    TextSpan.FromBounds(start, position)));
            return true;
        }
    }

    /// <summary>Decode one complete Give character including its quote delimiters.</summary>
    public static bool TryCharacter(ReadOnlySpan<char> text, out Rune value)
    {
        value = default;
        if (text is not ['\'', _, .., '\'']) return false;
        var s = text[1..^1];
        if (s[0] != '\\')
            return Rune.DecodeFromUtf16(s, out value, out int consumed) == OperationStatus.Done &&
                consumed == s.Length && s[0] is not ('\r' or '\n' or '\'');
        if (s.Length == 2)
        {
            int n = s[1] switch
            {
                '\'' or '"' or '\\' => s[1],
                '0' => 0, 'a' => '\a', 'b' => '\b', 'f' => '\f',
                'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v',
                _ => -1
            };
            return Rune.TryCreate(n, out value);
        }
        return (s.Length == 6 && s[1] == 'u' || s.Length == 10 && s[1] == 'U') &&
            int.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int scalar) &&
            Rune.TryCreate(scalar, out value);
    }
}
