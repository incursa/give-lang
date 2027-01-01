// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Give.Offline;

internal sealed partial class ConsoleC
{
    private static bool NativeInteger(string kind) =>
        Integral.Integer(kind) || kind is "bit" or "char";

    private static string CInteger(string kind) => kind switch
    {
        "bit" => "uint8_t",
        "char" => "int32_t",
        _ => $"{(Integral.Signed(kind) ? "" : "u")}int{Integral.Width(kind)}_t"
    };

    // The slot width is part of the Give operation. Do all bit work as
    // unsigned words, including shifts on sbyte and short. C would otherwise
    // promote small operands to signed int before the shift.
    private void WordOperation(Activity a, Value dest, Value[] args)
    {
        string v = dest.Data, type = dest.Type;
        string x = args[0].Data, y = args.Length > 1 ? args[1].Data : "";
        switch (a.Name)
        {
            case "ConstU64":
                Statement($"{v} = ((uint64_t)(uint32_t){x} << 32) | (uint32_t){y};");
                return;
            case "CastChecked":
                if (type == "bit")
                {
                    Statement($"if ((uint64_t){x} > 1) f = failure(OVERFLOW);");
                    Statement($"else {v} = (uint8_t){x};");
                }
                else if (type == "char")
                {
                    Statement($"if (!valid_scalar((uint64_t){x})) f = failure(INVALID);");
                    Statement($"else {v} = (int32_t){x};");
                }
                else
                {
                    // The builtin checks representability in the destination
                    // before conversion, including changes of signedness.
                    Statement($"if (__builtin_add_overflow({x}, 0, &{v})) f = failure(OVERFLOW);");
                }
                return;
            case "FormatPrimitive":
                string format = args[0].Type == "char" ? "format_scalar" :
                    Integral.Signed(args[0].Type) ? "format_decimal" : "format_unsigned";
                Statement($"f = {format}(&{v}, {x});");
                return;
            case "Div": case "Mod":
                Statement($"if (!{y}) f = failure(DIVISION_BY_ZERO);");
                if (Integral.Signed(type))
                {
                    // Even MIN % -1 can trap on a machine that computes the
                    // quotient and remainder together.
                    if (a.Name == "Mod")
                        Statement($"else if ({y} == -1) {v} = 0;");
                    else Statement($"else if ({x} == INT{Integral.Width(type)}_MIN && {y} == -1) f = failure(OVERFLOW);");
                }
                Statement($"else {v} = {x} {(a.Name == "Mod" ? "%" : "/")} {y};");
                return;
            case "BitNot" when type == "bit":
                Statement($"{v} = {x} ^ 1;");
                return;
        }

        string word = args[0].Type;
        int width = Integral.Width(word);
        string mask = $"UINT{width}_MAX";
        string unsigned = $"(uint64_t)(uint{width}_t){x}";
        if (a.Name == "BitNot")
        {
            WriteBits($"~{unsigned}");
            return;
        }
        bool fromEnd = a.Name is "BitAtEnd" or "WithBitEnd";
        // Negative signed positions become large unsigned values. For ^n
        // validate n itself before the subtraction.
        if (fromEnd)
            Statement($"if (!{y} || (uint64_t){y} > {width}) return *saved = failure(BOUNDS);");
        else Statement($"if ((uint64_t){y} >= {width}) return *saved = failure(BOUNDS);");
        Statement($"unsigned n = {(fromEnd ? $"{width} - " : "")}(unsigned){y};");
        Statement($"uint64_t bits = {unsigned};");
        switch (a.Name)
        {
            case "BitAt": case "BitAtEnd":
                Statement($"{v} = (uint8_t)((bits >> n) & 1);");
                return;
            case "WithBit": case "WithBitEnd":
                WriteBits($"(bits & ~(UINT64_C(1) << n)) | ((uint64_t){args[2].Data} << n)");
                return;
            case "Shl": WriteBits("bits << n"); return;
            case "Shr" when Integral.Signed(word):
                // Arithmetic shift, independent of the C implementation's
                // choice for right-shifting a negative signed integer.
                WriteBits($"{x} < 0 ? ~((~bits & {mask}) >> n) : bits >> n");
                return;
            case "Shr": case "Ushr": WriteBits("bits >> n"); return;
            case "RotateLeft": case "RotateRight":
                // Avoid a shift by 64 when the rotation count is zero.
                string left = a.Name == "RotateLeft" ? "n" : $"({width} - n)";
                string right = a.Name == "RotateRight" ? "n" : $"({width} - n)";
                WriteBits($"n ? (bits << {left}) | (bits >> {right}) : bits");
                return;
            default: throw Unsupported($"integer operation '{a.Name}'");
        }

        void WriteBits(string expression)
        {
            if (Integral.Signed(word))
                Statement($"{v} = ({CInteger(word)})signed_bits({expression}, {mask});");
            else Statement($"{v} = ({CInteger(word)})({expression});");
        }
    }
}
