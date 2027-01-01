// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using LoopValue = Monad.Library.ArrayLoops.Node;
using Strategy = Monad.Library.ArrayVectorization.Strategy;
using Bytes = System.Runtime.Intrinsics.Vector128<byte>;
using Halves = System.Runtime.Intrinsics.Vector128<ushort>;
using Lanes = System.Runtime.Intrinsics.Vector128<uint>;

namespace Monad.Library;

public static partial class Cil
{
    private sealed partial class ArrayEmitter
    {
        private readonly List<LocalBuilder> buffers = [];

        // Emit references to framework operations only. The host generating
        // the DLL need not support any of the features used at run time.
        private void Call(Type type, string method, params Type[] args) =>
            il.Emit(OpCodes.Call, type.GetMethod(method, args)!);

        private void Vector<T>(string name, params Type[] args) where T : struct
        {
            var method = typeof(Vector128).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == name && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                .Select(m => m.MakeGenericMethod(typeof(T)))
                .Single(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(args));
            il.Emit(OpCodes.Call, method);
        }

        private void Binary<T>(string op) where T : struct =>
            Vector<T>(op switch
            {
                "BitAnd" => nameof(Vector128.BitwiseAnd), "BitOr" => nameof(Vector128.BitwiseOr),
                "BitXor" => nameof(Vector128.Xor), "Add" => nameof(Vector128.Add),
                "Mul" => nameof(Vector128.Multiply), _ => throw new InvalidDataException("Unexpected vector operation.")
            }, typeof(Vector128<T>), typeof(Vector128<T>));

        private void VectorPrefix(LoopValue column, LoopValue contribution, LocalBuilder count, LocalBuilder sum,
            bool range = false, LocalBuilder? accepted = null)
        {
            var paths = plans[column].Strategies;
            if (paths.Length == 0) return;
            bool words = column.Number == 8;
            var done = il.DefineLabel();
            Call(typeof(Vector128), "get_IsHardwareAccelerated");
            il.Emit(OpCodes.Brfalse, done);
            if (words)
            {
                il.Emit(OpCodes.Ldsfld, typeof(BitConverter).GetField(nameof(BitConverter.IsLittleEndian))!);
                il.Emit(OpCodes.Brfalse, done);
            }
            foreach (var path in paths)
            {
                var skip = il.DefineLabel();
                var t = path.Target;
                Type? guard = t.Profile switch
                {
                    CpuProfile.Portable => null,
                    CpuProfile.Arm64 => typeof(ArmBase.Arm64),
                    CpuProfile.Arm64AdvSimd => typeof(AdvSimd.Arm64),
                    CpuProfile.X64 => typeof(X86Base.X64),
                    CpuProfile.X64Ssse3 => typeof(Ssse3.X64),
                    _ => throw new InvalidDataException("Unknown CPU profile.")
                };
                if (guard != null)
                {
                    Call(guard, "get_IsSupported");
                    il.Emit(OpCodes.Brfalse, skip);
                }
                Get(count);
                if (range) { Get(index); il.Emit(OpCodes.Sub); }
                Number(t.MinimumBytes / (words ? 8 : 1));
                il.Emit(OpCodes.Blt, skip);
                var acc = il.DeclareLocal(typeof(Lanes));
                var end = il.DeclareLocal(typeof(int));
                Call(typeof(Lanes), "get_Zero"); Set(acc);
                LocalBuilder? kept = null;
                if (accepted != null)
                {
                    kept = il.DeclareLocal(typeof(Lanes));
                    Call(typeof(Lanes), "get_Zero"); Set(kept);
                }
                // The stride is a power of two. Only load complete groups,
                // then resume the original scalar loop at the first tail item.
                Get(count); Number(-path.ItemsPerBlock); il.Emit(OpCodes.And); Set(end);
                var again = il.DefineLabel();
                il.MarkLabel(again);
                if (words) WordBlock(column.Args[2], contribution.Mask, path, acc);
                else ByteBlock(column, acc, kept);
                Get(index); Number(path.ItemsPerBlock); il.Emit(OpCodes.Add); Set(index);
                Get(index); Get(end); il.Emit(OpCodes.Blt, again);
                Get(sum); Get(acc); Vector<uint>(nameof(Vector128.Sum), typeof(Lanes));
                il.Emit(OpCodes.Add); Set(sum);
                if (kept != null)
                {
                    Get(kept); Vector<uint>(nameof(Vector128.Sum), typeof(Lanes)); Set(accepted!);
                }
                il.Emit(OpCodes.Br, done);
                il.MarkLabel(skip);
            }
            il.MarkLabel(done);
        }

