// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using static Monad.Library.WasmEncoding;
using LoopValue = Monad.Library.ArrayLoops.Node;

namespace Monad.Library;

public static partial class NumericWasm
{
    /// <summary>Compile a closed byte-array reduction or transform.
    /// Pass one (i64 offset, i64 length) pair per input in exported memory.
    /// A bytes result also takes a destination window and returns its written
    /// length. Materialized columns and transform storage stay private.
    /// Returns (i32 status, i64 result) with zero on failure.</summary>
    public static byte[] EmitArrays(EntryPackage package)
    {
        if (ByteTransform.Candidate(package))
        {
            var writer = new Writer { Source = 0, Writes = true };
            return GroupedRows.Candidate(package)
                ? writer.Build(new GroupedRows(package))
                : writer.Build(new ByteTransform(package));
        }
        ArrayLoops loops;
        try { loops = new ArrayLoops(package); }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException("GV3010: Wasm arrays require a closed, bounded byte map and integer reduction.", e);
        }
        return new Writer().Build(loops);
    }

    private sealed partial class Writer
    {
        private void Fail(Op condition, int status)
        {
            If(condition); Exit(status); End();
        }

        private void Loop(int index, int count, Action step)
        {
            Get(count); If(Op.Truth);
            Literal(0); Set(index);
            Emit(Op.Loop);
            step();
            Get(index); Literal(1); Emit(Op.Add); Set(index);
            Get(index); Get(count); Emit(Op.Lt); Emit(Op.Repeat);
            End();
        }

        private void PrivateMemory(byte opcode, int offset)
        {
            body.AddRange([opcode, 0x40, 1]); // unaligned, explicit memory index 1
            Leb(body, offset);
        }

        internal byte[] Build(ArrayLoops loops)
        {
            int parameters = 2 * loops.Arity;
            int next = parameters, index = next++, item = next++;
            var values = new Dictionary<LoopValue, int>();
            var storage = new Dictionary<LoopValue, int>();
            int storageBytes = 0;
            for (int i = 0; i < parameters; i += 2)
            {
                CheckWindow(i);
                Get(i + 1); Literal(Monad.Runtime.Library.MaxUnits); Fail(Op.Gt, 5);
            }
            int result = Demand(loops.Result);
            Exit(0, result);
            End();
            List<byte> locals = [1];
            Leb(locals, next - parameters);
            locals.Add(0x7e);
            body.InsertRange(0, locals);
            int pages = (loops.Arity * Monad.Runtime.Library.MaxUnits + 65535) / 65536;
            return Module(parameters, Math.Max(MaxBufferPages, pages), (storageBytes + 65535) / 65536);

            void Add(int left, int right, int target, bool check)
            {
                Get(left); Get(right); Emit(Op.Add); Set(target);
                if (!check) return;
                Get(target); Get(target); Emit(Op.Signed32); Fail(Op.Ne, 1);
            }

            int Demand(LoopValue node)
            {
                if (values.TryGetValue(node, out int cached)) return cached;
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    throw new InvalidDataException("GV3011: Wasm array demand exceeds the compiler stack.");
                var args = node.Args;
                int value = next++;
                switch (node.Op)
                {
                    case "Then":
                        foreach (var dependency in args) value = Demand(dependency);
                        break;
                    case "Input": case "Empty": break;
                    case "Pair":
                        Get(Length(args[0])); Get(Length(args[1])); Fail(Op.Ne, 4);
                        Get(Length(args[0])); Literal(7); Emit(Op.And); Fail(Op.Truth, 4);
                        break;
                    case "Const": Literal(node.Number); Set(value); break;
                    case "Length": value = Length(args[0]); break;
                    case "Words": Get(Demand(args[0])); Literal(3); Emit(Op.Ushr); Set(value); break;
                    case "Add": Add(Demand(args[0]), Demand(args[1]), value, true); break;
                    case "Map" when node.Materialize != null:
                        Stream(node, value, null);
                        break;
                    case "Map" when !node.Pipeline:
                        value = Demand(args[0]);
                        Demand(args[1]);
                        Get(value); Literal(node.Capacity); Fail(Op.Gt, 5);
                        break;
                    case "Size": value = Demand(args[0]); break;
                    case "Sum":
                        var column = args[0].Value.Args[0].Value;
                        if (column.Pipeline && column.Materialize == null)
                        {
                            Stream(column, value, node);
                            break;
                        }
                        // The entire source must succeed before a reduction
                        // can report division by zero or overflow.
                        int count = Demand(args[0]);
                        Get(Demand(args[1])); Set(value);
                        Loop(index, count, () =>
                        {
                            if (column.Materialize != null) Access(column, index, false);
                            else Element(column.Args[2]);
                            if (args[2].Op == "Bits")
                            {
                                if (args[2].Mask != ulong.MaxValue)
                                {
                                    Literal(unchecked((long)args[2].Mask)); Emit(Op.And);
                                }
                                Emit(Op.PopCount64);
                            }
                            Set(item);
                            if (args[2].Op == "Div")
                            {
                                Get(item); Fail(Op.Eqz, 2);
                                Literal(args[2].Args[0].Number); Get(item); Emit(Op.Div); Set(item);
                            }
                            Add(value, item, value, node.CheckSum);
                        });
                        break;
                    default: throw new InvalidDataException($"GV3010: Unsupported Wasm array operation {node.Op}.");
                }
                return values[node] = value;
            }

            static int Length(LoopValue input) => 2 * input.Number + 1;

            // Use the planner's one-reader segments. Store only at an
            // observed length, shared value, ordering or failure boundary.
            void Stream(LoopValue last, int target, LoopValue? sum)
            {
                var stages = last.Stages();
                var first = stages[0];
                int count = Demand(first.Args[0]);
                Demand(first.Args[1]);
                int accepted = -1;
                if (!first.Direct && first.Parent == null && first.Filter != null)
                {
                    accepted = next++;
                    Literal(0); Set(accepted);
                }
                else
                {
                    Get(count); Literal(first.Capacity); Fail(Op.Gt, 5);
                }
                if (sum == null)
                {
                    storage.Add(last, storageBytes);
                    storageBytes = checked(storageBytes + last.Capacity * last.Number);
                    Literal(0);
                }
                else Get(Demand(sum.Args[1]));
                Set(target);
                Loop(index, count, () =>
                {
                    if (first.Parent is { } parent) { Access(parent, index, false); Set(item); }
                    int guards = 0;
                    foreach (var stage in stages)
                    {
                        if (stage.Filter is { } test)
                        {
                            Element(test.Args[0]); Element(test.Args[1]);
                            If(test.Op switch
                            {
                                "Less" => Op.Lt, "AtMost" => Op.Lte, "Greater" => Op.Gt,
                                "AtLeast" => Op.Gte, "Same" => Op.Eq, "Different" => Op.Ne,
                                _ => throw new InvalidDataException("GV3010: Unsupported Wasm array filter.")
                            });
                            guards++;
                        }
                        // Count accepted rows here, even if a later stage
                        // discards all of them and the final sum stays zero.
                        if (stage == first && accepted >= 0)
                        {
                            Get(accepted); Literal(first.Capacity); Fail(Op.Gte, 5);
                            Get(accepted); Literal(1); Emit(Op.Add); Set(accepted);
                        }
                        Element(stage.Args[2]); Set(item);
                    }
                    if (sum != null) Add(target, item, target, sum.CheckSum);
                    else
                    {
                        Access(last, target, true);
                        Get(target); Literal(1); Emit(Op.Add); Set(target);
                    }
                    while (guards-- > 0) End();
                });
            }

            // Memory 0 is always caller-visible and read-only during run.
            // Each stored column has a disjoint region in memory 1. Its
            // current count, never a previous invocation, bounds every read.
            void Access(LoopValue column, int row, bool store)
            {
                Get(row); Literal(column.Number); Emit(Op.Mul);
                body.Add(0xa7);
                if (store) Get(item);
                PrivateMemory((store, column.Number) switch
                {
                    (true, 8) => 0x37, (true, 4) => 0x3e, (false, 8) => 0x29, (false, 4) => 0x35,
                    _ => throw new InvalidDataException("GV3010: Unsupported Wasm column width.")
                }, storage[column]);
            }

            // ArrayLoops has proved the element expressions total and
            // every read covered by the iteration count or pair predicate.
            void Element(LoopValue node)
            {
                switch (node.Op)
                {
                    case "Const": Literal(node.Number); break;
                    case "Item": Get(item); break;
                    case "Byte":
                        Get(2 * node.Args[0].Number); Get(index); Emit(Op.Add);
                        body.AddRange([0xa7, 0x31, 0, 0]);
                        break;
                    case "Little": case "Big":
                        for (int i = 0; i < (node.Op == "Big" ? 8 : 1); i++)
                        {
                            if (i > 0) { Literal(8); Emit(Op.Shl); }
                            Get(2 * node.Args[0].Number);
                            Get(index); Literal(3); Emit(Op.Shl); Emit(Op.Add);
                            body.AddRange([0xa7, (byte)(node.Op == "Big" ? 0x31 : 0x29), 0, (byte)i]);
                            if (i > 0) Emit(Op.Or);
                        }
                        break;
                    default:
                        var op = node.Op switch
                        {
                            "Add" => Op.Add, "Mul" => Op.Mul, "BitAnd" => Op.And,
                            "BitOr" => Op.Or, "BitXor" => Op.Xor,
                            _ => throw new InvalidDataException($"GV3010: Unsupported Wasm array element {node.Op}.")
                        };
                        Element(node.Args[0]); Element(node.Args[1]); Emit(op);
                        break;
                }
            }
        }
    }
}
