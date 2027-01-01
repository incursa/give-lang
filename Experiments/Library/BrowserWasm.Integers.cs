// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private const byte I64 = 0x7e;
        private readonly Dictionary<string, Action> integerBodies = new(StringComparer.Ordinal);

        private static bool Wide(string type) => type is "long" or "ulong";
        private static bool NeedsWideWord(Activity a) =>
            Wide(a.Type) || ColumnOperation.TryParse(a.Name, out _, out string port) && Wide(port);

        private bool SupportedScalar(string type) =>
            Public(type) || standalone && (type is "bit" or "lines" || Integral.Integer(type));

        private void Long(long value) { Op(0x42); Leb(code, value, true); }

        // Specialize once per verified operation and operand types. The
        // application still passes references, including through lazy fields.
        private bool IntegerOperation(Plan plan, Activity a)
        {
            if (a.Name is not ("CastChecked" or "Widen" or "Narrow" or "Nonzero" or
                "FormatLong" or "FormatPrimitive" or "Const64" or "ConstU64" or
                "BitAt" or "BitAtEnd" or "WithBit" or "WithBitEnd" or "BitNot" or
                "BitAnd" or "BitOr" or "BitXor" or "Add" or "Sub" or "Mul" or "Div" or "Mod" or
                "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight" or
                "Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different")) return false;

            string left = plan.Steps[a.Inputs[0] - 1].Activity.Type;
            string right = a.Inputs.Length > 1 ? plan.Steps[a.Inputs[1] - 1].Activity.Type : "";
            static bool Extended(string type) => type == "bit" || type != "int" && Integral.Integer(type);
            // WithBit also consumes a bit as its third operand.
            if (a.Inputs.Length < 3 && !Extended(left) && !Extended(right) && !Extended(a.Type)) return false;

            string operation = a.Name, output = a.Type;
            string key = $"integer.{operation}.{left}.{right}.{output}";
            if (!integerBodies.ContainsKey(key))
                integerBodies.Add(key, () => IntegerBody(operation, left, right, output));
            foreach (int id in a.Inputs) Demand(id);
            Host(key, new string('r', a.Inputs.Length));
            return true;
        }

        // Every fixed-width word fits in one i64. For unsigned 64-bit
        // operations the high bit is data, including at comparisons and casts.
        private void LoadWord(int local, string type)
        {
            if (Wide(type)) Field(local, WideWord, 0);
            else { Value(local); Op(Integral.Signed(type) ? (byte)0xac : (byte)0xad); }
        }

        private void BoxWord(string type)
        {
            if (Wide(type)) Struct(WideWord);
            else { Op(0xa7); Box(); }
        }

        private void Mask(int width)
        {
            if (width < 64) { Long((1L << width) - 1); Op(0x83); }
        }

        private void Normalize(string type)
        {
            switch (type)
            {
                case "sbyte": Op(0xc2); break;
                case "short": Op(0xc3); break;
                case "int": Op(0xc4); break;
                case "bit": Mask(1); break;
                default: Mask(Integral.Width(type)); break;
            }
        }

        private void CheckedWord(int value, string type, bool unsignedSource)
        {
            if (type == "char")
            {
                Get(value); Long(0x10ffff); Op(0x56); FailIf(5);
                Get(value); Op(0xa7); int point = Save();
                CheckPoint(point, 5); Get(point); Box(); return;
            }
            if (type == "ulong")
            {
                if (!unsignedSource) { Get(value); Long(0); Op(0x53); FailIf(1); }
            }
            else if (unsignedSource && Integral.Signed(type))
            {
                Get(value); Long((long)((1UL << (Integral.Width(type) - 1)) - 1)); Op(0x56); FailIf(1);
            }
            else if (type != "long")
            {
                Get(value); Normalize(type); Get(value); Op(0x52); FailIf(1);
            }
            Get(value); BoxWord(type);
        }

        private void IntegerBody(string op, string left, string right, string output)
        {
            LoadWord(0, left); int x = Save(I64);
            bool signed = Integral.Signed(left);
            switch (op)
            {
                case "CastChecked": case "Widen": case "Narrow":
                    CheckedWord(x, output, !signed); return;
                case "Nonzero":
                    Get(x); Op(0x50, 0x45); Box(); return;
                case "FormatPrimitive": case "FormatLong":
                    FormatWord(x, signed); return;
                case "BitNot":
                    Get(x); Long(-1); Op(0x85); Normalize(output); BoxWord(output); return;
            }
            LoadWord(1, right); int y = Save(I64);
            switch (op)
            {
                case "Const64": case "ConstU64":
                    Get(x); Long(32); Op(0x86); Get(y); Mask(32); Op(0x84); BoxWord(output); return;
                case "BitAt": case "BitAtEnd": case "WithBit": case "WithBitEnd":
                    BitPosition(op, left, x, y); return;
                case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                    ShiftWord(op, left, x, y); return;
                case "Add": case "Sub": case "Mul": case "Div": case "Mod":
                    ArithmeticWord(op, left, x, y); return;
                case "BitAnd": case "BitOr": case "BitXor":
                    Get(x); Get(y); Op(op switch { "BitAnd" => 0x83, "BitOr" => 0x84, _ => 0x85 });
                    BoxWord(output); return;
            }
            Get(x); Get(y);
            Op(op switch
            {
                "Same" => 0x51, "Different" => 0x52,
                "Less" => signed ? (byte)0x53 : (byte)0x54,
                "Greater" => signed ? (byte)0x55 : (byte)0x56,
                "AtMost" => signed ? (byte)0x57 : (byte)0x58,
                "AtLeast" => signed ? (byte)0x59 : (byte)0x5a,
                _ => throw Unsupported($"cannot compare {left} with {op}")
            });
            Box();
        }

        private void BitPosition(string op, string type, int word, int position)
        {
            int width = Integral.Width(type);
            if (op is "BitAtEnd" or "WithBitEnd") { Long(width); Get(position); Op(0x7d); Set(position); }
            Get(position); Long(width); Op(0x5a); FailIf(3);
            Get(word);
            if (op is "BitAt" or "BitAtEnd")
            {
                Get(position); Op(0x88); Mask(1); BoxWord("bit"); return;
            }
            Long(1); Get(position); Op(0x86); Long(-1); Op(0x85, 0x83);
            LoadWord(2, "bit"); Get(position); Op(0x86, 0x84);
            Normalize(type); BoxWord(type);
        }

        private void ShiftWord(string op, string type, int word, int count)
        {
            int width = Integral.Width(type);
            Get(count); Long(width); Op(0x5a); FailIf(3);
            Get(word);
            if (op is "RotateLeft" or "RotateRight")
            {
                Mask(width); Get(count); Op(op == "RotateLeft" ? (byte)0x86 : (byte)0x88);
                Get(word); Mask(width); Long(width); Get(count); Op(0x7d);
                Op(op == "RotateRight" ? (byte)0x86 : (byte)0x88, 0x84);
            }
            else
            {
                if (op == "Ushr") Mask(width);
                Get(count);
                Op(op == "Shl" ? (byte)0x86 : op == "Shr" && Integral.Signed(type) ? (byte)0x87 : (byte)0x88);
            }
            Normalize(type); BoxWord(type);
        }

        private void CheckDivision(int x, int y)
        {
            // Wasm traps for MIN / -1. Give reports a recoverable overflow.
            Get(x); Long(long.MinValue); Op(0x51);
            Get(y); Long(-1); Op(0x51, 0x71); FailIf(1);
        }

        private void ArithmeticWord(string op, string type, int x, int y)
        {
            bool signed = Integral.Signed(type);
            if (op is "Div" or "Mod")
            {
                Get(y); Op(0x50); FailIf(2);
                if (op == "Div" && type == "long") CheckDivision(x, y);
            }
            Get(x); Get(y);
            Op(op switch
            {
                "Add" => 0x7c, "Sub" => 0x7d, "Mul" => 0x7e,
                "Div" => signed ? (byte)0x7f : (byte)0x80,
                _ => signed ? (byte)0x81 : (byte)0x82
            });
            int result = Save(I64);
            // At up to 32 bits even an unsigned product fits in 64 bits.
            if (!Wide(type)) { CheckedWord(result, type, !signed); return; }
            if (op is "Add" or "Sub")
            {
                if (signed)
                {
                    // Addition overflows if both operands differ in sign
                    // from the result. For subtraction compare x with y.
                    Get(x); Get(result); Op(0x85);
                    Get(y); Get(op == "Add" ? result : x); Op(0x85, 0x83);
                    Long(0); Op(0x53);
                }
                else
                {
                    if (op == "Add") { Get(result); Get(x); }
                    else { Get(x); Get(y); }
                    Op(0x54);
                }
                FailIf(1);
            }
            if (op == "Mul")
            {
                // A nonzero factor must recover the other factor exactly.
                Get(y); Op(0x50, 0x45); If();
                if (signed) CheckDivision(result, y);
                Get(result); Get(y); Op(signed ? (byte)0x7f : (byte)0x80);
                Get(x); Op(0x52); FailIf(1);
                End();
            }
            Get(result); BoxWord(type);
        }

        private void FormatWord(int magnitude, bool signed)
        {
            int negative = Local();
            if (signed)
            {
                Get(magnitude); Long(0); Op(0x53); Tee(negative); If();
                Long(0); Get(magnitude); Op(0x7d); Set(magnitude); End();
            }
            // UInt64.MaxValue and the signed minimum both fit 20 places.
            Number(20); int at = Save();
            Number(20); NewArray(Scalars); int digits = Save(Ref);
            Op(3, 0x40);
            Increment(at, -1);
            As(digits, Scalars); Get(at); Get(magnitude); Long(10); Op(0x82, 0xa7); Add('0'); ArraySet(Scalars);
            Get(magnitude); Long(10); Op(0x80); Tee(magnitude); Op(0x50, 0x45, 0x0d, 0); End();
            Get(negative); If(); Increment(at, -1);
            As(digits, Scalars); Get(at); Number('-'); ArraySet(Scalars); End();
            Number(20); Get(at); Op(0x6b); int n = Save();
            Get(n); Add(1); NewArray(Scalars); int text = Save(Ref);
            As(text, Scalars); Number(0); Get(n); ArraySet(Scalars);
            As(text, Scalars); Number(1); As(digits, Scalars); Get(at); Get(n); ArrayCopy(Scalars);
            Get(text);
        }
    }
}