        private void LoadBlock(LoopValue input, bool words, int offset, LocalBuilder? origin = null)
        {
            // The bound proof covers this exact buffer, including a paired
            // input's length precondition. Never use a reloaded outer slot.
            Input(input.Number);
            il.Emit(OpCodes.Call, typeof(MemoryMarshal).GetMethods().Single(m =>
                m.Name == nameof(MemoryMarshal.GetArrayDataReference) && m.IsGenericMethodDefinition)
                .MakeGenericMethod(typeof(byte)));
            Get(index);
            if (origin != null) { Get(origin); il.Emit(OpCodes.Sub); }
            if (words) { Number(3); il.Emit(OpCodes.Shl); }
            if (offset != 0) { Number(offset); il.Emit(OpCodes.Add); }
            il.Emit(OpCodes.Conv_U);
            Vector<byte>(nameof(Vector128.LoadUnsafe), typeof(byte).MakeByRefType(), typeof(nuint));
        }

        private void BytePattern(ulong lo, ulong hi)
        {
            il.Emit(OpCodes.Ldc_I8, unchecked((long)lo));
            il.Emit(OpCodes.Ldc_I8, unchecked((long)hi));
            Call(typeof(Vector128), nameof(Vector128.Create), typeof(ulong), typeof(ulong));
            Vector<ulong>(nameof(Vector128.AsByte), typeof(Vector128<ulong>));
        }

        // Both the byte swap and the nibble lookup supply indices in 0..15.
        // In that domain PSHUFB agrees with the portable shuffle exactly.
        private void ShuffleBytes(CpuProfile profile) =>
            Call(profile == CpuProfile.X64Ssse3 ? typeof(Ssse3) : typeof(Vector128),
                nameof(Vector128.Shuffle), typeof(Bytes), typeof(Bytes));

        private void WordElement(LoopValue n, int offset, CpuProfile profile)
        {
            if (n.Op is "Little" or "Big")
            {
                LoadBlock(n.Args[0], true, offset);
                if (n.Op == "Big")
                {
                    if (profile == CpuProfile.Arm64AdvSimd)
                    {
                        Vector<byte>(nameof(Vector128.AsUInt64), typeof(Bytes));
                        Call(typeof(AdvSimd), nameof(AdvSimd.ReverseElement8), typeof(Vector128<ulong>));
                        Vector<ulong>(nameof(Vector128.AsByte), typeof(Vector128<ulong>));
                    }
                    else
                    {
                        BytePattern(0x0001020304050607, 0x08090a0b0c0d0e0f);
                        ShuffleBytes(profile);
                    }
                }
                return;
            }
            WordElement(n.Args[0], offset, profile);
            WordElement(n.Args[1], offset, profile);
            Binary<byte>(n.Op);
        }

        private void WordBlock(LoopValue element, ulong mask, Strategy path, LocalBuilder acc)
        {
            var profile = path.Target.Profile;
            Get(acc);
            for (int i = 0; i < path.Target.WordVectors; i++)
            {
                WordElement(element, i * 16, profile);
                if (mask != ulong.MaxValue) { BytePattern(mask, mask); Binary<byte>("BitAnd"); }
                if (profile == CpuProfile.Arm64AdvSimd) Call(typeof(AdvSimd), nameof(AdvSimd.PopCount), typeof(Bytes));
                else NibbleCount(profile);
                if (i > 0) Binary<byte>("Add");
            }
            if (profile == CpuProfile.Arm64AdvSimd)
            {
                Call(typeof(AdvSimd), nameof(AdvSimd.AddPairwiseWidening), typeof(Bytes));
                Call(typeof(AdvSimd), nameof(AdvSimd.AddPairwiseWideningAndAdd), typeof(Lanes), typeof(Halves));
            }
            else if (profile == CpuProfile.X64Ssse3)
            {
                // SSSE3 includes SSE2. SAD against zero sums each eight-byte
                // half into a zero-extended lane (at most 8 * 8 * 8 = 512).
                Call(typeof(Bytes), "get_Zero");
                Call(typeof(Sse2), nameof(Sse2.SumAbsoluteDifferences), typeof(Bytes), typeof(Bytes));
                Vector<ushort>(nameof(Vector128.AsUInt32), typeof(Halves));
                Binary<uint>("Add");
            }
            else
            {
                FoldHalves<byte, ushort>();
                FoldHalves<ushort, uint>();
                Binary<uint>("Add");
            }
            Set(acc);
        }

