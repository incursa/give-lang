// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

// The token retains its exact source spelling. Margin is measured in source
// units. An editor can relate the decoded text to the same, possibly moved, token.
internal sealed record StringFragment(string Value, bool Raw, int Margin, bool StartsLine);

public static partial class Lexer
{
    // Called only after binding rejected a plain Give string. A synthesized
    // token can borrow the span of a call instead of a source spelling.
    internal static TextSpan InvalidQuotedSpan(TextLiteralSyntax literal)
    {
        var token = literal.Token;
        if (token.IsMissing || token.Kind != QuotedText || token.Span != literal.Span ||
            token.Text.Length != token.Span.Length || token.Text is not ['"', _, .., '"'])
            return literal.Span;

        var bad = Scanner.InvalidFragmentSpan(token.Text, quoted: true);
        return new(token.Span.Start + bad.Start, bad.Length);
    }

    // Only after the scanner reached a line break or EOF without a closing
    // delimiter. Keep a likely statement terminator and closing brace on the
    // tape. Do not rewind across another possible opener of the same kind
    // and repeatedly rescan the suffix. A later declaration can contain
    // ordinary quotes without starting another raw string.
    private static int UnterminatedTextEnd(string text, int start, int end, bool raw = false)
    {
        ReadOnlySpan<char> opener = raw ? "\"\"\"" : "\"";
        int last = text.AsSpan(start, end - start).LastIndexOf(opener);
        if (last >= 0) start += last + opener.Length;
        for (int i = start; i < end; i++)
        {
            if (text[i] != ';') continue;
            int next = i + 1;
            while (next < end && IsWhitespace(text[next])) next++;
            if (next < end && text[next] == '}') return i;
        }
        return end;
    }

    private sealed partial class Scanner
    {
        private bool AtTemplate() => text[position] == '$' ||
            text.AsSpan(position).StartsWith("\"\"\"", StringComparison.Ordinal);

        private bool IndexPunctuation()
        {
            int start = position;
            var kind = text[start] switch
            {
                '[' => OpenBracket,
                ']' => CloseBracket,
                '.' when start + 1 < text.Length && text[start + 1] == '.' => DotDot,
                _ => Bad
            };
            if (kind == Bad) return false;
            position += kind == DotDot ? 2 : 1;
            Add(kind, start);
            return true;
        }

        private int Run(int start, char c)
        {
            int end = start;
            while (end < text.Length && text[end] == c) end++;
            return end - start;
        }

        private int LineEnd(int at) => at >= text.Length ? 0 : text[at] switch
        {
            '\r' when at + 1 < text.Length && text[at + 1] == '\n' => 2,
            '\r' or '\n' => 1,
            _ => 0
        };

        private void Issue(string code, string message, int start, int length) =>
            diagnostics.Add(new(code, message, new(start, length)));

