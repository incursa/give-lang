// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Intrinsics;
using Expr = Monad.Library.ByteTransform.Expr;
using Bytes = System.Runtime.Intrinsics.Vector128<byte>;
using Signed = System.Runtime.Intrinsics.Vector128<short>;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    private sealed partial class ArrayEmitter
    {
        private void NeighborhoodWorker(StreamFields fields, FieldInfo degree, FieldInfo phase, List<Stencil> passes, MethodBuilder? fused)
        {
            void Field(FieldInfo f) { il.Emit(Ldarg_0); il.Emit(Ldfld,f); }
            if (fused != null)
            {
                var ordinary = il.DefineLabel();
                Field(phase); Number(0); il.Emit(Bge,ordinary);
                il.Emit(Ldarg_0); il.Emit(Ldarg_1); il.Emit(OpCodes.Call,fused); il.Emit(Ret);
                il.MarkLabel(ordinary);
            }
            void Trace() => Field(fields.Trace);
            void Slot() { Field(phase); Number(MaxWorkers); il.Emit(Mul); il.Emit(Ldarg_1); il.Emit(OpCodes.Add); }
            Stamp(Trace,Slot,0); Stamp(Trace,Slot,1);
            var input = il.DeclareLocal(typeof(byte[]));
            var output = il.DeclareLocal(typeof(byte[]));
            var length = il.DeclareLocal(typeof(int));
            Field(fields.Source); Set(input);
            Field(fields.Output); Set(output);
            Get(input); il.Emit(Ldlen); il.Emit(Conv_I4); Set(length);
            void Boundary(bool end)
            {
                Get(length); il.Emit(Ldarg_1);
                if (end) { Number(1); il.Emit(OpCodes.Add); }
                il.Emit(Mul); Field(degree); il.Emit(Div);
            }
            var finished = il.DefineLabel();
            for (int k = 0; k < passes.Count; ++k)
            {
                var next = il.DefineLabel();
                if (k+1 < passes.Count) { Field(phase); Number(k); il.Emit(Bne_Un,next); }
                var pass = passes[k];
                // Only write the interior of the fresh zeroed destination.
                // Workers can start or stop partway through a scanline.
                var stop = il.DeclareLocal(typeof(int));
                Boundary(false); Number(pass.Prefix);
                Call(typeof(Math),nameof(Math.Max),typeof(int),typeof(int)); Set(index);
                Boundary(true); Get(length); Number(pass.Suffix); il.Emit(Sub);
                Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int)); Set(stop);
                Interior(pass,input,output,stop,finished,null,null,null);
                il.MarkLabel(next);
            }
            il.MarkLabel(finished);
            Stamp(Trace,Slot,2); il.Emit(Ret);
        }

        private void Interior(Stencil pass, LocalBuilder input, LocalBuilder output, LocalBuilder stop, Label done,
            List<Stencil>? maps, LocalBuilder? readOrigin, LocalBuilder? writeOrigin)
        {
            var rowEnd = il.DeclareLocal(typeof(int));
            var row = il.DefineLabel();
            il.MarkLabel(row); Get(index); Get(stop); il.Emit(Bge,done);
            if (pass.Width > 0)
            {
                Get(index); Number(pass.Width); il.Emit(Rem); Set(item);
                Get(index); Number(pass.Width-1); il.Emit(OpCodes.Add); Get(item); il.Emit(Sub);
                Get(stop); Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int)); Set(rowEnd);
                Get(index); Get(item); Number(0); il.Emit(Ceq); il.Emit(OpCodes.Add); Set(index);
            }
            else { Get(stop); Set(rowEnd); }
            PixelRange(pass,input,output,rowEnd,maps,readOrigin,writeOrigin);
            // Skip the right-hand border at an actual row end. If the
            // range ended earlier there are no remaining owned pixels.
            Get(index); Number(1); il.Emit(OpCodes.Add); Set(index);
            il.Emit(Br,row);
        }

        private void PixelRange(Stencil pass, LocalBuilder input, LocalBuilder output, LocalBuilder end,
            List<Stencil>? maps, LocalBuilder? readOrigin, LocalBuilder? writeOrigin)
        {
            void Address(LocalBuilder? origin)
            {
                Get(index);
                if (origin != null) { Get(origin); il.Emit(Sub); }
            }
            LocalBuilder? prior = null;
            // One safe load per distinct offset, reused across both
            // signed 16-bit halves. Stencil.Prove bounds every node.
            var samples = pass.Offsets.ToDictionary(i=>i, _=>il.DeclareLocal(typeof(Bytes)));
            void Pixel(Expr e,int half)
            {
                bool simd = half >= 0;
                switch (e.Op)
                {
                    case "Const":
                        Number(e.Value);
                        if (simd) Call(typeof(Vector128),nameof(Vector128.Create),typeof(short));
                        return;
                    case "Tap":
                        if (prior != null) { Get(prior); return; }
                        if (simd)
                        {
                            Get(samples[e.Value]);
                            Call(typeof(Vector128),half == 0 ? "WidenLower" : "WidenUpper",typeof(Bytes));
                            Vector<ushort>(nameof(Vector128.AsInt16),typeof(Vector128<ushort>));
                        }
                        else
                        {
                            Get(input); Address(readOrigin); Number(e.Value); il.Emit(OpCodes.Add); il.Emit(Ldelem_U1);
                        }
                        return;
                }
                Pixel(e.Args[0],half);
                if (e.Op=="Abs")
                {
                    if (simd) Vector<short>(nameof(Vector128.Abs),typeof(Signed));
                    else Call(typeof(Math),nameof(Math.Abs),typeof(int));
                    return;
                }
                if (e.Op=="Div")
                {
                    Number(System.Numerics.BitOperations.Log2((uint)e.Args[1].Value));
                    if (simd) Call(typeof(Vector128),nameof(Vector128.ShiftRightArithmetic),typeof(Signed),typeof(int));
                    else il.Emit(Shr);
                    return;
                }
                Pixel(e.Args[1],half);
                if (simd)
                {
                    if (e.Op is "Sub" or "Min")
                        Vector<short>(e.Op=="Sub" ? "Subtract" : "Min",typeof(Signed),typeof(Signed));
                    else Binary<short>(e.Op);
                }
                else if (e.Op=="Min") Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int));
                else il.Emit(e.Op switch { "Add"=>OpCodes.Add, "Sub"=>Sub, "Mul"=>Mul, _=>throw new InvalidDataException(e.Op) });
            }
            void Pipeline(int half)
            {
                prior = null;
                Pixel(pass.Expression,half);
                if (maps is not { Count: > 0 }) return;
                // The proof for each original stage guarantees a byte result.
                // Keep each rounded value in a local, even for repeated taps.
                prior = il.DeclareLocal(half < 0 ? typeof(int) : typeof(Signed));
                foreach (var map in maps)
                {
                    Set(prior);
                    Pixel(map.Expression,half);
                }
            }
            var tail = il.DefineLabel(); var block = il.DefineLabel();
            Call(typeof(Vector128),"get_IsHardwareAccelerated"); il.Emit(Brfalse,tail);
            il.MarkLabel(block);
            Get(index); Number(16); il.Emit(OpCodes.Add); Get(end); il.Emit(Bgt,tail);
            int buffer = buffers.Count;
            buffers.Add(input);
            foreach (var offset in pass.Offsets)
            {
                LoadBlock(new("Input",[],buffer),false,offset,readOrigin);
                Set(samples[offset]);
            }
            for (int h=0;h<2;h++)
            {
                Pipeline(h);
                Vector<short>(nameof(Vector128.AsUInt16),typeof(Signed));
            }
            Call(typeof(Vector128),nameof(Vector128.Narrow),typeof(Vector128<ushort>),typeof(Vector128<ushort>));
            Get(output); Address(writeOrigin); il.Emit(Ldelema,typeof(byte));
            Vector<byte>(nameof(Vector128.StoreUnsafe),typeof(Bytes),typeof(byte).MakeByRefType());
            Get(index); Number(16); il.Emit(OpCodes.Add); Set(index);
            il.Emit(Br,block);
            il.MarkLabel(tail);
            Loop(end,()=>{ Get(output); Address(writeOrigin); Pipeline(-1); il.Emit(Stelem_I1); },true);
        }
    }
}