        private void NibbleCount(CpuProfile profile)
        {
            var bytes = il.DeclareLocal(typeof(Bytes));
            Set(bytes);
            for (int half = 0; half < 2; half++)
            {
                // Table[k] is the population of the four-bit value k.
                BytePattern(0x0302020102010100, 0x0403030203020201);
                Get(bytes);
                if (half != 0)
                {
                    Vector<byte>(nameof(Vector128.AsUInt16), typeof(Bytes));
                    Number(4);
                    Call(typeof(Vector128), nameof(Vector128.ShiftRightLogical), typeof(Halves), typeof(int));
                    Vector<ushort>(nameof(Vector128.AsByte), typeof(Halves));
                }
                Number(15); Call(typeof(Vector128), nameof(Vector128.Create), typeof(byte));
                Binary<byte>("BitAnd");
                ShuffleBytes(profile);
            }
            Binary<byte>("Add");
        }

        private void FoldHalves<T, TWide>() where T : struct where TWide : struct
        {
            var vector = typeof(Vector128<T>);
            var v = il.DeclareLocal(vector);
            Set(v); Get(v); Call(typeof(Vector128), nameof(Vector128.WidenLower), vector);
            Get(v); Call(typeof(Vector128), nameof(Vector128.WidenUpper), vector);
            Binary<TWide>("Add");
        }

        private void ByteBlock(LoopValue column, LocalBuilder acc, LocalBuilder? kept)
        {
            // Reuse each 16-byte load for four groups of widened int lanes.
            var loaded = new Dictionary<int, LocalBuilder>();
            var stages = column.Stages();
            LocalBuilder? previous = null;
            void EmitGroup(LoopValue n, int group)
            {
                if (n.Op == "Const")
                {
                    Number(n.Number); Call(typeof(Vector128), nameof(Vector128.Create), typeof(uint));
                }
                else if (n.Op == "Item") Get(previous!);
                else if (n.Op == "Byte")
                {
                    int key = n.Args[0].Number;
                    if (!loaded.TryGetValue(key, out var data))
                    {
                        data = loaded[key] = il.DeclareLocal(typeof(Bytes));
                        LoadBlock(n.Args[0], false, 0); Set(data);
                    }
                    Get(data);
                    Call(typeof(Vector128), group < 2 ? "WidenLower" : "WidenUpper", typeof(Bytes));
                    Call(typeof(Vector128), group % 2 == 0 ? "WidenLower" : "WidenUpper", typeof(Halves));
                }
                else
                {
                    EmitGroup(n.Args[0], group); EmitGroup(n.Args[1], group);
                    Binary<uint>(n.Op);
                }
            }
            Get(acc);
            for (int group = 0; group < 4; group++)
            {
                LocalBuilder? mask = null;
                foreach (var stage in stages)
                {
                    if (stage.Filter is { } test)
                    {
                        EmitGroup(test.Args[0], group); EmitGroup(test.Args[1], group);
                        Vector<uint>(test.Op switch
                        {
                            "Less" => nameof(Vector128.LessThan), "Greater" => nameof(Vector128.GreaterThan),
                            "AtMost" => nameof(Vector128.LessThanOrEqual), "AtLeast" => nameof(Vector128.GreaterThanOrEqual),
                            "Same" or "Different" => nameof(Vector128.Equals),
                            _ => throw new InvalidDataException("GV3010: unknown vector filter.")
                        }, typeof(Lanes), typeof(Lanes));
                        if (test.Op == "Different") Vector<uint>(nameof(Vector128.OnesComplement), typeof(Lanes));
                        if (mask != null) { Get(mask); Binary<uint>("BitAnd"); }
                        mask ??= il.DeclareLocal(typeof(Lanes));
                        Set(mask);
                        // All-ones for each accepted lane. Count the first
                        // append before intersecting with subsequent filters.
                        if (kept != null && stage == stages[0])
                        {
                            Get(kept); Get(mask);
                            Vector<uint>(nameof(Vector128.Subtract), typeof(Lanes), typeof(Lanes));
                            Set(kept);
                        }
                    }
                    EmitGroup(stage.Args[2], group);
                    if (stage != column)
                    {
                        previous ??= il.DeclareLocal(typeof(Lanes));
                        Set(previous);
                    }
                }
                if (mask != null) { Get(mask); Binary<uint>("BitAnd"); }
                Binary<uint>("Add");
            }
            Set(acc);
        }
    }
}
