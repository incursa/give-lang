// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Text;
using static Monad.Compiler.TextKind;

namespace Monad.Data;

public static class OperationTests
{
    public static void Test()
    {
        Integers();
        Measurements();
        TextBridge();
        Shapes();
    }

    private static DataNode Unary(string op, TextKind kind) => new(2, op, kind, [1], default);
    private static DataNode Binary(string op, TextKind kind) => new(3, op, kind, [1, 2], default);

    private static void Expect(object expected, DataNode node, object? left = null, object? right = null)
    {
        object actual = Operations.Apply(node, left, right);
        bool equal = (expected, actual) switch
        {
            (ImmutableArray<byte> a, ImmutableArray<byte> b) => a.SequenceEqual(b),
            (ImmutableArray<string> a, ImmutableArray<string> b) => a.SequenceEqual(b),
            _ => expected.Equals(actual)
        };
        if (!equal) throw new InvalidOperationException($"{node.Op} expected {expected}, got {actual}.");
    }

    private static void Reject(DataNode node, object? left = null, object? right = null, string? message = null)
    {
        try { Operations.Apply(node, left, right); }
        catch (InvalidDataException error) when (message is null || message == error.Message) { return; }
        throw new InvalidOperationException($"{node.Op} accepted an invalid value or node.");
    }

    private static void Integers()
    {
        var literal = new DataNode(1, "Const", Int, [], default);
        var parse = Unary("ParseInt", Int);
        var format = Unary("FormatInt", TextKind.Text);
        foreach (var (text, number) in new[] { ("0", 0), ("-1", -1), ("19", 19),
                     ("-2147483648", int.MinValue), ("2147483647", int.MaxValue) })
        {
            Expect(number, literal with { Literal = number });
            Expect(number, parse, text);
            Expect(text, format, number);
        }
        foreach (string bad in new[] { "", "-", "+1", "-0", "-01", "00", "01", " 1", "1 ", "1\n", "1\0",
                     "\ufeff1", "١", "１", "−1", "1.0", "1e0", "0x1", "-2147483649", "2147483648" })
            Reject(parse, bad);

        Expect(int.MinValue, Binary("Add", Int), int.MaxValue, 1);
        Expect(int.MaxValue, Binary("Sub", Int), int.MinValue, 1);
        Expect(-2, Binary("Mul", Int), int.MaxValue, 2);
        Expect(0, Binary("Mul", Int), 65536, 65536);
        Expect(1, Binary("Less", Int), int.MinValue, int.MaxValue);
        Expect(0, Binary("Less", Int), int.MaxValue, int.MinValue);
        Expect(0, Binary("Less", Int), 7, 7);
        foreach (var (a, b, quotient, remainder) in new[] { (-7, 3, -2, -1), (7, -3, -2, 1),
                     (-7, -3, 2, -1), (1, int.MinValue, 0, 1), (int.MinValue, -1, int.MinValue, 0) })
        {
            Expect(quotient, Binary("Div", Int), a, b);
            Expect(remainder, Binary("Mod", Int), a, b);
        }
        foreach (string op in new[] { "Div", "Mod" })
            Reject(Binary(op, Int), int.MinValue, 0, "division by zero");
    }

    private static void Measurements()
    {
        var length = Unary("Length", Int);
        var byteCount = Unary("ByteCount", Int);
        var count = Unary("Count", Int);
        const string sample = "\ufeff\U0001f642e\u0301";
        Expect(5, length, sample);
        Expect(10, byteCount, Operations.Apply(Unary("Utf8", Bytes), sample, null));
        Expect(3, count, Operations.Apply(Unary("SplitLines", Lines), "\r\nx\r", null));
        Expect(0, count, ImmutableArray<string>.Empty);
        Expect(0, byteCount, ImmutableArray<byte>.Empty);
        Expect(0, length, "");

        string full = new('a', TextCatalog.MaxUnits);
        Expect(TextCatalog.MaxUnits, length, full);
        Reject(length, full + "!");
        Reject(length, "\ud800");
        var bytes = ImmutableArray.CreateRange(new byte[TextCatalog.MaxUnits]);
        Expect(TextCatalog.MaxUnits, byteCount, bytes);
        Reject(byteCount, bytes.Add(0));
        var lines = Enumerable.Repeat("", TextCatalog.MaxLines).ToImmutableArray();
        Expect(TextCatalog.MaxLines, count, lines);
        Reject(count, lines.Add(""));
        Expect(2, count, ImmutableArray.Create(full, ""));
        Reject(count, ImmutableArray.Create(full, "a"));
        Reject(count, ImmutableArray.Create("ok", "\udfff"));
        Reject(count, ImmutableArray.Create("ok", (string)null!));
    }

    private static void TextBridge()
    {
        static object Input(TextKind kind) => kind switch
        {
            TextKind.Text => "4142",
            Bytes => ImmutableArray.Create<byte>(0x41, 0xc3, 0xa9),
            Lines => ImmutableArray.Create(" b ", "", "a", "a"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        foreach (var op in TextCatalog.Operations)
        {
            var node = op.Right is null ? Unary(op.Name, op.Result) : Binary(op.Name, op.Result);
            object left = Input(op.Left);
            object? right = op.Right is { } kind ? Input(kind) : null;
            Expect(TextLibrary.Apply(op.Name, left, right), node, left, right);
            Reject(node, 1, right);
            Reject(node, left, 1);
            Reject(node with { Kind = Int }, left, right);
        }
        Reject(Unary("Unbase64", Bytes), "AB==");
        Reject(Unary("DecodeUtf8", TextKind.Text), ImmutableArray.Create<byte>(0xc0, 0x80));
        Reject(Binary("Concat", TextKind.Text), "\ud800", "\udc00");
    }

    private static void Shapes()
    {
        foreach (var (kind, value) in new (TextKind, object)[] { (Int, 0), (TextKind.Text, "abc"),
                     (Bytes, ImmutableArray.Create<byte>(1)), (Lines, ImmutableArray.Create("x")) })
        {
            var copy = Unary("Copy", kind);
            if (!ReferenceEquals(value, Operations.Apply(copy, value, null)))
                throw new InvalidOperationException($"Copy replaced the {kind} slot value.");
            Reject(copy, null);
            Reject(copy, value, value);
            Reject(copy, new object());
        }
        Reject(Unary("Copy", Bytes), default(ImmutableArray<byte>));
        Reject(Unary("Copy", Lines), default(ImmutableArray<string>));
        Reject(Unary("Copy", TextKind.Text), "\udc00");
        Reject(Unary("ParseInt", Int), 1);
        Reject(Unary("FormatInt", TextKind.Text), 1L);
        Reject(Unary("Length", Int), "a".ToCharArray());
        Reject(Unary("ByteCount", Int), new byte[1]);
        Reject(Unary("Count", Int), new[] { "line" });
        Reject(Binary("Add", Int), true, 1);
        Reject(Binary("Add", Int), 1, 1L);
        Reject(Binary("Add", Int), 1);
        Reject(Binary("Add", TextKind.Text), 1, 2);
        Reject(Binary("add", Int), 1, 2);
        Reject(Unary("Copy", Int) with { Literal = 1 }, 1);
        Reject(Unary("Copy", Int) with { Inputs = default }, 1);
        Reject(new DataNode(1, "Const", Int, [], default));
        Reject(new DataNode(1, "Const", TextKind.Text, [], default) { Literal = 1 });
        Reject(new DataNode(1, "ReadText", TextKind.Text, [], default) { Resource = "rate" });
        Reject(new DataNode(4, "Select", Int, [1, 2, 3], default), 1, 2);
    }
}
