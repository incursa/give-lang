// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Reflection;
using System.Reflection.Emit;
using static System.Reflection.Emit.OpCodes;

namespace Monad.Library;

public static partial class Cil
{
    // Only already-proved, total, single-use chains reach this planner.
    // ByteGraph splits a chain at a shared result or a host join.
    private sealed class StencilFusion
    {
        // Target about 32 KiB per range plus margins. This is a
        // working-set bound, independent of a particular CPU's cache.
        internal int Tile => Buffers == 0 ? 0 : 32768 / Buffers;
        internal sealed class Stage(Stencil first)
        {
            internal readonly Stencil First = first;
            internal readonly List<Stencil> Maps = [];
            internal int Left, Right;
        }

        internal readonly List<Stage> Stages = [];
        internal int Buffers => Math.Min(2, Stages.Count-1);
        internal int Scratch => Buffers == 0 ? 0 : Tile + Stages[0].Left + Stages[0].Right;

        internal static StencilFusion? Plan(List<Stencil> passes)
        {
            if (passes.Count < 2) return null;
            // A trace still needs the original worker. Bound the amount of
            // arithmetic we duplicate into its untraced alternative. Large
            // gathers also pay to recompute expensive samples at each tile.
            int budget = 384;
            bool Fits(ByteTransform.Expr expr) => --budget >= 0 && expr.Args.All(Fits);
            if (!passes.All(p => Fits(p.Expression))) return null;
            var plan = new StencilFusion();
            var stages = plan.Stages;
            static bool SameDomain(Stencil a, Stencil b) =>
                a.Prefix == b.Prefix && a.Suffix == b.Suffix && a.Width == b.Width;
            foreach (var pass in passes)
            {
                // Identical guards ensure a skipped producer is also skipped by
                // its consumer. Otherwise the latter might map zero to nonzero.
                if (stages.Count != 0 && pass.Offsets is [0] && SameDomain(stages[^1].First,pass))
                    stages[^1].Maps.Add(pass);
                else
                    stages.Add(new Stage(pass));
            }
            // Work backwards from a disjoint output tile. Include the extra
            // inputs needed by all remaining passes, including one-sided taps.
            for (int i = stages.Count-1; i > 0; i--)
            {
                var child = stages[i];
                var taps = child.First.Offsets;
                var parent = stages[i-1];
                parent.Left = child.Left + Math.Max(0,-taps[0]);
                parent.Right = child.Right + Math.Max(0,taps[^1]);
                if (parent.Left + parent.Right > plan.Tile/4) return null;
            }
            return plan;
        }
    }

