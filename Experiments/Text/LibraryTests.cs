// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using static Monad.Compiler.TextCatalog;

namespace Monad.Text;

public static class LibraryTests
{
    public static void Test()
    {
        Signatures();
        Codecs();
        Collections();
        Limits();
    }

    private static ImmutableArray<byte> Bytes(params byte[] values) => [.. values];
    private static ImmutableArray<string> Lines(params string[] values) => [.. values];
    private static object Apply(string op, object left, object? right = null) => TextLibrary.Apply(op, left, right);

    private static void Expect(string op, object expected, object left, object? right = null)
    {
        object actual = Apply(op, left, right);
        bool match = (expected, actual) switch
        {
            (ImmutableArray<byte> a, ImmutableArray<byte> b) => !b.IsDefault && a.SequenceEqual(b),
            (ImmutableArray<string> a, ImmutableArray<string> b) => !b.IsDefault && a.SequenceEqual(b),
            (string a, string b) => a == b,
            _ => false
        };
        if (!match) throw new InvalidOperationException($"Unexpected {op} result.");
    }

    private static void Reject(string op, object left, object? right = null)
    {
        try { Apply(op, left, right); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"{op} accepted invalid input.");
    }

    private static void Signatures()
    {
        static object Empty(TextKind kind) => kind switch
        {
            TextKind.Text => "",
            TextKind.Bytes => Bytes(),
            TextKind.Lines => Lines(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        foreach (var op in Operations)
        {
            object left = Empty(op.Left);
            object? right = op.Right is { } kind ? Empty(kind) : null;
            Expect(op.Name, op.Name == "SplitLines" ? Lines("") : Empty(op.Result), left, right);
            Reject(op.Name, 0, right);
            Reject(op.Name, left, 0);
            if (right is not null) Reject(op.Name, left);
        }
        Reject("trim", "");
        Reject("Trim", null!);
        Reject("Hex", new byte[] { 1 });
        Reject("JoinLines", new string[] { "" });
        Reject("DecodeUtf8", default(ImmutableArray<byte>));
        Reject("Sort", default(ImmutableArray<string>));
        Reject("TrimLines", Lines("valid", null!));
        Reject("AppendLines", Lines(), default(ImmutableArray<string>));
        Reject("ConcatBytes", Bytes(), default(ImmutableArray<byte>));
    }

    private static void Codecs()
    {
        const string text = "\ufeff\0é\U0001f642e\u0301";
        var bytes = Bytes(0xef, 0xbb, 0xbf, 0, 0xc3, 0xa9, 0xf0, 0x9f, 0x99, 0x82, 0x65, 0xcc, 0x81);
        Expect("Utf8", bytes, text);
        Expect("DecodeUtf8", text, bytes);
        Expect("DecodeUtf8", "\ufffd", Bytes(0xef, 0xbf, 0xbd));
        foreach (string malformed in new[] { "\ud800", "\udfff", "x\ud800y", "\udc00\ud800" })
        {
            Reject("Utf8", malformed);
            Reject("Trim", malformed);
            Reject("Distinct", Lines(malformed));
        }
        // Do not let concatenation repair two separately invalid operands.
        Reject("Concat", "\ud800", "\udc00");
        Reject("Concat", "", "\udc00");
        Reject("AppendLines", Lines(), Lines("\ud800"));
        foreach (var malformed in new[] { Bytes(0x80), Bytes(0xc0, 0x80), Bytes(0xe2, 0x82),
                     Bytes(0xed, 0xa0, 0x80), Bytes(0xf4, 0x90, 0x80, 0x80) })
            Reject("DecodeUtf8", malformed);

        Expect("Hex", "000fff", Bytes(0, 15, 255));
        Expect("Unhex", Bytes(0, 15, 255), "000FfF");
        foreach (string bad in new[] { "f", "0x01", "AA BB", "01\n\n", "０１", "gg" }) Reject("Unhex", bad);
        foreach (var (data, encoded) in new[] { (Bytes(102), "Zg=="), (Bytes(102, 111), "Zm8="),
                     (Bytes(102, 111, 111), "Zm9v"), (Bytes(251, 255), "+/8=") })
        {
            Expect("Base64", encoded, data);
            Expect("Unbase64", data, encoded);
        }
        foreach (string bad in new[] { " ", "Zg", "Zg=", "Zg===", "Z g==", "Zg==\n", "Zg==Zg==",
                     "AB==", "AAB=", "-_8=", "A===", "====" }) Reject("Unbase64", bad);
        Expect("ConcatBytes", Bytes(0, 255, 0), Bytes(0), Bytes(255, 0));
        Expect("Concat", "e\u0301", "e", "\u0301");
    }

    private static void Collections()
    {
        Expect("SplitLines", Lines("", "a", "", "b\u2028c\u2029d", ""), "\r\na\r\r\nb\u2028c\u2029d\n");
        Expect("JoinLines", "\na\n\n", Lines("", "a", "", ""));
        const string keep = "\u0085\u180e\u200b";
        const string spaces = "\ufeff\u00a0\u1680\u2001\u2007\u200a\u2028\u2029\u202f\u205f\u3000\r\n\t\v\f ";
        Expect("Trim", keep, spaces + keep + spaces);
        Expect("TrimLines", Lines(keep, "", "a b"), Lines(spaces + keep, spaces, " a b "));
        Expect("NonEmpty", Lines(" ", "\ufeff", "x"), Lines("", " ", "", "\ufeff", "x", ""));
        Expect("Distinct", Lines("b", "A", "a", "é", "e\u0301", ""), Lines("b", "A", "b", "a", "é", "e\u0301", "", ""));
        var input = Lines("\ue000", "Z", "\U00010000", "a");
        Expect("Sort", Lines("Z", "a", "\U00010000", "\ue000"), input);
        Expect("Reverse", Lines("a", "\U00010000", "Z", "\ue000"), input);
        Expect("AppendLines", Lines("\ue000", "Z", "\U00010000", "a", ""), input, Lines(""));
        Expect("JoinLines", "\ue000\nZ\n\U00010000\na", input);
    }

    private static void Limits()
    {
        string full = new('a', MaxUnits);
        TextLibrary.Validate(full);
        Expect("Concat", full, full[..^1], "a");
        Reject("Concat", full, "a");
        Reject("Trim", full + " ");
        string multibyte = new('é', MaxUnits / 2);
        TextLibrary.Validate(multibyte + "é");
        if (((ImmutableArray<byte>)Apply("Utf8", multibyte)).Length != MaxUnits)
            throw new InvalidOperationException("Wrong UTF-8 byte count.");
        Reject("Utf8", multibyte + "é");
        var buffer = ImmutableArray.CreateRange(new byte[MaxUnits]);
        Expect("ConcatBytes", buffer, buffer, Bytes());
        Reject("ConcatBytes", buffer, Bytes(0));
        Reject("DecodeUtf8", buffer.Add(0));
        Expect("Hex", new string('0', MaxUnits), buffer[..(MaxUnits / 2)]);
        Reject("Hex", buffer[..(MaxUnits / 2 + 1)]);
        Expect("Base64", new string('A', MaxUnits), buffer[..(MaxUnits / 4 * 3)]);
        Reject("Base64", buffer[..(MaxUnits / 4 * 3 + 1)]);

        var blanks = Enumerable.Repeat("", MaxLines).ToImmutableArray();
        Expect("SplitLines", blanks, new string('\n', MaxLines - 1));
        Reject("SplitLines", new string('\n', MaxLines));
        Expect("AppendLines", blanks, blanks, Lines());
        Reject("AppendLines", blanks, Lines(""));
        Reject("NonEmpty", blanks.Add(""));
        Expect("AppendLines", Lines(full, ""), Lines(full), Lines(""));
        Reject("AppendLines", Lines(full), Lines("a"));
        Reject("Distinct", Lines(full, full));
        Expect("JoinLines", full[..^1] + "\n", Lines(full[..^1], ""));
        Reject("JoinLines", Lines(full, ""));
    }
}
