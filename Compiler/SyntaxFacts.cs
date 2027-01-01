// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

/// <summary>Ordinal lexical rules for .msf source. Builtin names remain ordinary identifiers.</summary>
public static class SyntaxFacts
{
    /// <summary>Returns the canonical spelling, empty for EOF, or null for a variable or unknown kind.</summary>
    public static string? GetText(TokenKind kind) => kind switch
    {
        EndOfFile => "",
        Fn => "fn",
        Let => "let",
        Call => "call",
        Serial => "serial",
        Par => "par",
        If => "if",
        Else => "else",
        Return => "return",
        OpenParen => "(",
        CloseParen => ")",
        OpenBrace => "{",
        CloseBrace => "}",
        Comma => ",",
        Semicolon => ";",
        Dot => ".",
        Equal => "=",
        Minus => "-",
        Less => "<",
        Greater => ">",
        Not => "!",
        LessEqual => "<=",
        GreaterEqual => ">=",
        EqualEqual => "==",
        NotEqual => "!=",
        AndAlso => "&&",
        OrElse => "||",
        Plus => "+",
        Star => "*",
        Slash => "/",
        Percent => "%",
        Ampersand => "&",
        Pipe => "|",
        Caret => "^",
        ShiftLeft => "<<",
        ShiftRight => ">>",
        UnsignedShiftRight => ">>>",
        _ => null
    };

    // Derive both reverse indexes from GetText once. Never cache user-supplied text.
    private static readonly Dictionary<string, TokenKind>.AlternateLookup<ReadOnlySpan<char>> Keywords;
    private static readonly TokenKind[] Punctuation = new TokenKind[128];
    private static readonly int MaxKeywordLength;

    static SyntaxFacts()
    {
        var keywords = new Dictionary<string, TokenKind>(StringComparer.Ordinal);
        Array.Fill(Punctuation, Bad);
        foreach (var kind in Enum.GetValues<TokenKind>())
        {
            if (GetText(kind) is not { Length: > 0 } text) continue;
            if (IsKeyword(kind))
            {
                keywords.Add(text, kind);
                MaxKeywordLength = Math.Max(MaxKeywordLength, text.Length);
            }
            else if (text.Length == 1)
            {
                if (!char.IsAscii(text[0]) || Punctuation[text[0]] != Bad)
                    throw new InvalidOperationException($"Expected distinct single-character ASCII punctuation for {kind}.");
                Punctuation[text[0]] = kind;
            }
        }
        Keywords = keywords.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public static bool IsKeyword(TokenKind kind) =>
        GetText(kind) is [var first, ..] && IsIdentifierStartCharacter(first);

    /// <summary>Classifies an already scanned name. A non-keyword returns Identifier without validating its shape.</summary>
    public static TokenKind GetKeywordKind(ReadOnlySpan<char> text) =>
        text.Length <= MaxKeywordLength && Keywords.TryGetValue(text, out var kind) ? kind : Identifier;

    /// <summary>Returns Bad for any character outside the single-character punctuation vocabulary.</summary>
    public static TokenKind GetPunctuationKind(char c) => c < Punctuation.Length ? Punctuation[c] : Bad;

    // Prefer longer spellings. Never join across comments or whitespace.
    internal static TokenKind ScanPunctuation(ReadOnlySpan<char> source) => source switch
    {
        ['>', '>', '>', ..] => UnsignedShiftRight,
        ['>', '>', ..] => ShiftRight,
        ['<', '<', ..] => ShiftLeft,
        ['<', '=', ..] => LessEqual,
        ['>', '=', ..] => GreaterEqual,
        ['=', '=', ..] => EqualEqual,
        ['!', '=', ..] => NotEqual,
        ['&', '&', ..] => AndAlso,
        ['|', '|', ..] => OrElse,
        _ => GetPunctuationKind(source[0])
    };

    internal static int BinaryPrecedence(TokenKind kind) => kind switch
    {
        Star or Slash or Percent => 10,
        Plus or Minus => 9,
        ShiftLeft or ShiftRight or UnsignedShiftRight => 8,
        Ampersand => 7,
        Caret => 6,
        Pipe => 5,
        Less or Greater or LessEqual or GreaterEqual => 4,
        EqualEqual or NotEqual => 3,
        AndAlso => 2,
        OrElse => 1,
        _ => 0
    };

    internal static bool IsLogical(TokenKind kind) => kind is Greater or LessEqual or GreaterEqual or
        EqualEqual or NotEqual or AndAlso or OrElse or Not;
    internal static bool IsShift(TokenKind kind) => kind is ShiftLeft or ShiftRight or UnsignedShiftRight;
    internal static bool IsBitwise(TokenKind kind) => kind is Ampersand or Pipe or Caret || IsShift(kind);

    public static bool IsIdentifierStartCharacter(char c) => c == '_' || char.IsAsciiLetter(c);

    public static bool IsIdentifierPartCharacter(char c) => c == '_' || char.IsAsciiLetterOrDigit(c);

    /// <summary>True only for a complete, non-reserved .msf identifier.</summary>
    public static bool IsValidIdentifier(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || !IsIdentifierStartCharacter(text[0])) return false;
        foreach (char c in text[1..])
            if (!IsIdentifierPartCharacter(c)) return false;
        return GetKeywordKind(text) == Identifier;
    }
}
