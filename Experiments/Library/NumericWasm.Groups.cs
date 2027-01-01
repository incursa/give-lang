// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Term = Monad.Computation.GroupedRows.Term;

namespace Monad.Library;

public static partial class NumericWasm
{
    private sealed partial class Writer
    {
        // GroupedRows verifies the stride, key domain, zero seed,
        // independence of each merge, intermediate bounds and encoding.
        internal byte[] Build(GroupedRows plan)
        {
            const int length = 0, size = 1, count = 2, index = 3, address = 4, prior = 5, first = 6;
            int rowBytes = plan.Fields.Count * sizeof(int);
            int bytes = plan.Groups * rowBytes;
            var cells = new Dictionary<Term, int>();
            Start(1, first + plan.Expressions.Length);
            Get(length); Literal(MaxBytes); Fail(Op.Gt, 5);
            Get(length); Literal(plan.Stride); Emit(Op.Rem); Fail(Op.Truth, 4);
            Literal(plan.Groups * plan.Output.Count); Set(size);
            CheckDestination(size);
            ClearPrivate(bytes);

            Get(length); Literal(plan.Stride); Emit(Op.Div); Set(count);
            Loop(index, count, () =>
            {
                // The dependency order assigns each local once per row.
                foreach (var term in plan.Expressions)
                {
                    if (term.Op == "Load")
                    {
                        Get(index); Literal(plan.Stride); Emit(Op.Mul);
                        Literal(term.Number); Emit(Op.Add); Emit(Op.ReadSpanByte);
                    }
                    else if (term.Op == "Const") Literal(term.Number);
                    else
                    {
                        Get(cells[term.Args[0]]); Get(cells[term.Args[1]]); Binary(term.Op);
                    }
                    int slot = first + cells.Count;
                    cells.Add(term, slot);
                    Set(slot);
                }
                Get(cells[plan.Key]); Literal(rowBytes); Emit(Op.Mul); Set(address);
                for (int i = 0; i < plan.Fields.Count; i++)
                {
                    var field = plan.Fields[i];
                    int value = cells[field.Value];
                    Get(address); body.Add(0xa7);
                    Get(address); body.Add(0xa7); PrivateMemory(0x35, i * sizeof(int));
                    if (field.Operation == "sum") { Get(value); Emit(Op.Add); }
                    else
                    {
                        Set(prior);
                        Get(value); Get(prior);
                        If(field.Operation switch
                        {
                            "max" => Op.Gt, "min" => Op.Lt,
                            _ => throw new InvalidDataException("GV3010: Unsupported Wasm aggregate.")
                        });
                        Get(value); Set(prior);
                        End();
                        Get(prior);
                    }
                    PrivateMemory(0x3e, i * sizeof(int));
                }
            });
            if (plan.Packed) PublishPrivate(0, size);
            else
            {
                Literal(plan.Groups); Set(count);
                Loop(index, count, () =>
                {
                    Get(index); Literal(rowBytes); Emit(Op.Mul); Set(address);
                    foreach (var term in plan.Output) { Output(term); Emit(Op.WriteByte); }
                });
            }
            Exit(0, size);
            End();
            return Module(4, MaxBufferPages, (bytes + 65535) / 65536);

            void Output(Term term)
            {
                if (term.Op == "Const") Literal(term.Number);
                else if (term.Op == "Result")
                {
                    Get(address); body.Add(0xa7); PrivateMemory(0x35, term.Number * sizeof(int));
                }
                else
                {
                    Output(term.Args[0]); Output(term.Args[1]); Binary(term.Op);
                }
            }

            void Binary(string operation) => Emit(operation switch
            {
                "Add" => Op.Add, "Mul" => Op.Mul, "Div" => Op.Div, "Mod" => Op.Rem,
                "BitAnd" => Op.And, "BitOr" => Op.Or, "BitXor" => Op.Xor,
                _ => throw new InvalidDataException($"GV3010: Unsupported Wasm grouped operation {operation}.")
            });
        }
    }
}
