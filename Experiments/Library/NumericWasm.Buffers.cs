// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class NumericWasm
{
    /// <summary>Emit run with depth-first i64 input cells, expanding a
    /// borrowed bytes field to (offset, length), then destination offset
    /// and capacity. Returns (i32 status, i64 written). Keep the input
    /// stable during the call. Failure leaves all memory unchanged.</summary>
    public static byte[] EmitWriter(ScalarPlan plan)
    {
        NumericTarget.Validate(plan, writer: true);
        return new Writer { Writes = true, Source = NumericTarget.Payload(plan)?.Offset ?? -1 }.Build(plan, null);
    }

    private sealed partial class Writer
    {
        // Leave room for two disjoint maximum-size windows. The caller
        // can grow memory from one page before invoking run.
        private const int MaxBufferPages = (2 * Monad.Runtime.Library.MaxUnits + 65535) / 65536;
        internal int Source { get; init; } = -1;
        internal bool Writes { get; init; }
        private int inputCells, scratch;
        private int ExtraParameters => (Source >= 0 ? 1 : 0) + (Writes ? 2 : 0);
        private int Destination => inputCells + (Source >= 0 ? 1 : 0);

        // The shared schedule sees the borrowed length at the original
        // leaf position. Only the Wasm calling convention adds addresses.
        private int LocalIndex(int cell) => cell + (Source >= 0 && cell >= Source ? 1 : 0) +
            (Writes && cell >= inputCells ? 2 : 0);

        private void LoadLocal(int index)
        {
            body.Add(0x20);
            Leb(body, index);
        }

        private void StoreLocal(int index)
        {
            body.Add(0x21);
            Leb(body, index);
        }

        private void CheckWindow(int offset)
        {
            void MemoryBytes()
            {
                body.AddRange([0x3f, 0, 0xad]); // memory.size, i64.extend_i32_u
                Literal(16);
                Emit(Op.Shl);
            }

            // Check each full-width operand before addition or narrowing.
            // An empty slice may start exactly one byte past the last byte.
            LoadLocal(offset);
            MemoryBytes();
            If(Op.UnsignedGt); Exit(5); End();
            LoadLocal(offset + 1);
            MemoryBytes();
            LoadLocal(offset);
            Emit(Op.Sub);
            If(Op.UnsignedGt); Exit(5); End();
        }

        private void EmitWriterOp(Op op)
        {
            if (op == Op.DestinationLength)
            {
                LoadLocal(Destination + 1);
                return;
            }

            StoreLocal(scratch);
            if (op == Op.PayloadOverlap)
            {
                // Only the selected prefix is written. Empty windows never
                // overlap, even if one starts inside the other.
                LoadLocal(scratch); Literal(0); Emit(Op.Gt);
                LoadLocal(Source + 1); Literal(0); Emit(Op.Gt); Emit(Op.And);
                LoadLocal(Source);
                LoadLocal(Destination); LoadLocal(scratch); Emit(Op.Add);
                Emit(Op.Lt); Emit(Op.And);
                LoadLocal(Destination);
                LoadLocal(Source); LoadLocal(Source + 1); Emit(Op.Add);
                Emit(Op.Lt); Emit(Op.And);
                return;
            }

            // The schedule has settled every fault, the total length,
            // capacity and overlap before the first write. Advance only
            // the local copy of the caller's destination offset.
            LoadLocal(Destination);
            body.Add(0xa7);
            if (op == Op.CopyPayload)
            {
                LoadLocal(Source); body.Add(0xa7);
                LoadLocal(scratch); body.Add(0xa7);
                body.AddRange([0xfc, 0x0a, 0, 0]); // memory.copy
                LoadLocal(Destination);
                LoadLocal(scratch);
            }
            else
            {
                LoadLocal(scratch);
                body.AddRange([0x3c, 0, 0]); // i64.store8
                LoadLocal(Destination);
                Literal(1);
            }
            Emit(Op.Add);
            StoreLocal(Destination);
        }
    }
}