    private sealed partial class ArrayEmitter
    {
        private void FusedWorker(StreamFields fields, FieldInfo degree, StencilFusion plan)
        {
            LocalBuilder Local(Type t) => il.DeclareLocal(t);
            void Field(FieldInfo f) { il.Emit(Ldarg_0); il.Emit(Ldfld,f); }
            var input = Local(typeof(byte[]));
            var output = Local(typeof(byte[]));
            var length = Local(typeof(int));
            var start = Local(typeof(int));
            var limit = Local(typeof(int));
            var end = Local(typeof(int));
            var origin = Local(typeof(int));
            Field(fields.Source); Set(input);
            Field(fields.Output); Set(output);
            Get(input); il.Emit(Ldlen); il.Emit(Conv_I4); Set(length);
            void Boundary(bool last)
            {
                Get(length); il.Emit(Ldarg_1);
                if (last) { Number(1); il.Emit(OpCodes.Add); }
                il.Emit(Mul); Field(degree); il.Emit(Div);
            }
            Boundary(false); Set(start);
            Boundary(true); Set(limit);
            var scratch = new LocalBuilder[plan.Buffers];
            if (scratch.Length > 0) il.BeginExceptionBlock();
            for (int i = 0; i < scratch.Length; i++)
            {
                scratch[i] = Local(typeof(byte[]));
                Call(typeof(ArrayPool<byte>),"get_Shared");
                Number(plan.Scratch);
                il.Emit(Callvirt,typeof(ArrayPool<byte>).GetMethod("Rent")!);
                Set(scratch[i]);
            }

            // With one intermediate it survives until the next tile.
            // Slide a full vector or more of shared data down to offset
            // zero. The first tile of each independent range starts fresh.
            int overlap = plan.Scratch - plan.Tile;
            var carry = scratch.Length == 1 && overlap >= 16 ? Local(typeof(int)) : null;
            var tile = il.DefineLabel();
            il.MarkLabel(tile);
            if (scratch.Length == 0) { Get(limit); Set(end); }
            else
            {
                Get(start); Number(plan.Tile); il.Emit(OpCodes.Add); Get(limit);
                Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int)); Set(end);
                if (carry != null)
                {
                    var initial = il.DefineLabel();
                    Get(carry); il.Emit(Brfalse,initial);
                    // On later tiles start >= Tile >= Left. Source and
                    // destination use different global origins on this move.
                    Get(scratch[0]); Get(start); Number(plan.Stages[0].Left); il.Emit(Sub);
                    Get(origin); il.Emit(Sub);
                    Get(scratch[0]); Number(0); Get(carry);
                    Call(typeof(Array),nameof(Array.Copy),typeof(Array),typeof(int),typeof(Array),typeof(int),typeof(int));
                    il.MarkLabel(initial);
                }
                Get(start); Number(plan.Stages[0].Left); il.Emit(Sub); Number(0);
                Call(typeof(Math),nameof(Math.Max),typeof(int),typeof(int)); Set(origin);
            }

            // Use global coordinates for guards and row arithmetic. Every
            // scratch access subtracts the same origin. The backward bounds
            // imply 0 <= address-origin < Tile+Left+Right, including SIMD tails.
            for (int i = 0; i < plan.Stages.Count; i++)
            {
                var stage = plan.Stages[i];
                var pass = stage.First;
                var src = i == 0 ? input : scratch[(i-1)%scratch.Length];
                var dst = i+1 == plan.Stages.Count ? output : scratch[i%scratch.Length];
                if (dst != output && (pass.Width != 0 || pass.Prefix != 0 || pass.Suffix != 0))
                {
                    // Unwritten margins are real zero results. Scratch may
                    // contain bytes from a different pass or an earlier tile.
                    Get(dst);
                    if (carry == null) { Number(0); Number(plan.Scratch); }
                    else { Get(carry); Number(plan.Scratch); Get(carry); il.Emit(Sub); }
                    Call(typeof(Array),nameof(Array.Clear),typeof(Array),typeof(int),typeof(int));
                }
                var stop = Local(typeof(int));
                Get(start); Number(stage.Left); il.Emit(Sub);
                if (carry != null && i == 0) { Get(carry); il.Emit(OpCodes.Add); }
                Number(pass.Prefix);
                Call(typeof(Math),nameof(Math.Max),typeof(int),typeof(int)); Set(index);
                Get(end); Number(stage.Right); il.Emit(OpCodes.Add);
                Get(length); Number(pass.Suffix); il.Emit(Sub);
                Call(typeof(Math),nameof(Math.Min),typeof(int),typeof(int)); Set(stop);
                var done = il.DefineLabel();
                Interior(pass,src,dst,stop,done,stage.Maps,src == input ? null : origin,dst == output ? null : origin);
                il.MarkLabel(done);
            }
            if (scratch.Length != 0)
            {
                if (carry != null) { Number(overlap); Set(carry); }
                Get(end); Set(start);
                Get(start); Get(limit); il.Emit(Blt,tile);
                il.BeginFinallyBlock();
                foreach (var buffer in scratch)
                {
                    var skip = il.DefineLabel();
                    Get(buffer); il.Emit(Brfalse,skip);
                    Call(typeof(ArrayPool<byte>),"get_Shared");
                    Get(buffer); Number(1);
                    il.Emit(Callvirt,typeof(ArrayPool<byte>).GetMethod("Return")!);
                    il.MarkLabel(skip);
                }
                il.EndExceptionBlock();
            }
            il.Emit(Ret);
        }
    }
}
