// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using Monad.Computation;

namespace Monad.Library;

public static partial class Cil
{
    // Consume one group per visit. The last permitted group must fit the
    // remaining bits, so a shift never wraps and a continuation cannot escape.
    private static void EmitDecoder(ILGenerator il, RecordApi api, VarIntLowering.Decoder decoder)
    {
        var span = typeof(ReadOnlySpan<byte>);
        var length = il.DeclareLocal(typeof(int));
        var pos = il.DeclareLocal(typeof(int));
        var shift = il.DeclareLocal(typeof(int));
        var octet = il.DeclareLocal(typeof(int));
        var fields = new List<LocalBuilder>();
        var limit = il.DefineLabel();
        var empty = il.DefineLabel();
        var invalid = il.DefineLabel();
        il.Emit(OpCodes.Ldarga_S, (byte)0);
        il.Emit(OpCodes.Call, span.GetProperty("Length")!.GetMethod!);
        il.Emit(OpCodes.Stloc, length);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Ldc_I4, Monad.Runtime.Library.MaxUnits);
        il.Emit(OpCodes.Bgt, limit);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, pos);

        void Read()
        {
            il.Emit(OpCodes.Ldloc, pos);
            il.Emit(OpCodes.Ldloc, length);
            il.Emit(OpCodes.Bge_Un, fields.Count == 0 && decoder.Tag ? empty : invalid);
            il.Emit(OpCodes.Ldarga_S, (byte)0);
            il.Emit(OpCodes.Ldloc, pos);
            il.Emit(OpCodes.Call, span.GetProperty("Item")!.GetMethod!);
            il.Emit(OpCodes.Ldind_U1);
            il.Emit(OpCodes.Stloc, octet);
            il.Emit(OpCodes.Ldloc, pos);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, pos);
        }
        void Append(LocalBuilder source)
        {
            var value = il.DeclareLocal(typeof(long));
            il.Emit(OpCodes.Ldloc, source);
            il.Emit(OpCodes.Conv_U8);
            il.Emit(OpCodes.Stloc, value);
            fields.Add(value);
        }
        if (decoder.Tag) { Read(); Append(octet); }
        foreach (var narrow in decoder.Narrow)
        {
            var value = il.DeclareLocal(typeof(long));
            fields.Add(value);
            var loop = il.DefineLabel();
            var accumulate = il.DefineLabel();
            var more = il.DefineLabel();
            var done = il.DefineLabel();
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, shift);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Stloc, value);
            il.MarkLabel(loop);
            Read();
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Ldc_I4, narrow ? 28 : 63);
            il.Emit(OpCodes.Bne_Un, accumulate);
            il.Emit(OpCodes.Ldloc, octet);
            il.Emit(OpCodes.Ldc_I4, narrow ? 15 : 1);
            il.Emit(OpCodes.Bgt_Un, invalid);
            il.MarkLabel(accumulate);
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Ldloc, octet);
            il.Emit(OpCodes.Ldc_I4, 127);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Conv_U8);
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, value);
            il.Emit(OpCodes.Ldloc, octet);
            il.Emit(OpCodes.Ldc_I4, 128);
            il.Emit(OpCodes.Bge_Un, more);
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Brfalse, done);
            il.Emit(OpCodes.Ldloc, octet);
            il.Emit(OpCodes.Brtrue, done);
            il.Emit(OpCodes.Br, invalid);
            il.MarkLabel(more);
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Ldc_I4_7);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, shift);
            il.Emit(OpCodes.Br, loop);
            il.MarkLabel(done);
        }
        Append(pos);
        api.Publish(il, fields.ToArray(), Enumerable.Range(0, fields.Count).ToArray());
        void Fail(Label label, int status)
        {
            il.MarkLabel(label);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Initobj, api.Output);
            il.Emit(OpCodes.Ldc_I4, status);
            il.Emit(OpCodes.Ret);
        }
        if (decoder.Tag) Fail(empty, 3);
        Fail(invalid, 4);
        Fail(limit, 5);
    }

    private sealed partial class NumericCil
    {
        internal void EmitEncoder(ScalarPlan plan, VarIntLowering.Piece[] pieces)
        {
            var values = Inputs(plan).Select(_ => il.DeclareLocal(typeof(long))).ToArray();
            records!.LoadInputs(il, values);
            var total = il.DeclareLocal(typeof(int));
            var rest = il.DeclareLocal(typeof(long));
            var limit = il.DefineLabel();
            var range = il.DefineLabel();
            var capacity = il.DefineLabel();
            var overlap = il.DefineLabel();
            var payload = records.Payload;
            if (payload != null)
            {
                il.Emit(OpCodes.Ldloc, values[payload.Offset]);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldc_I4, Monad.Runtime.Library.MaxUnits);
                il.Emit(OpCodes.Bgt, limit);
            }
            // Preflight all selected stores. ceil(bitLength(v | 1)/7) also
            // covers the one-byte zero. Only the actual prefix must be disjoint.
            foreach (var piece in pieces.Where(p => p.Kind == VarIntLowering.Kind.Byte))
            {
                il.Emit(OpCodes.Ldloc, values[piece.Input]);
                il.Emit(OpCodes.Ldc_I4, 255);
                il.Emit(OpCodes.Conv_U8);
                il.Emit(OpCodes.Bgt_Un, range);
            }
            il.Emit(OpCodes.Ldc_I4, pieces.Count(p => p.Kind == VarIntLowering.Kind.Byte));
            foreach (var piece in pieces.Where(p => p.Kind != VarIntLowering.Kind.Byte))
            {
                il.Emit(OpCodes.Ldloc, values[piece.Input]);
                if (piece.Kind == VarIntLowering.Kind.Word)
                {
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Conv_U8);
                    il.Emit(OpCodes.Or);
                    il.Emit(OpCodes.Call, typeof(System.Numerics.BitOperations).GetMethod(
                        "LeadingZeroCount", [typeof(ulong)])!);
                    // x = highest set bit in [0,63]. For x = 7q + r,
                    // 37x = 256q + 3q + 37r and 3q + 37r < 256.
                    // Hence 1 + (37x >> 8) is exact across all widths.
                    il.Emit(OpCodes.Neg);
                    il.Emit(OpCodes.Ldc_I4, 63);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4, 37);
                    il.Emit(OpCodes.Mul);
                    il.Emit(OpCodes.Ldc_I4_8);
                    il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                }
                else il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Add);
            }
            il.Emit(OpCodes.Stloc, total);
            if (payload != null)
            {
                il.Emit(OpCodes.Ldloc, total);
                il.Emit(OpCodes.Ldc_I4, Monad.Runtime.Library.MaxUnits);
                il.Emit(OpCodes.Bgt, limit);
            }
            il.Emit(OpCodes.Ldloc, total);
            il.Emit(OpCodes.Conv_I8);
            EmitWriterOp(Op.DestinationLength);
            il.Emit(OpCodes.Bgt, capacity);
            if (payload != null)
            {
                il.Emit(OpCodes.Ldloc, total);
                EmitPayload(Op.PayloadOverlap);
                il.Emit(OpCodes.Brtrue, overlap);
            }
            // All error exits precede the first store, even in IL order.
            var write = il.DefineLabel();
            il.Emit(OpCodes.Br, write);
            void Count() => il.Emit(OpCodes.Ldarg_S, (byte)(records.Destination + 1));
            void Fail(Label label, int status)
            {
                il.MarkLabel(label);
                Count();
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stind_I4);
                il.Emit(OpCodes.Ldc_I4, status);
                il.Emit(OpCodes.Ret);
            }
            Fail(capacity, ShortDestination);
            if (pieces.Any(p => p.Kind == VarIntLowering.Kind.Byte)) Fail(range, 1);
            if (payload != null) { Fail(limit, 5); Fail(overlap, Overlap); }
            il.MarkLabel(write);
            foreach (var piece in pieces)
            {
                il.Emit(OpCodes.Ldloc, values[piece.Input]);
                if (piece.Kind == VarIntLowering.Kind.Payload) EmitPayload(Op.CopyPayload);
                else if (piece.Kind == VarIntLowering.Kind.Byte) EmitWriterOp(Op.WriteByte);
                else
                {
                    var loop = il.DefineLabel();
                    var last = il.DefineLabel();
                    il.Emit(OpCodes.Stloc, rest);
                    il.MarkLabel(loop);
                    il.Emit(OpCodes.Ldloc, rest);
                    il.Emit(OpCodes.Ldc_I4, 128);
                    il.Emit(OpCodes.Conv_U8);
                    il.Emit(OpCodes.Blt_Un, last);
                    il.Emit(OpCodes.Ldloc, rest);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Ldc_I4, 128);
                    il.Emit(OpCodes.Or);
                    EmitWriterOp(Op.WriteByte);
                    il.Emit(OpCodes.Ldloc, rest);
                    il.Emit(OpCodes.Ldc_I4_7);
                    il.Emit(OpCodes.Shr_Un);
                    il.Emit(OpCodes.Stloc, rest);
                    il.Emit(OpCodes.Br, loop);
                    il.MarkLabel(last);
                    il.Emit(OpCodes.Ldloc, rest);
                    EmitWriterOp(Op.WriteByte);
                }
            }
            Count();
            il.Emit(OpCodes.Ldloc, total);
            il.Emit(OpCodes.Stind_I4);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        }
    }
}
