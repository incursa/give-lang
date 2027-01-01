// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class SourceTextTests
{
    public static void Test()
    {
        Positions();
        Rendering();
        Bounds();
    }

    private static void Positions()
    {
        const string text = "a\r\n\r\nb\n\r\t\U00010400";
        var source = new SourceText(text, "a.msf");
        Equal(text, source.Text);
        Equal("a.msf", source.Path);
        (int Line, int Column)[] expected =
        [
            (0, 0), (0, 1), (0, 2), (1, 0), (1, 1), (2, 0), (2, 1),
            (3, 0), (4, 0), (4, 1), (4, 2), (4, 3)
        ];
        for (int i = 0; i <= text.Length; i++) Equal(expected[i], source.GetLinePosition(i));

        // Compare searches in reverse order with a forward scan that counts completed breaks.
        var random = new Random(18);
        const string alphabet = "a\r\n\t\r\n\u0085\u2028\u2029\ud800\udc00";
        var input = new string(Enumerable.Range(0, 8192).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
        var positions = new (int, int)[input.Length + 1];
        int line = 0, column = 0;
        for (int i = 0; i < input.Length; i++)
        {
            bool crlf = input[i] == '\r' && i + 1 < input.Length && input[i + 1] == '\n';
            if (input[i] == '\n' || (input[i] == '\r' && !crlf))
            {
                line++;
                column = 0;
            }
            else column++;
            positions[i + 1] = (line, column);
        }
        var mixed = new SourceText(input);
        for (int i = input.Length; i >= 0; i--) Equal(positions[i], mixed.GetLinePosition(i));
    }

    private static void Rendering()
    {
        static string Render(string text, int start, int length = 0) =>
            new SourceText(text, "a.msf").Format(new("MS1001", "bad", new(start, length)));

        Equal("(1,1): error MS2001: missing\n\n^", new SourceText("").Format(new("MS2001", "missing", default)));
        Equal("a.msf(1,4): error MS1001: bad\nabc\n   ^", Render("abc", 3));
        foreach (string newline in new[] { "\r", "\n", "\r\n" })
        {
            Equal("a.msf(2,1): error MS1001: bad\n\n^", Render("a" + newline, 1 + newline.Length));
            Equal("a.msf(2,2): error MS1001: bad\nabc\n ^~", Render(newline + "abc\r\ndef", newline.Length + 1, 6));
        }
        Equal("a.msf(1,3): error MS1001: bad\na\n ^", Render("a\r\nb", 2, 1));
        Equal("a.msf(1,4): error MS1001: bad\n    ab  c\n      ^~~", Render("\tab\tc", 3, 2));
        Equal("a.msf(1,5): error MS1001: bad\n    ab  c\n        ^", Render("\tab\tc", 4));

        const string pair = "a\U00010400b";
        Equal($"a.msf(1,2): error MS1001: bad\n{pair}\n ^", Render(pair, 1, 1));
        Equal($"a.msf(1,3): error MS1001: bad\n{pair}\n ^", Render(pair, 2, 1));
        Equal($"a.msf(1,4): error MS1001: bad\n{pair}\n  ^", Render(pair, 3));
        Equal("a.msf(1,3): error MS1001: bad\n\ufffdx\ufffd\n  ^", Render("\ud800x\udc00", 2, 1));
        Equal("a\\u000A(1,3): error MS1001: x\\u000D\n\\u001B\\u202Ex\n            ^",
            new SourceText("\u001b\u202ex", "a\n").Format(new("MS1001", "x\r", new(2, 1))));

        // Both window edges fall between the halves of a valid surrogate pair.
        string middle = "\U00010400" + new string('x', 158) + "\U00010400";
        string longLine = new string('a', 1000) + middle + new string('b', 1000);
        Equal($"a.msf(1,1082): error MS1001: bad\n...{middle}...\n{new string(' ', 83)}^",
            Render(longLine, 1081));
    }

    private static void Bounds()
    {
        Throws<ArgumentNullException>(() => new SourceText(null!));
        Throws<ArgumentNullException>(() => new SourceText("a", null!));
        var source = new SourceText("a");
        Throws<ArgumentNullException>(() => source.Format(null!));
        Throws<ArgumentOutOfRangeException>(() => source.GetLinePosition(-1));
        Throws<ArgumentOutOfRangeException>(() => source.GetLinePosition(2));
        Throws<ArgumentOutOfRangeException>(() => source.Format(new("MS1001", "", new(1, 1))));
        Throws<ArgumentOutOfRangeException>(() => source.Format(new("MS1001", "", new(int.MaxValue, 0))));
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
