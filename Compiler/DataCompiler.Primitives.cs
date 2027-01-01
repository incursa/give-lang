// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    /// <summary>Type of a valid integer token before a contextual conversion.</summary>
    public static TextKind? IntegerLiteralKind(IntegerSyntax syntax) =>
        Analysis.TryInteger(syntax, out _, out var kind, out _) ? kind : null;

    private sealed partial class Analysis
    {
        public bool UsesPrimitives { get; private set; }

        private static bool Extended(TextKind? kind) => kind is TextKind.SByte or TextKind.Byte or TextKind.Short
            or TextKind.UShort or TextKind.UInt or TextKind.ULong or TextKind.Bit or TextKind.Char;

        private static bool Word(TextKind? kind) => kind is TextKind.Int or TextKind.Long ||
            Extended(kind) && kind is not (TextKind.Bit or TextKind.Char);

        private static bool OwnedScalar(TextKind? kind) => Extended(kind) ||
            kind is TextKind.Bool or TextKind.Int or TextKind.Long or TextKind.Bytes or TextKind.Text or TextKind.Lines;

        // Accumulate a magnitude before applying the sign. This accepts both
        // signed minima and does not pass through floating point or a signed
        // 64-bit intermediate for large unsigned constants.
        public static bool TryInteger(IntegerSyntax literal, out Int128 value, out TextKind kind, out bool modern)
        {
            var digits = literal.Number.Text.AsSpan();
            bool negative = literal.Minus != null;
            value = 0;
            kind = TextKind.Int;
            modern = false;
            bool unsigned = false, wide = false;
            while (!digits.IsEmpty && digits[^1] is 'u' or 'U' or 'l' or 'L')
            {
                modern = true;
                if (digits[^1] is 'u' or 'U')
                {
                    if (unsigned || negative) return false;
                    unsigned = true;
                }
                else
                {
                    if (wide) return false;
                    wide = true;
                }
                digits = digits[..^1];
            }
            int radix = digits switch
            {
                ['0', 'x' or 'X', ..] => 16,
                ['0', 'b' or 'B', ..] => 2,
                _ => 10
            };
            if (radix != 10)
            {
                modern = true;
                digits = digits[2..];
                if (!digits.IsEmpty && digits[0] == '_') digits = digits[1..];
            }
            bool digit = false;
            foreach (char c in digits)
            {
                if (c == '_')
                {
                    if (!digit) return false;
                    modern = true;
                    digit = false;
                    continue;
                }
                int n = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    _ => 16
                };
                if (n >= radix) return false;
                value = value * radix + n;
                if (value > ulong.MaxValue) return false;
                digit = true;
            }
            if (!digit) return false;
            if (negative) value = -value;
            if (unsigned) kind = wide || value > uint.MaxValue ? TextKind.ULong : TextKind.UInt;
            else if (value < long.MinValue || wide && value > long.MaxValue) return false;
            else if (value > long.MaxValue) { kind = TextKind.ULong; modern = true; }
            else if (wide || value < int.MinValue || value > int.MaxValue) kind = TextKind.Long;
            return true;
        }

        private Value IntegerLiteral(IntegerSyntax syntax, Context scope, EmitValue emit)
        {
            if (!TryInteger(syntax, out var n, out var kind, out bool modern) || !unified && (modern || kind != TextKind.Int))
            {
                Error("MS5116", syntax.Number.Span, unified
                    ? "Invalid integer literal. Check the digits, separators, sign and range of the U, L or UL suffix."
                    : "Integer literal is outside the signed 32-bit range.");
                return default;
            }
            UsesPrimitives |= modern;
            Value Part(int x) => emit("Const", TextKind.Int, [], syntax.Span, scope, literal: x);
            Value result;
            if (kind == TextKind.Int) result = Part((int)n);
            else if (Extended(kind) && n <= int.MaxValue)
                result = emit("Const", kind, [], syntax.Span, scope, literal: (int)n);
            else
            {
                int hi = Part(unchecked((int)(n >> 32))).Slot;
                int lo = Part(unchecked((int)n)).Slot;
                result = kind == TextKind.ULong
                    ? emit("ConstU64", kind, [hi, lo], syntax.Span, scope)
                    : emit("Const64", TextKind.Long, [hi, lo], syntax.Span, scope);
            }
            if (kind == TextKind.UInt && result.Kind != kind)
                result = emit("CastChecked", kind, [result.Slot], syntax.Span, scope);
            return result with { Constant = n };
        }

        private Value CharacterLiteral(TextLiteralSyntax syntax, Context scope, EmitValue emit)
        {
            UsesPrimitives = true;
            if (!unified || !Lexer.TryCharacter(syntax.Token.Text, out var scalar))
            {
                Error("GV2070", syntax.Span, "Expected one Unicode scalar in a Give character literal.");
                return default;
            }
            return emit("Const", TextKind.Char, [], syntax.Span, scope, literal: scalar.Value)
                with { Constant = scalar.Value };
        }

        private static bool Implicit(Value value, TextKind target)
        {
            if (value.Kind == target) return true;
            if (!Word(value.Kind)) return false;
            if (value.Constant is { } n && (target == TextKind.Bit || Word(target)) &&
                Integral.Contains(Name(target), n) && Integral.Contains(Name(target), value.Upper ?? n)) return true;
            return Integral.Widens(Name(value.Kind!.Value), Name(target));
        }

        private Value ConvertPrimitive(Value value, TextKind? expected, TextSpan at, Context scope, EmitValue emit)
        {
            if (!unified || expected is not { } type || value.Kind == type || !Implicit(value, type)) return value;
            if (value.Kind == TextKind.Int && type == TextKind.Long)
                return emit("Widen", type, [value.Slot], at, scope) with { Constant = value.Constant, Upper = value.Upper };
            UsesPrimitives = true;
            return emit("CastChecked", type, [value.Slot], at, scope) with { Constant = value.Constant, Upper = value.Upper };
        }

        private Value CheckedCast(SyntaxToken token, Value value, TextSpan span, Context scope, EmitValue emit)
        {
            UsesPrimitives = true;
            if (value.Kind is not { } source) return default;
            string name = GiveTypeNames.Spelling(token.Text);
            if (records.ContainsKey(token.Text) || !GiveTypes.TryGetValue(name, out var target) ||
                source != target && !Integral.Castable(Name(source), name))
            {
                Error("GV2071", token.Span, $"Cannot cast {value.Product ?? Name(source)} to {name}. Use an explicit integer conversion for bit and char. A bool is not a number.");
                return default;
            }
            if (source == target) return value;
            if (value.Constant is { } n && value.Upper == null && !Integral.Contains(name, n))
            {
                Error("GV2072", span, name == "char"
                    ? "Expected a Unicode scalar from U+0000 through U+10FFFF, excluding surrogates."
                    : $"The constant {n} does not fit {name}.");
                return default;
            }
            return emit("CastChecked", target, [value.Slot], span, scope) with { Constant = value.Constant, Upper = value.Upper };
        }

        // Find a width that represents both operands. Prefer the declared
        // width over a fitting literal, then a full-range widening. Mixed
        // signed and unsigned values can require a wider signed result.
        private static TextKind? CommonPrimitive(Value left, Value right)
        {
            if (left.Kind is not { } x || right.Kind is not { } y) return null;
            if (x == y) return x;
            if (x is TextKind.Int or TextKind.Long && y is TextKind.Int or TextKind.Long) return TextKind.Long;
            if (left.Constant != null && right.Constant == null && Implicit(left, y)) return y;
            if (right.Constant != null && left.Constant == null && Implicit(right, x)) return x;
            if (Integral.Widens(Name(x), Name(y))) return y;
            if (Integral.Widens(Name(y), Name(x))) return x;
            if (Implicit(left, y)) return y;
            if (Implicit(right, x)) return x;
            if (Word(x) && Word(y))
                foreach (var signed in new[] { TextKind.Short, TextKind.Int, TextKind.Long })
                    if (Implicit(left, signed) && Implicit(right, signed)) return signed;
            return null;
        }

        private Value NumericAccess(Value word, Value position, Value? replacement, bool fromEnd,
            TextSpan span, TextSpan indexSpan, TextSpan? bitSpan, Context scope, EmitValue emit)
        {
            UsesPrimitives = true;
            if (!Word(position.Kind))
            {
                Error("GV2073", indexSpan, "A numeric bit index must be an integer. Index 0 is the least significant bit.");
                return default;
            }
            if (replacement is not { } value)
                return emit(fromEnd ? "BitAtEnd" : "BitAt", TextKind.Bit, [word.Slot, position.Slot], span, scope);
            var bit = ConvertPrimitive(value, TextKind.Bit, bitSpan!.Value, scope, emit);
            if (bit.Kind != TextKind.Bit)
            {
                Error("GV2074", bitSpan.Value, "Expected bit. Use 0, 1 or a checked (bit) conversion from an integer.");
                return default;
            }
            return emit(fromEnd ? "WithBitEnd" : "WithBit", word.Kind, [word.Slot, position.Slot, bit.Slot], span, scope);
        }
    }
}
