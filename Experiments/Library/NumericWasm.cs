// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Library.WasmEncoding;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

/// <summary>Import-free WebAssembly with a multi-value (status, payload)
/// result. Numeric tables use private, fixed-size memory. Only an explicit
/// buffer interface exposes memory to the caller.</summary>
public static partial class NumericWasm
{
    public static byte[] Emit(ScalarPlan plan)
    {
        NumericTarget.Validate(plan);
        // Keep the original local fusion scope. Byte-backed loops also have
        // pinned images, so leave their literal conditions intact.
        bool scalarInt = plan.Input == "int" && plan.Output == "int";
        return new Writer(scalarInt, foldBoolean: scalarInt && !plan.HasByteConstants,
            foldBranch: plan.InputLayout != null && !plan.HasByteConstants).Build(plan, null);
    }

    public static byte[] Emit(FrozenReader reader, FrozenTable table, string approvedPin) =>
        EmitFrozen(NumericTarget.FrozenProgram.Bind(reader, table, approvedPin));

    internal static byte[] EmitFrozen(NumericTarget.FrozenProgram program)
    {
        NumericTarget.Validate(program.Plan, program);
        return new Writer().Build(program.Plan, program);
    }

    private sealed partial class Writer(bool fuseLocals = false, bool foldBoolean = false, bool foldBranch = false) : NumericTarget
    {
        private readonly List<byte> body = [];
        private (int Start, int End, int Local)? lastSet;
        private int booleanEnd = -1;
        private int fieldDepth = -1;
        private int comparisonEnd = -1;
        private (int Store, int Load, int End)? reload;
        private int zeroReloadEnd = -1;
        private readonly Dictionary<NumericTable, int> offsets = [];
        private readonly List<byte> data = [];

        internal byte[] Build(ScalarPlan plan, FrozenProgram? program)
        {
            int count = program?.Arguments.Length ?? Inputs(plan).Length;
            LowerWithEdits(plan, program);
            End();
            return Module(count + ExtraParameters, ExtraParameters == 0 ? 0 : MaxBufferPages);
        }

        private byte[] Module(int parameters, int bufferPages, int privatePages = 0)
        {
            List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
            List<byte> signature = [1, 0x60];
            Leb(signature, parameters);
            signature.AddRange(Enumerable.Repeat((byte)0x7e, parameters));
            Leb(signature, ResultCells + 1);
            signature.Add(0x7f);
            signature.AddRange(Enumerable.Repeat((byte)0x7e, ResultCells));
            Section(1, signature);
            Section(3, [1, 0]);
            if (data.Count != 0)
            {
                if (privatePages != 0)
                    throw new InvalidDataException("GV3010: Wasm tables cannot share writable scratch memory.");
                privatePages = 1 + (data.Count - 1) / 65536;
            }
            if (bufferPages != 0 || privatePages != 0)
            {
                List<byte> memory = [(byte)(bufferPages != 0 && privatePages != 0 ? 2 : 1)];
                if (bufferPages != 0)
                {
                    memory.AddRange([1, 1]); // explicit maximum, initially one page
                    Leb(memory, bufferPages);
                }
                if (privatePages != 0)
                {
                    memory.Add(1);
                    Leb(memory, privatePages);
                    Leb(memory, privatePages);
                }
                Section(5, memory);
            }
            List<byte> exports = [(byte)(bufferPages == 0 ? 1 : 2), 3, .. "run"u8, 0, 0];
            if (bufferPages != 0) exports.AddRange([6, .. "memory"u8, 2, 0]);
            Section(7, exports);
            List<byte> code = [1];
            Leb(code, body.Count);
            code.AddRange(body);
            Section(10, code);
            if (data.Count != 0)
            {
                // With a caller window, initialize only the unexported second memory.
                List<byte> segment = bufferPages == 0 ? [1, 0] : [1, 2, 1];
                segment.AddRange([0x41, 0, 0x0b]); // active segment at i32.const 0
                Leb(segment, data.Count);
                Section(11, segment, data);
            }
            return [.. module];

            void Section(byte id, List<byte> contents, List<byte>? payload = null)
            {
                module.Add(id);
                Leb(module, contents.Count + (payload?.Count ?? 0));
                module.AddRange(contents);
                if (payload != null) module.AddRange(payload);
            }
        }

        protected override void Start(int count, int size)
        {
            body.Add(1);
            Leb(body, size - count + (Writes ? 1 : 0));
            body.Add(0x7e);
            inputCells = count;
            scratch = size + ExtraParameters;
            if (Source >= 0) CheckWindow(Source);
            if (Writes) CheckWindow(Destination);
        }

        protected override void Get(int local)
        {
            booleanEnd = -1;
            // local.tee stores and leaves the same value on the stack. The
            // exact end position excludes intervening instructions and blocks.
            if (fuseLocals && lastSet is { } store && store.End == body.Count && store.Local == local)
            {
                body[store.Start] = 0x22;
                lastSet = null; // A second get still needs its own stack value.
                return;
            }
            int start = body.Count;
            LoadLocal(LocalIndex(local));
            if (foldBranch && lastSet is { } saved && saved.End == start && saved.Local == local)
                reload = (saved.Start, start, body.Count);
        }

        // Called only at the exact end of a matched instruction sequence.
        // Retain the store and discard the reload and any matched suffix.
        private void Tee((int Store, int Load, int End) pair)
        {
            body[pair.Store] = 0x22;
            body.RemoveRange(pair.Load, body.Count - pair.Load);
            lastSet = null;
            reload = null;
            comparisonEnd = zeroReloadEnd = -1;
        }

