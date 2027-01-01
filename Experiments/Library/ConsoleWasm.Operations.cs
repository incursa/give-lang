// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;

namespace Monad.Library;

public static partial class ConsoleWasm
{
    private sealed partial class Writer
    {
        private string? HostOperation(Cell cell) => cell.Name switch
        {
            _ when cell.Op.Text != null => "literal",
            "HasLine" or "Read" or "ReadLine" or "Write" or "WriteLine" or
            "SupportsStyle" or "SupportsColor" or "IsInteractive" or "WriteStyled" or "WriteLineStyled" or
            "Length" or "Concat" or "Trim" or "ParseInt" or "FormatInt" or
            "CodePoint" or "CodePointAt" or "CodePointCount" or "CodePointRange" => cell.Name,
            "Same" or "Different" when plan.Cells[cell.Inputs[0] - 1].Text => "Same",
            _ => null
        };

        protected override void Operation(Cell cell)
        {
            int[] args = cell.Inputs;
            string name = cell.Name;
            if (HostOperation(cell) is string host)
            {
                if (cell.Op.Text is { } text)
                {
                    int start = data.Count;
                    if (Encoding.UTF8.GetByteCount(text) > TextConstants.MaxPackageBytes - start)
                        throw Unsupported($"more than 8 MiB of text literals after expanding slot {cell.Op.Id}");
                    byte[] literal = Encoding.UTF8.GetBytes(text);
                    data.AddRange(literal);
                    Literal(start);
                    Literal(literal.Length);
                }
                else foreach (int arg in args) Load(arg);
                Index(0x10, imports[host].Index);
                if (name == "Different") Push(0x45);
                Store();
                Save();
                return;
            }
            if (cell.Op.Form == Form.Constant) Literal(cell.Op.Literal!.Value);
            else if (cell.Op.Form == Form.Argument) Get(1);
            else if (name is "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
            {
                // Wasm masks the count. Give rejects both negative counts
                // and counts at least as large as the operand width.
                Load(args[1]); Literal(32); Push(0x4f, 0x04, 0x40); // i32.ge_u
                Fail(3);
                Index(0x0c, depth + 1);
                Push(0x0b);
                Load(args[0]); Load(args[1]);
                Push((byte)(name switch
                {
                    "Shl" => 0x74, "Shr" => 0x75, "Ushr" => 0x76,
                    "RotateLeft" => 0x77, _ => 0x78
                }));
            }
            else if (name is "Add" or "Sub" or "Mul" or "Div" or "Mod")
            {
                // An i32 product, sum or difference always fits i64. Widen
                // before division too so INT_MIN / -1 cannot trap in Wasm.
                if (name is "Div" or "Mod")
                {
                    Load(args[1]); Push(0x45, 0x04, 0x40);
                    Fail(2);
                    Index(0x0c, depth + 1);
                    Push(0x0b);
                }
                Load(args[0]); Push(0xac);
                Load(args[1]); Push(0xac);
                Push((byte)(name switch { "Add" => 0x7c, "Sub" => 0x7d, "Mul" => 0x7e, "Div" => 0x7f, _ => 0x81 }));
                // Test sign extension of the low word against the original.
                Push(0x22, 1, 0xa7, 0xac, 0x20, 1, 0x52, 0x04, 0x40);
                Fail(1);
                Index(0x0c, depth + 1);
                Push(0x0b, 0x20, 1, 0xa7);
            }
            else
            {
                foreach (int arg in args) Load(arg);
                switch (name)
                {
                    case "Flag": break;
                    case "Truth": case "Nonzero": Push(0x45, 0x45); break;
                    case "Not": Push(0x45); break;
                    case "Same": Push(0x46); break;
                    case "Different": Push(0x47); break;
                    case "Less": Push(0x48); break;
                    case "Greater": Push(0x4a); break;
                    case "AtMost": Push(0x4c); break;
                    case "AtLeast": Push(0x4e); break;
                    case "BitAnd": Push(0x71); break;
                    case "BitOr": Push(0x72); break;
                    case "BitXor": Push(0x73); break;
                    case "BitNot": Literal(-1); Push(0x73); break;
                    default: throw Unsupported($"operation '{name}' at slot {cell.Op.Id}");
                }
            }
            Store();
        }
    }
}
