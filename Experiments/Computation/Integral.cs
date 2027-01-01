// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.Computation;

/// <summary>A single binary digit. Boolean values have a different type.</summary>
public readonly record struct Bit
{
    public int Value { get; }
    public Bit(int value) => Value = value is 0 or 1 ? value : throw new OverflowException("A bit is 0 or 1.");
    public override string ToString() => Value == 0 ? "0" : "1";
}

/// <summary>Checked integral values at a declared width. Neither byte order
/// nor the native word size determines the meaning of a numeric index.</summary>
public static class Integral
{
    public static bool Extended(string? type) =>
        type is "sbyte" or "byte" or "short" or "ushort" or "uint" or "ulong" or "bit" or "char";
    public static bool Integer(string? type) =>
        type is "sbyte" or "byte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong";
    public static bool Signed(string type) => type is "sbyte" or "short" or "int" or "long";
    public static int Width(string type) => type switch
    {
        "sbyte" or "byte" => 8, "short" or "ushort" => 16,
        "int" or "uint" => 32, "long" or "ulong" => 64,
        _ => throw new InvalidDataException($"'{type}' has no integer width.")
    };

    public static bool Contains(string type, Int128 value)
    {
        if (type == "bit") return value == 0 || value == 1;
        if (type == "char") return value >= 0 && value <= 0x10ffff && Rune.IsValid((int)value);
        int bits = Width(type);
        Int128 limit = (Int128)1 << (Signed(type) ? bits - 1 : bits);
        return value < limit && value >= (Signed(type) ? -limit : 0);
    }

    // Full source-range inclusion. Constants are checked separately.
    public static bool Widens(string from, string to) => Integer(from) && Integer(to) &&
        (Signed(from) == Signed(to) ? Width(from) <= Width(to) :
            !Signed(from) && Signed(to) && Width(from) < Width(to));

    public static bool Castable(string from, string to) =>
        Integer(from) && (Integer(to) || to is "bit" or "char") ||
        Integer(to) && from is "bit" or "char";

    // The model already carries a signed 32-bit literal. Profile 10 may
    // interpret it at a declared primitive type after exact range checking.
    // Larger unsigned words use ConstU64 with two explicit halves.
    internal static bool ValidConstant(Activity a) =>
        a.Text != null || a.Bytes != null || a.Name == "Const" && a.Literal is { } n &&
            (a.Type == "int" || Extended(a.Type) && Contains(a.Type, n));

    public static object Constant(Activity a) => a.Bytes is { } payload
        ? a.Name == "Lines" ? LineConstants.Decode(payload) : payload.ToArray() : a.Text is { } text ? text :
        a.Type == "int" ? a.Literal!.Value : FromNumber(a.Type, a.Literal!.Value);

    internal static bool Uses(Plan plan) => plan.Steps.Any(s => Extended(s.Activity.Type) ||
        s.Activity.Name is "BitNot" or "CastChecked" or "BitAt" or "BitAtEnd" or "WithBit" or "WithBitEnd" or
            "ConstU64" or "FormatPrimitive");

    internal static bool Valid(string op, string result, string[] args) => op switch
    {
        "CastChecked" => args is [var x] && Castable(x, result),
        "ConstU64" => result == "ulong" && args is ["int", "int"],
        "FormatPrimitive" => result == "text" && args is [var x] && Extended(x),
        "BitAt" or "BitAtEnd" => result == "bit" && args is [var word, var index] && Integer(word) && Integer(index),
        "WithBit" or "WithBitEnd" => Integer(result) && args is [var word, var index, "bit"] &&
            word == result && Integer(index),
        "BitNot" => (result == "bit" || Integer(result)) && args is [var x] && x == result,
        "BitAnd" or "BitOr" or "BitXor" => (Integer(result) || result == "bit") &&
            args is [var x, var y] && x == result && y == result,
        "Add" or "Sub" or "Mul" or "Div" or "Mod" => Integer(result) &&
            args is [var x, var y] && x == result && y == result,
        "RotateLeft" or "RotateRight" or "Shl" or "Shr" or "Ushr" =>
            Integer(result) && args is [var x, "int"] && x == result,
        "Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different" =>
            result == (op == "Less" ? "int" : "bool") && args is [var x, var y] && x == y &&
            (Integer(x) || x is "char" or "bit" || x == "bool" && op is "Same" or "Different"),
        _ => false
    };

    // A CLR caller can supply a struct read from arbitrary bytes without
    // invoking its constructor. Check constrained values before admitting
    // them to an evaluator or a column encoder.
    public static string? ExtendedType(object? value) => value switch
    {
        sbyte => "sbyte", byte => "byte", short => "short", ushort => "ushort",
        uint => "uint", ulong => "ulong",
        Rune rune when Rune.IsValid(rune.Value) => "char",
        Bit { Value: 0 or 1 } => "bit",
        _ => null
    };

    public static Type HostType(string type) => type switch
    {
        "sbyte" => typeof(sbyte), "byte" => typeof(byte), "short" => typeof(short), "ushort" => typeof(ushort),
        "int" => typeof(int), "uint" => typeof(uint), "long" => typeof(long), "ulong" => typeof(ulong),
        "bit" => typeof(Bit), "char" => typeof(Rune),
        _ => throw new InvalidDataException("Expected an integer, bit or character type.")
    };