        // Keep expression tokens on the ordinary tape. This preserves references,
        // incremental edits, diagnostics and source maps inside nested holes.
        private async Traversal<bool> Template()
        {
            int start = position;
            int dollars = Run(start, '$');
            int quotes = Run(start + dollars, '"');
            if (quotes == 0)
            {
                position += dollars;
                Add(Bad, start);
                Issue("GV2025", "Expected a quoted string after '$'.", start, dollars);
                return true;
            }
            bool raw = quotes >= 3;
            if (!raw)
            {
                if (dollars != 1) Issue("GV2025", "Multiple '$' signs require a raw string.", start, dollars);
                quotes = 1;
            }

            position += dollars + quotes;
            int edge = position;
            while (edge < text.Length && text[edge] is ' ' or '\t') edge++;
            int newline = raw ? LineEnd(edge) : 0;
            if (newline != 0) position = edge + newline;
            int body = position;
            Add(TemplateStart, start);
            int part = body;
            var fragments = new List<(int Token, int Start, bool BeforeHole)>();
            void FinishText(bool beforeHole)
            {
                if (position > part)
                {
                    fragments.Add((tokens.Count, part, beforeHole));
                    Add(TemplateText, part);
                }
                else if (part == body && beforeHole) fragments.Add((-1, part, true));
            }

            while (position < text.Length)
            {
                char c = text[position];
                if (c == '"')
                {
                    int count = raw ? Run(position, '"') : 1;
                    if (count < quotes) { position += count; continue; }
                    int delimiter = position;
                    if (count != quotes)
                        Issue("GV2025", $"Close the raw string with exactly {quotes} quotes.", delimiter, count);
                    string margin = "";
                    if (newline != 0)
                    {
                        int line = delimiter;
                        while (line > body && text[line - 1] is ' ' or '\t') line--;
                        if (line > body && text[line - 1] is not ('\r' or '\n'))
                            Issue("GV2025", "A multiline closing delimiter needs its own line.", delimiter, count);
                        else
                        {
                            margin = text[line..delimiter];
                            position = line;
                            if (position > body)
                            {
                                position--;
                                if (position > body && text[position] == '\n' && text[position - 1] == '\r') position--;
                            }
                        }
                    }
                    FinishText(false);
                    int end = position;
                    position = delimiter + count;
                    Add(TemplateEnd, end);
                    foreach (var (index, offset, beforeHole) in fragments)
                    {
                        bool startsLine = offset == body && newline != 0;
                        string source = index < 0 ? "" : tokens[index].Text;
                        var decoded = DecodeFragment(source, raw, margin, startsLine, beforeHole, offset);
                        if (index >= 0 && decoded != null)
                            tokens[index] = tokens[index] with { Fragment = new(decoded, raw, margin.Length, startsLine) };
                    }
                    return true;
                }
                if (newline == 0 && c is '\r' or '\n') break;
                if (!raw && c == '\\')
                {
                    position++;
                    if (position < text.Length && LineEnd(position) == 0) position++;
                    continue;
                }
                if (dollars != 0 && c is '{' or '}')
                {
                    int count = Run(position, c);
                    // Ordinary strings double literal braces. Raw strings use
                    // runs shorter than the dollar count as verbatim data.
                    if (!raw)
                    {
                        position += count - count % 2;
                        count %= 2;
                    }
                    if (count < dollars) { position += count; continue; }
                    if (c == '}' || count >= 2 * dollars)
                    {
                        // With one dollar, a statement's closing brace is already
                        // illegal text. Recover before the next function becomes a hole.
                        if (raw && dollars == 1 && part > body && c == '}' && count == 1 &&
                            diagnostics.Count == 0 && RawStatementEnd(part, newline != 0) is int terminator)
                        {
                            position = terminator;
                            break;
                        }
                        Issue("GV2026", c == '}' ? "Unmatched closing interpolation brace." :
                            "Use more '$' signs to include this brace run as text.", position, count);
                        position += count;
                        continue;
                    }
                    position += count - dollars;
                    FinishText(true);
                    int brace = position;
                    position += dollars;
                    Add(HoleStart, brace);
                    if (!await Hole(dollars, brace, raw)) return true;
                    part = position;
                    continue;
                }
                position++;
            }
            // A single '}' is literal in plain and multi-dollar raw text.
            // Only the fragment since the opener or last complete hole is
            // uncommitted. Keep the established tolerance for errors before
            // plain text and completed holes. Without a hole, require a clean
            // scan before treating interpolated text as a statement boundary.
            if (raw && dollars != 1 && (diagnostics.Count == 0 ||
                (dollars == 0 || part > body) && diagnostics[^1].Span.End <= start))
                position = UnterminatedTextEnd(text, part, position, raw: true);
            FinishText(false);
            Issue("GV2025", raw ? $"Unterminated raw string. Expected {quotes} closing quotes." :
                "Unterminated interpolated string.", start, dollars + quotes);
            return true;
        }

        private int? RawStatementEnd(int part, bool multiline)
        {
            int end = position;
            while (end > part && IsWhitespace(text[end - 1])) end--;
            if (end == part || text[end - 1] != ';') return null;

            int next = position + 1;
            while (next < text.Length && IsWhitespace(text[next])) next++;
            if (next == text.Length || !multiline && LineEnd(next) != 0) return end - 1;

            // Require a plausible function header before reinterpreting
            // same-line text. Do not cross punctuation or another hole.
            if (LineEnd(next) == 0)
            {
                int words = 0;
                while (next < text.Length && SyntaxFacts.IsIdentifierStartCharacter(text[next]))
                {
                    words++;
                    while (next < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[next])) next++;
                    while (next < text.Length && IsWhitespace(text[next])) next++;
                }
                if (words < 2 || next == text.Length || text[next] != '(') return null;
            }
            // A possible later fence wins. This lookahead runs at most once:
            // either path reports the first lexical error.
            return text.AsSpan(next).Contains("\"\"\"", StringComparison.Ordinal) ? null : end - 1;
        }

