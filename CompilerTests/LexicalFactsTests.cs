// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static class LexicalFactsTests
{
    public static void Test()
    {
        // Independent grammar expectations. New token kinds require an explicit decision here.
        var keywords = new Dictionary<string, TokenKind>(StringComparer.Ordinal)
        {
            ["fn"] = Fn, ["let"] = Let, ["call"] = Call, ["serial"] = Serial,
            ["par"] = Par, ["if"] = If, ["else"] = Else, ["return"] = Return
        };
        var punctuation = new Dictionary<char, TokenKind>
        {
            ['('] = OpenParen, [')'] = CloseParen, ['{'] = OpenBrace, ['}'] = CloseBrace,
            [','] = Comma, [';'] = Semicolon, ['.'] = Dot, ['='] = Equal, ['-'] = Minus, ['<'] = Less,
            ['+'] = Plus, ['*'] = Star, ['/'] = Slash, ['%'] = Percent,
            ['>'] = Greater, ['!'] = Not, ['&'] = Ampersand, ['|'] = Pipe, ['^'] = Caret
        };

        var shifts = new Dictionary<string, TokenKind>
        {
            ["<<"] = ShiftLeft, [">>"] = ShiftRight, [">>>"] = UnsignedShiftRight,
            ["<="] = LessEqual, [">="] = GreaterEqual, ["=="] = EqualEqual, ["!="] = NotEqual, ["&&"] = AndAlso, ["||"] = OrElse
        };

        TokenKind[] variable = [Bad, Number, QuotedText, Identifier, TemplateStart, TemplateText, HoleStart, HoleEnd,
            TemplateEnd, OpenBracket, CloseBracket, DotDot, Character, Tilde];
        var kinds = keywords.Values.Concat(punctuation.Values).Concat(shifts.Values).Concat(variable).Append(EndOfFile);
        const string example = "string main(){return $$\"\"\"n={{1}}\"\"\";}";
        var give = SyntaxTree.ParseGiveText(new SourceText(example));
        Require(give.Diagnostics.IsEmpty && give.ToFullString() == example &&
            give.Tokens.SkipWhile(t => t.Kind != TemplateStart).Take(6).Select(t => t.Kind)
                .SequenceEqual([TemplateStart, TemplateText, HoleStart, Number, HoleEnd, TemplateEnd]),
            "Give template must retain its variable delimiters and expression tokens");
        Require(!SyntaxTree.ParseText(example).Diagnostics.IsEmpty, "Templates require the Give lexer");
        const string window = "string main(bytes x){return $\"{x[..^1][1 ^ 2]}\";}";
        var index = SyntaxTree.ParseGiveText(new SourceText(window));
        Require(index.Diagnostics.IsEmpty && index.ToFullString() == window &&
            index.Tokens.SkipWhile(t => t.Kind != OpenBracket).Take(10).Select(t => t.Kind)
                .SequenceEqual([OpenBracket, DotDot, Caret, Number, CloseBracket, OpenBracket, Number, Caret, Number, CloseBracket]),
            "Give must retain index and range tokens in holes and distinguish leading and infix ^");
        Require(!SyntaxTree.ParseText("int main(bytes x){return x[1];}").Diagnostics.IsEmpty,
            "Indexing requires the Give lexer");
        const string words = "string main(){return $\"{'🎸'} {~0x_Ff00_0000UL} {0b10_01u}\";}";
        var primitive = SyntaxTree.ParseGiveText(new SourceText(words));
        Require(primitive.Diagnostics.IsEmpty && primitive.ToFullString() == words &&
            primitive.Tokens.Where(t => t.Kind is Character or Tilde or Number).Select(t => t.Text)
                .SequenceEqual(["'🎸'", "~", "0x_Ff00_0000UL", "0b10_01u"]),
            "Give character, complement and integer spellings in holes");
        Require(!SyntaxTree.ParseText("int main(){return ~1;}").Diagnostics.IsEmpty &&
            !SyntaxTree.ParseText("char main(){return 'x';}").Diagnostics.IsEmpty,
            "Give primitive syntax must not change the legacy tape");
        foreach (var (text, kind) in shifts) CheckFixed(text, kind);
        Require(kinds.Order().SequenceEqual(Enum.GetValues<TokenKind>().Order()), "Incomplete lexical vocabulary");
        foreach (var (text, kind) in keywords)
        {
            CheckFixed(text, kind);
            Require(SyntaxFacts.IsKeyword(kind) && SyntaxFacts.GetKeywordKind(text) == kind &&
                !SyntaxFacts.IsValidIdentifier(text), $"Reserved word accepted as a name: {text}");
            CheckName(text.ToUpperInvariant());
            CheckName(text + "0");
            CheckName("_" + text);
        }
        foreach (var (c, kind) in punctuation)
        {
            CheckFixed(c.ToString(), kind);
            Require(!SyntaxFacts.IsKeyword(kind) && !SyntaxFacts.IsValidIdentifier(c.ToString()),
                $"Punctuation classified as a name: {kind}");
        }
        foreach (var kind in variable.Concat([EndOfFile, (TokenKind)(-1), (TokenKind)int.MaxValue]))
            Require(!SyntaxFacts.IsKeyword(kind) && SyntaxFacts.GetText(kind) == (kind == EndOfFile ? "" : null),
                $"Unexpected fixed text or keyword: {kind}");

        foreach (string name in new[] { "add", "check", "fail", "read", "write", "opaque", "_", "Fn", "ifElse" })
            CheckName(name);
        foreach (string text in new[] { "", "0", "0a", " read", "a.b", "x\0", "fn\n", "e\u0301", "a😀", "x\udfff" })
            Require(!SyntaxFacts.IsValidIdentifier(text), "Accepted a malformed identifier");

        CheckCodeUnits(punctuation);
        CheckBoundaries();
        CheckOperators();
    }

    private static void CheckFixed(string text, TokenKind kind)
    {
        var result = Lexer.Lex(text + text);
        string? canonical = SyntaxFacts.GetText(kind);
        Require(canonical == text, $"Incorrect spelling for {kind}");
        if (kind is Less or Greater or ShiftRight or Ampersand or Pipe or Equal)
        {
            // Adjacent spellings combine into longer shift tokens.
            result = Lexer.Lex(text + " " + text);
        }
        else if (kind == Slash)
        {
            Require(result.Tokens is [{ Kind: EndOfFile, LeadingTrivia: [{ Kind: TriviaKind.LineComment }] }],
                "Two adjacent slashes must start a comment");
            result = Lexer.Lex("/ /");
        }
        else if (SyntaxFacts.IsKeyword(kind))
        {
            Require(result.Tokens is [{ Kind: Identifier }, { Kind: EndOfFile }], "Split a repeated keyword");
            result = Lexer.Lex(text + " " + text);
        }
        Require(result.Diagnostics.IsEmpty && result.Tokens is [var first, var second, { Kind: EndOfFile }] &&
            first.Kind == kind && second.Kind == kind &&
            ReferenceEquals(first.Text, canonical) && ReferenceEquals(second.Text, canonical),
            $"Lexer did not reuse the fixed spelling for {kind}");
    }

    private static void CheckOperators()
    {
        var shifts = Lexer.Lex("<<< /**/ >>>>> >>>>");
        Require(shifts.Tokens.Select(t => t.Kind).SequenceEqual(
            [ShiftLeft, Less, UnsignedShiftRight, ShiftRight, UnsignedShiftRight, Greater, EndOfFile]) &&
            shifts.Diagnostics.IsEmpty, "shift maximal munch");
        Require(Lexer.Lex("></**/<> >").Tokens.Select(t => t.Kind).SequenceEqual(
            [Greater, Less, Less, Greater, Greater, EndOfFile]), "shift across trivia");
        const string source = "a/**// /*gap*/-2%3*4+5// trailing\r\n/b";
        var result = Lexer.Lex(source);
        Require(result.Diagnostics.IsEmpty && result.Tokens.Select(t => t.Kind).SequenceEqual(
            [Identifier, Slash, Minus, Number, Percent, Number, Star, Number, Plus, Number, Slash, Identifier, EndOfFile]),
            "arithmetic punctuation or comment boundary");
        Require(result.Tokens[1].LeadingTrivia is [{ Kind: TriviaKind.BlockComment }] &&
            result.Tokens[^3].LeadingTrivia is [{ Kind: TriviaKind.LineComment }, { Kind: TriviaKind.LineBreak }],
            "division lost adjacent comments");
        Require(Lexer.Lex("a/*").Diagnostics is [{ Code: "MS1002" }], "unterminated comment became arithmetic");
    }

    private static void CheckName(string text)
    {
        Require(SyntaxFacts.IsValidIdentifier(text) && SyntaxFacts.GetKeywordKind(text) == Identifier &&
            Lexer.Lex(text).Tokens is [{ Kind: Identifier } name, { Kind: EndOfFile }] && name.Text == text,
            $"Incorrect identifier classification for {text[..Math.Min(text.Length, 32)]}");
    }

    private static void CheckCodeUnits(Dictionary<char, TokenKind> punctuation)
    {
        Span<char> name = stackalloc char[2];
        name[0] = 'x';
        for (int i = 0; i <= char.MaxValue; i++)
        {
            char c = name[1] = (char)i;
            bool start = c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
            bool part = start || c is >= '0' and <= '9';
            if (SyntaxFacts.IsIdentifierStartCharacter(c) != start || SyntaxFacts.IsValidIdentifier(name[1..]) != start ||
                SyntaxFacts.IsIdentifierPartCharacter(c) != part || SyntaxFacts.IsValidIdentifier(name) != part ||
                SyntaxFacts.GetPunctuationKind(c) != punctuation.GetValueOrDefault(c, Bad))
                throw new InvalidOperationException($"Unexpected lexical class for U+{i:X4}");
        }
    }

    private static void CheckBoundaries()
    {
        const string source = "fn\ud800let\U00010000return\udfff_0";
        var result = Lexer.Lex(source);
        Require(result.Tokens is [{ Kind: Fn }, { Kind: Bad }, { Kind: Let }, { Kind: Bad },
                { Kind: Return }, { Kind: Bad }, { Kind: Identifier }, { Kind: EndOfFile }] &&
            result.Diagnostics.Select(d => d.Span).SequenceEqual([new TextSpan(2, 1), new(6, 2), new(14, 1)]),
            "Malformed UTF-16 changed a keyword boundary");

        string name = "return" + new string('0', 500_000);
        CheckName(name);
        Require(!SyntaxFacts.IsValidIdentifier(name + "\ud800"), "Skipped invalid suffix after a long name");
        var longTokens = Lexer.Lex(name + "=" + new string('9', 500_000) + ";return");
        Require(longTokens.Diagnostics.IsEmpty && longTokens.Tokens is [
            { Kind: Identifier, Span.Length: 500_006 }, { Kind: Equal }, { Kind: Number, Span.Length: 500_000 },
            { Kind: Semicolon }, { Kind: Return, Span.Start: 1_000_008 }, { Kind: EndOfFile }],
            "Long variable text changed the following fixed token");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