        protected override void Set(int local)
        {
            booleanEnd = -1;
            int start = body.Count;
            StoreLocal(LocalIndex(local));
            lastSet = (start, body.Count, local);
        }

        protected override void Literal(long value)
        {
            int start = body.Count;
            body.Add(0x42);
            Leb(body, value, true);
            if (value == 0 && reload is { } pair && pair.End == start) zeroReloadEnd = body.Count;
            booleanEnd = foldBoolean && value is 0 or 1 ? body.Count : -1;
        }

        protected override void ReadTable(NumericTable table)
        {
            booleanEnd = -1;
            if (!offsets.TryGetValue(table, out int offset))
            {
                offset = data.Count;
                offsets.Add(table, offset);
                data.AddRange(table.ToArray());
            }
            // The planner checked the index before narrowing. Use the load's
            // immediate offset to address the table without a runtime add.
            body.Add(0xa7); // i32.wrap_i64
            if (ExtraParameters != 0) PrivateMemory(0x31, offset);
            else
            {
                body.AddRange([0x31, 0]); // i64.load8_u, align=1
                Leb(body, offset);
            }
        }

        protected override void Emit(Op op)
        {
            // eqz followed by the usual i64 extension flips a known 0 or 1.
            // Both have single-byte immediates. Keeping the same end lets a
            // second adjacent eqz fold too, as in a counted loop's Truth.
            if (op == Op.Eqz && body.Count == booleanEnd)
            {
                body[^1] ^= 1;
                return;
            }
            booleanEnd = -1;
            if (op == Op.ReadSpanByte)
            {
                LoadLocal(Source);
                body.AddRange([0x7c, 0xa7, 0x31, 0, 0]); // add base, wrap, i64.load8_u
                return;
            }
            if (op is Op.DestinationLength or Op.WriteByte or Op.PayloadOverlap or Op.CopyPayload)
            {
                EmitWriterOp(op);
                return;
            }
            // set L, get L, const 0, eq -> tee L, eqz. Both comparisons
            // test all 64 bits and produce the same i32 before extension.
            if (op == Op.Eq && zeroReloadEnd == body.Count && reload is { } pair)
            {
                Tee(pair);
                op = Op.Eqz;
            }
            // A private field can fail inside nested conditionals. Leave
            // only its own void block, keeping the enclosing loop alive.
            if (op == Op.BeginField) { body.AddRange([0x02, 0x40]); fieldDepth = 0; return; }
            if (op == Op.AbortField) { body.Add(0x0c); Leb(body, fieldDepth, false); return; }
            if (op == Op.EndField) { body.Add(0x0b); fieldDepth = -1; return; }
            if (op == Op.Loop) { body.AddRange([0x03, 0x40]); return; } // loop void
            if (op == Op.Repeat)
            {
                body.AddRange([0x50, 0x45, 0x0d, 0x00, 0x0b]); // i64.eqz, i32.eqz, br_if 0, end
                return;
            }
            body.Add(op switch
            {
                Op.PopCount64 => 0x7b, Op.Add => 0x7c, Op.Sub => 0x7d, Op.Mul => 0x7e, Op.Div => 0x7f, Op.Rem => 0x81,
                Op.UnsignedDiv => 0x80, Op.UnsignedRem => 0x82,
                Op.And => 0x83, Op.Or => 0x84, Op.Xor => 0x85, Op.Shl => 0x86,
                Op.Shr => 0x87, Op.Ushr => 0x88, Op.Eqz => 0x50, Op.Eq => 0x51,
                Op.Lt => 0x53, Op.Gt => 0x55, Op.Lte => 0x57, Op.UnsignedLte => 0x58, Op.Gte => 0x59,
                Op.Signed32 => 0xa7, _ => throw new ArgumentOutOfRangeException(nameof(op))
            });
            bool comparison = op is Op.Eq or Op.Eqz or Op.Lt or Op.Gt or Op.Lte or Op.Gte or Op.UnsignedLte;
            if (comparison || op == Op.Signed32) body.Add(0xac); // i64.extend_i32_s
            if (foldBranch && comparison) comparisonEnd = body.Count;
        }

        protected override void If(Op condition)
        {
            if (fieldDepth >= 0) fieldDepth++;
            booleanEnd = -1;
            // A comparison immediately stored and reloaded is exactly 0 or 1.
            // Keep its i64 local for later reads. Only this branch needs i32.
            if (condition == Op.Truth && reload is { } pair &&
                pair.Store == comparisonEnd && pair.End == body.Count)
            {
                Tee(pair);
                body.Add(0xa7); // i32.wrap_i64
            }
            else if (condition == Op.Truth) body.AddRange([0x50, 0x45]); // i64.eqz, i32.eqz
            else body.Add(condition switch
            {
                Op.Eqz => 0x50, Op.Eq => 0x51, Op.Ne => 0x52,
                Op.Lt => 0x53, Op.Gt => 0x55, Op.UnsignedGt => 0x56,
                Op.Lte => 0x57, Op.UnsignedLte => 0x58, Op.Gte => 0x59,
                _ => throw new ArgumentOutOfRangeException(nameof(condition))
            });
            body.AddRange([0x04, 0x40]);
        }
        protected override void Else() { booleanEnd = -1; body.Add(0x05); }
        protected override void End()
        {
            if (fieldDepth > 0) fieldDepth--;
            booleanEnd = -1;
            body.Add(0x0b);
        }
        protected override void Exit(int error, int result = -1)
        {
            body.Add(0x41);
            Leb(body, error, true);
            if (result < 0)
            {
                for (int i = 0; i < ResultCells; i++) Literal(0);
            }
            else Get(result);
            booleanEnd = -1;
            body.Add(0x0f);
        }
    }
}