        private async Traversal<bool> Hole(int width, int opening, bool raw)
        {
            int braces = 0, groups = 0;
            while (position < text.Length)
            {
                // A missing interpolation closer must not take the enclosing
                // statement's semicolon and closing brace with it.
                if (braces == 0 && text[position] == ';') break;
                // A quoted operand cannot directly follow another operand.
                // Recover the template end in $"{name"; without consuming the
                // statement terminator. Exclude ')' because it may end a cast.
                if (!raw && braces == 0 && groups == 0 && text[position] == '"' &&
                    tokens[^1].Kind is Identifier or Number or Character or QuotedText or
                        TemplateEnd or CloseBracket or CloseBrace)
                {
                    int next = position + 1;
                    while (next < text.Length && IsWhitespace(text[next])) next++;
                    if (next < text.Length && text[next] == ';')
                    {
                        int quote = position++;
                        Add(TemplateEnd, quote);
                        break;
                    }
                }
                if (Trivia() || PrimitiveToken() || IndexPunctuation() || AtTemplate() && await Template()) continue;
                if (braces == 0 && groups == 0 && text[position] is ':' or ',')
                    Issue("GV2026", "Interpolation accepts one expression. Format and alignment suffixes are unsupported.", position, 1);
                if (text[position] == '(') groups++;
                if (text[position] == ')' && groups > 0) groups--;
                if (text[position] == '{') braces++;
                if (text[position] == '}')
                {
                    if (braces == 0)
                    {
                        int start = position;
                        int count = Run(position, '}');
                        if (count < width)
                            Issue("GV2026", $"Expected {width} closing interpolation braces.", start, count);
                        position += Math.Min(count, width);
                        Add(HoleEnd, start);
                        return true;
                    }
                    braces--;
                }
                Ordinary(give: true);
            }
            Issue("GV2026", $"Unclosed expression. Expected {width} closing interpolation braces.", opening, width);
            return false;
        }

        // Only locate errors after the JSON decoder rejects a fragment. Work in
        // the original UTF-16 spelling, before doubled braces are collapsed.
        internal static TextSpan InvalidFragmentSpan(string source, bool quoted = false)
        {
            int i = quoted ? 1 : 0;
            int end = source.Length - i;
            while (i < end)
            {
                int start = i;
                if (char.IsSurrogatePair(source, i)) { i += 2; continue; }
                char c = source[i++];
                if (c < ' ' || char.IsSurrogate(c)) return new(start, 1);
                if (c != '\\') continue;
                if (i == end) return new(start, 1);
                if (SimpleEscape(source[i]))
                {
                    i++;
                    continue;
                }
                if (source[i] != 'u') return new(start, char.IsSurrogatePair(source, i) ? 3 : 2);
                i++;
                if (ReadHexUnit() is not { } unit)
                {
                    // An incomplete hex escape must not claim the first unit
                    // of a following escape or doubled interpolation brace.
                    bool nextEscape = i + 1 < end && source[i] == '\\' &&
                        (source[i + 1] == 'u' || SimpleEscape(source[i + 1]));
                    bool doubledBrace = !quoted && i + 1 < end && source[i] is '{' or '}' &&
                        source[i + 1] == source[i];
                    if (i < end && !nextEscape && !doubledBrace)
                        i += char.IsSurrogatePair(source, i) ? 2 : 1;
                    return TextSpan.FromBounds(start, i);
                }
                if (!char.IsSurrogate(unit)) continue;
                if (char.IsHighSurrogate(unit) && source.AsSpan(i).StartsWith("\\u", StringComparison.Ordinal))
                {
                    i += 2;
                    if (ReadHexUnit() is { } low && char.IsLowSurrogate(low)) continue;
                }
                return new(start, 6);
            }
            return new(0, source.Length);

            static bool SimpleEscape(char c) => c is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't';

            char? ReadHexUnit()
            {
                int start = i;
                while (i - start < 4 && i < end && char.IsAsciiHexDigit(source[i])) i++;
                return i - start == 4 ? (char)ushort.Parse(source.AsSpan(start, 4),
                    NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : null;
            }
        }

        private string? DecodeFragment(string source, bool raw, string margin,
            bool startsLine, bool beforeHole, int offset)
        {
            if (!raw)
            {
                string escaped = source.Replace("{{", "{").Replace("}}", "}");
                try { return JsonSerializer.Deserialize<string>("\"" + escaped + "\""); }
                catch (Exception error) when (error is JsonException or ArgumentException)
                {
                    var bad = InvalidFragmentSpan(source);
                    Issue("GV2020", "Invalid text literal. Use JSON escapes and valid Unicode.",
                        offset + bad.Start, bad.Length);
                    return null;
                }
            }
            if (margin.Length == 0) return source;
            var result = new StringBuilder(source.Length);
            int i = 0;
            while (true)
            {
                if (startsLine)
                {
                    int prefix = 0;
                    while (prefix < margin.Length && i < source.Length && source[i] == margin[prefix])
                    {
                        i++;
                        prefix++;
                    }
                    // A blank line may contain a prefix of the closing margin.
                    // An interpolation is content even if its value is empty.
                    if (prefix < margin.Length && (i == source.Length ? beforeHole : source[i] is not ('\r' or '\n')))
                    {
                        Issue("GV2027", "Match the spaces and tabs before the closing raw string delimiter.",
                            offset + i, char.IsSurrogatePair(text, offset + i) ? 2 : 1);
                        return null;
                    }
                }
                if (i == source.Length) return result.ToString();
                int begin = i;
                while (i < source.Length && source[i] is not ('\r' or '\n')) i++;
                startsLine = i < source.Length;
                if (startsLine) i += LineEnd(offset + i);
                result.Append(source, begin, i - begin);
            }
        }
    }
}
