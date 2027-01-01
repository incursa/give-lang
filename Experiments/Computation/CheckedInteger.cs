// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation;

/// <summary>Integer semantics shared by closed-bound folding and execution.
/// Operands have already been checked against the slot types.</summary>
public static class CheckedInteger
{
    private static long Shift(string op, string result, long value, long count)
    {
        if (count < 0 || count >= (result == "int" ? 32 : 64))
            throw new ArgumentOutOfRangeException(nameof(count), "Shift count outside the operand width.");
        int n = (int)count;
        if (op is "RotateLeft" or "RotateRight")
        {
            if (op == "RotateRight") n = -n;
            return result == "int"
                ? unchecked((int)System.Numerics.BitOperations.RotateLeft((uint)value, n))
                : unchecked((long)System.Numerics.BitOperations.RotateLeft((ulong)value, n));
        }
        if (result == "int")
        {
            int i = checked((int)value);
            return op == "Shl" ? i << n : op == "Shr" ? i >> n : i >>> n;
        }
        return op == "Shl" ? value << n : op == "Shr" ? value >> n : value >>> n;
    }

    public static long Apply(string operation, string result, long a, long b = 0)
    {
        long value = operation switch
        {
            "Copy" or "Widen" or "Narrow" => a,
            "Const64" => (a << 32) | unchecked((uint)b),
            "Nonzero" => a != 0 ? 1 : 0,
            "BitAnd" => a & b, "BitOr" => a | b, "BitXor" => a ^ b,
            "RotateLeft" or "RotateRight" or "Shl" or "Shr" or "Ushr" => Shift(operation, result, a, b),
            "Less" => a < b ? 1 : 0,
            "Add" => checked(a + b),
            "Sub" => checked(a - b),
            "Mul" => checked(a * b),
            "Div" => a / b,
            "Mod" => b == -1 ? 0 : a % b,
            _ => throw new InvalidDataException("Expected a closed integer operation.")
        };
        return result switch
        {
            "int" => checked((int)value),
            "long" => value,
            _ => throw new InvalidDataException("Expected an integer result.")
        };
    }
}