    public static object FromNumber(string type, Int128 value)
    {
        checked
        {
            return type switch
            {
                "sbyte" => (object)(sbyte)value, "byte" => (byte)value,
                "short" => (short)value, "ushort" => (ushort)value,
                "int" => (int)value, "uint" => (uint)value, "long" => (long)value, "ulong" => (ulong)value,
                "bit" => new Bit((int)value),
                "char" when Contains(type, value) => new Rune((int)value),
                "char" => throw new InvalidDataException("Expected a Unicode scalar value."),
                _ => throw new InvalidDataException("Expected an integer, bit or character type.")
            };
        }
    }

    public static Int128 Number(object value) => value switch
    {
        sbyte n => n, byte n => n, short n => n, ushort n => n, int n => n, uint n => n, long n => n, ulong n => n,
        Bit { Value: 0 or 1 } bit => bit.Value,
        Rune rune when Rune.IsValid(rune.Value) => rune.Value,
        _ => throw new InvalidDataException("Expected an integer, bit or character value.")
    };

    public static string Format(object value) => value is Rune rune && Rune.IsValid(rune.Value) ? rune.ToString() :
        Number(value).ToString(CultureInfo.InvariantCulture);

    public static object Read(string type, string text)
    {
        if (type == "char")
        {
            if (text.Length != 0 && Rune.TryGetRuneAt(text, 0, out var rune) && rune.Utf16SequenceLength == text.Length)
                return rune;
            throw new InvalidDataException("Expected exactly one Unicode scalar value.");
        }
        if ((type != "bit" || text is "0" or "1") && !text.Contains('\0') &&
            Int128.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) &&
            Contains(type, n)) return FromNumber(type, n);
        throw new InvalidDataException($"Expected a decimal {type} in range.");
    }

    private static string Word(object value) => value switch
    {
        sbyte => "sbyte", byte => "byte", short => "short", ushort => "ushort",
        int => "int", uint => "uint", long => "long", ulong => "ulong",
        _ => throw new InvalidDataException("Expected an integer operand.")
    };

    private static int Position(int width, Int128 index, bool fromEnd)
    {
        if (fromEnd ? index <= 0 || index > width : index < 0 || index >= width)
            throw new ArgumentOutOfRangeException(nameof(index), "Bit position outside the operand width.");
        return fromEnd ? width - (int)index : (int)index;
    }

    private static object Bits(string type, ulong raw)
    {
        int width = Width(type);
        ulong bits = raw & (ulong.MaxValue >> (64 - width));
        Int128 value = bits;
        if (Signed(type) && (bits & (1UL << (width - 1))) != 0) value -= (Int128)1 << width;
        return FromNumber(type, value);
    }

    public static object WithBit(string type, object value, object index, Bit bit, bool fromEnd)
    {
        int position = Position(Width(type), Number(index), fromEnd);
        ulong mask = 1UL << position, bits = unchecked((ulong)Number(value));
        return Bits(type, bit.Value == 0 ? bits & ~mask : bits | mask);
    }

    private static object Shift(string op, string type, Int128 value, Int128 count)
    {
        int width = Width(type);
        int n = Position(width, count, false);
        ulong bits = unchecked((ulong)value) & (ulong.MaxValue >> (64 - width));
        return Bits(type, op switch
        {
            "Shl" => bits << n, "Shr" => unchecked((ulong)(value >> n)), "Ushr" => bits >> n,
            "RotateLeft" => (bits << n) | (bits >> (width - n)),
            "RotateRight" => (bits >> n) | (bits << (width - n)),
            _ => throw new InvalidDataException("Unknown integer shift.")
        });
    }

    // Int128 contains every source or destination value. The product of
    // two large unsigned words may itself exceed Int128. Such a product
    // cannot fit any result type and must raise the same checked fault.
    public static object Apply(string op, string type, object left, object? right)
    {
        if (op == "FormatPrimitive") return Format(left);
        Int128 a = Number(left), b = right == null ? 0 : Number(right);
        switch (op)
        {
            case "CastChecked": return FromNumber(type, a);
            case "ConstU64": return unchecked((ulong)(uint)(int)a << 32 | (uint)(int)b);
            case "BitAt": case "BitAtEnd":
                int index = Position(Width(Word(left)), b, op == "BitAtEnd");
                return new Bit((int)((a >> index) & 1));
            case "BitNot": return type == "bit" ? new Bit((int)a ^ 1) : Bits(type, ~unchecked((ulong)a));
            case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                return Shift(op, type, a, b);
            case "Less": return a < b ? 1 : 0;
            case "Greater": return a > b;
            case "AtMost": return a <= b;
            case "AtLeast": return a >= b;
        }
        return FromNumber(type, op switch
        {
            "Add" => checked(a + b), "Sub" => checked(a - b), "Mul" => checked(a * b),
            "Div" => a / b, "Mod" => a % b,
            "BitAnd" => a & b, "BitOr" => a | b, "BitXor" => a ^ b,
            _ => throw new InvalidDataException($"Unknown integer operation '{op}'.")
        });
    }
}
