// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private void Primitive(Plan plan, Activity a)
        {
            var args = a.Inputs;
            string LeftType() => plan.Steps[args[0] - 1].Activity.Type;
            void ValueOperation(string name)
            {
                foreach (int id in args) Demand(id);
                Host(name, new string('r', args.Length));
            }
            if (standalone && IntegerOperation(plan, a)) return;
            switch (a.Name)
            {
                case "Const":
                    if (Wide(a.Type)) { Long(a.Literal!.Value); Struct(WideWord); }
                    else { Number(a.Literal!.Value); Box(); }
                    return;
                case "Lines" when standalone:
                    Data(Octets, a.Bytes!.ToArray()); Host("decodeLines", "r"); return;
                case "SplitLines" or "TrimLines" or "NonEmpty" or "Distinct" or "Sort" or "Reverse"
                    or "JoinLines" or "AppendLines" or "Count" when standalone:
                    ValueOperation(a.Name); return;
                case "Bytes":
                    if (standalone) { Data(Octets, a.Bytes!.ToArray()); return; }
                    Number(bytes.Count); bytes.Add(a.Bytes!.ToArray()); Host("bytes", "i"); return;
                case "Text":
                    if (standalone) { TextLiteral(a.Text!); return; }
                    Number(text.Count); text.Add(a.Text!); Host("text", "i"); return;
                case "Copy": case "Flag": case "Retain":
                    Demand(args[0]); return;
                case "Truth":
                    Integer(args[0]); code.AddRange([0x45, 0x45]); Box(); return;
                case "Not":
                    Integer(args[0]); code.Add(0x45); Box(); return;
                case "BitNot":
                    Integer(args[0]); Number(-1); code.Add(0x73); Box(); return;
                case "CastChecked" when a.Type == "char":
                    ValueOperation("character"); return;
                case "CastChecked" when a.Type == "int" && LeftType() == "char":
                    Demand(args[0]); return;
                case "FormatPrimitive" when LeftType() == "char":
                    ValueOperation("CodePoint"); return;
                case "Same" or "Different" when LeftType() == "text":
                    ValueOperation("textEqual");
                    if (a.Name == "Different") { Unbox(); code.Add(0x45); Box(); }
                    return;
                case "CodePoint": case "CodePointAt": case "CodePointCount": case "CodePointRange":
                case "Length": case "Concat": case "Utf8": case "DecodeUtf8":
                case "FormatInt": case "ParseInt": case "Trim":
                case "Hex": case "Unhex": case "Base64": case "Unbase64":
                case "Byte": case "ByteAt": case "ByteCount": case "ReplaceByte":
                case "ConcatBytes": case "Slice": case "CountAppend": case "CountReplace":
                    ValueOperation(a.Name); return;
                case "Add": case "Sub": case "Mul": case "Div": case "Mod":
                case "BitAnd": case "BitOr": case "BitXor": case "Shl": case "Shr":
                case "Ushr": case "RotateLeft": case "RotateRight": case "Same": case "Different":
                case "Less": case "Greater": case "AtMost": case "AtLeast":
                    if (LeftType() is not ("int" or "char" or "bool")) break;
                    Integer(args[0]); Set(6);
                    Integer(args[1]); Set(7);
                    Binary(a.Name); Box(); return;
            }
            if (ColumnOperation.TryParse(a.Name, out _, out string port) && SupportedScalar(port))
            {
                if (!columns.ContainsKey(port)) columns.Add(port, OwnedColumn.Empty(port));
                ValueOperation(a.Name);
                return;
            }
            throw Unsupported($"cannot lower {a.Name} at slot {a.Id}");
        }

        private void Binary(string name)
        {
            if (name is "Div" or "Mod")
            {
                Get(7); code.Add(0x45); FailIf(2);
            }
            if (name is "Add" or "Sub" or "Mul" or "Div" or "Mod")
            {
                // All pairs of signed i32 operands fit in i64, including
                // MIN / -1. Compare before narrowing the operation's result.
                Get(6); code.Add(0xac); Get(7); code.Add(0xac);
                code.Add(name switch
                {
                    "Add" => 0x7c, "Sub" => 0x7d, "Mul" => 0x7e, "Div" => 0x7f, _ => 0x81
                });
                Tee(9); code.Add(0xa7); Tee(6); code.Add(0xac); Get(9);
                code.Add(0x52); FailIf(1);
                Get(6);
                return;
            }
            if (name is "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
            {
                Get(7); Number(32); code.Add(0x4f); FailIf(3);
            }
            Get(6); Get(7);
            code.Add(name switch
            {
                "BitAnd" => 0x71, "BitOr" => 0x72, "BitXor" => 0x73, "Shl" => 0x74,
                "Shr" => 0x75, "Ushr" => 0x76, "RotateLeft" => 0x77, "RotateRight" => 0x78,
                "Same" => 0x46, "Different" => 0x47, "Less" => 0x48,
                "Greater" => 0x4a, "AtMost" => 0x4c, "AtLeast" => 0x4e,
                _ => throw Unsupported($"cannot lower binary operation {name}")
            });
        }
    }
}
