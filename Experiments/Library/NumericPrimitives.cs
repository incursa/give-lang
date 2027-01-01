// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        // Each local is a canonical cell. Only ulong can denote a positive
        // value with bit 63 set. Validate before interpreting the sign bit.
        private void ValidateCell(int slot, string type, bool unsigned64, int error)
        {
            switch (type)
            {
                case "bit":
                    Get(slot); Literal(1); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(error);
                    return;
                case "char":
                    Get(slot); Literal(0x10ffff); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(5);
                    Get(slot); Literal(0xd800); Emit(Op.Sub); Literal(0x7ff); Emit(Op.UnsignedLte); FailIf(5);
                    return;
                case "ulong":
                    if (!unsigned64) { Get(slot); Literal(0); Emit(Op.Lt); FailIf(error); }
                    return;
                case "long":
                    if (unsigned64) { Get(slot); Literal(0); Emit(Op.Lt); FailIf(error); }
                    return;
            }
            int bits = Integral.Width(type);
            long mask = (1L << bits) - 1;
            Get(slot);
            if (Integral.Signed(type))
            {
                if (unsigned64) mask >>= 1;
                else { Literal(1L << (bits - 1)); Emit(Op.Add); }
            }
            Literal(mask); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(error);
        }

        // Bit operations can change the sign of a narrow word. Discard
        // out-of-width bits and restore the extension used by later operands.
        private void Normalize(string type)
        {
            int width = Integral.Width(type);
            if (width == 64) return;
            if (!Integral.Signed(type)) { Literal((1L << width) - 1); Emit(Op.And); }
            else if (width == 32) Emit(Op.Signed32);
            else { Literal(64 - width); Emit(Op.Shl); Literal(64 - width); Emit(Op.Shr); }
        }

        private bool Primitive(Activity a, int dst, int x, int y)
        {
            string source = At(a.Inputs[0]).Type;
            switch (a.Name)
            {
                case "CastChecked":
                    ValidateCell(x, a.Type, source == "ulong", 1);
                    Get(x);
                    break;
                case "BitNot":
                    Get(x); Literal(source == "bit" ? 1 : -1); Emit(Op.Xor);
                    if (source != "bit") Normalize(source);
                    break;
                case "BitAt": case "BitAtEnd": case "WithBit": case "WithBitEnd":
                    BitPosition(a, source, x, y);
                    break;
                case "AtMost": case "AtLeast": case "Less": case "Greater":
                    if (source != "ulong") return false;
                    bool reverse = a.Name is "AtLeast" or "Less";
                    Get(reverse ? y : x); Get(reverse ? x : y); Emit(Op.UnsignedLte);
                    if (a.Name is "Less" or "Greater") Emit(Op.Eqz);
                    break;
                case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                    if (!Integral.Extended(a.Type)) return false;
                    ShiftWord(a.Name, a.Type, x, y);
                    break;
                case "Add": case "Sub": case "Mul": case "Div": case "Mod":
                    if (!Integral.Extended(a.Type)) return false;
                    ArithmeticWord(a.Name, a.Type, dst, x, y);
                    return true;
                default:
                    return false;
            }
            Set(dst);
            return true;
        }

        private void BitPosition(Activity a, string type, int word, int index)
        {
            int width = Integral.Width(type);
            bool end = a.Name is "BitAtEnd" or "WithBitEnd";
            // Check distance in [1,width] or index in [0,width-1] as
            // unsigned. Negative and oversized inputs fail without narrowing,
            // negating the operand or masking its count.
            Get(index);
            if (end) { Literal(1); Emit(Op.Sub); }
            Literal(width - 1); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(3);
            void Position()
            {
                if (end) { Literal(width); Get(index); Emit(Op.Sub); }
                else Get(index);
            }
            Get(word);
            if (a.Inputs.Length == 2)
            {
                Position(); Emit(Op.Ushr); Literal(1); Emit(Op.And);
                return;
            }
            // Demand has already resolved all three producers, including
            // the replacement. Reuse their cells even for a repeated index.
            Literal(1); Position(); Emit(Op.Shl); Literal(-1); Emit(Op.Xor); Emit(Op.And);
            Get(slots[a.Inputs[2]]); Position(); Emit(Op.Shl); Emit(Op.Or);
            Normalize(type);
        }

        private void ShiftWord(string operation, string type, int x, int y)
        {
            int width = Integral.Width(type);
            Get(y); Literal(width - 1); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(3);
            void Bits()
            {
                Get(x);
                if (width != 64) { Literal((1L << width) - 1); Emit(Op.And); }
            }
            if (operation is "RotateLeft" or "RotateRight")
            {
                bool left = operation == "RotateLeft";
                Bits(); Get(y); Emit(left ? Op.Shl : Op.Ushr);
                Bits(); Literal(width); Get(y); Emit(Op.Sub); Emit(left ? Op.Ushr : Op.Shl);
                Emit(Op.Or);
            }
            else
            {
                if (operation == "Ushr") Bits(); else Get(x);
                Get(y);
                Emit(operation == "Shl" ? Op.Shl :
                    operation == "Shr" && Integral.Signed(type) ? Op.Shr : Op.Ushr);
            }
            Normalize(type);
        }

        private void ArithmeticWord(string operation, string type, int dst, int x, int y)
        {
            bool unsigned = !Integral.Signed(type);
            if (operation is "Div" or "Mod") { Get(y); Emit(Op.Eqz); FailIf(2); }
            Get(x); Get(y);
            Emit(operation switch
            {
                "Add" => Op.Add, "Sub" => Op.Sub, "Mul" => Op.Mul,
                "Div" => unsigned ? Op.UnsignedDiv : Op.Div,
                "Mod" => unsigned ? Op.UnsignedRem : Op.Rem,
                _ => throw new InvalidOperationException()
            });
            Set(dst);
            // Even (2^32 - 1)^2 fits the full unsigned intermediate. Small
            // signed division also fits in the temporary cell on min / -1.
            if (type != "ulong") { ValidateCell(dst, type, false, 1); return; }
            switch (operation)
            {
                case "Add":
                    Get(x); Get(dst); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(1);
                    break;
                case "Sub":
                    Get(y); Get(x); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(1);
                    break;
                case "Mul":
                    Get(y); If();
                    Get(dst); Get(y); Emit(Op.UnsignedDiv); Get(x); Emit(Op.Eq); Emit(Op.Eqz); FailIf(1);
                    End();
                    break;
            }
        }
    }
}
