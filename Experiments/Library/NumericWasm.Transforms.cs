// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Library.WasmEncoding;
using Pixel = Monad.Library.ByteTransform.Expr;

namespace Monad.Library;

public static partial class NumericWasm
{
    private sealed partial class Writer
    {
        private const int MaxBytes = Monad.Runtime.Library.MaxUnits;

        private void ClearPrivate(int bytes)
        {
            body.AddRange([0x41, 0, 0x41, 0, 0x41]);
            Leb(body, bytes, true);
            body.AddRange([0xfc, 0x0b, 1]); // memory.fill in private memory
        }

        private void CheckDestination(int size)
        {
            Get(size); Emit(Op.DestinationLength); Fail(Op.Gt, ShortDestination);
            Get(size); Emit(Op.PayloadOverlap); Fail(Op.Truth, Overlap);
        }

        private void PublishPrivate(int offset, int size)
        {
            LoadLocal(Destination); body.Add(0xa7);
            body.Add(0x41); Leb(body, offset, true);
            Get(size); body.Add(0xa7);
            body.AddRange([0xfc, 0x0a, 0, 1]); // memory.copy from private memory to caller
        }

        internal byte[] Build(ByteTransform plan)
        {
            const int length = 0, index = 1, pixel = 2, left = 3, right = 4, bins = 5, temp = 6, key = 7, saved = 8;
            Start(1, saved + 2 * plan.Scans.Count);
            Get(length); Literal(MaxBytes); Fail(Op.Gt, 5);
            int pages = 1;
            int previous = -1;
            if (plan.Passes.Count == 0) Histogram();
            else
            {
                // A pass reads only its predecessor. Alternate two private
                // regions so that every tap sees the immutable previous row.
                pages = Math.Min(2, plan.Passes.Count) * ((MaxBytes + 65535) / 65536);
                CheckDestination(length);
                foreach (var pass in plan.Passes)
                {
                    int output = previous == 0 ? MaxBytes : 0;
                    Loop(index, length, () =>
                    {
                        Get(index); body.Add(0xa7);
                        Get(index); Literal(pass.Prefix); Emit(Op.Lt);
                        Get(index); Get(length); Literal(pass.Suffix); Emit(Op.Sub); Emit(Op.Gte); Emit(Op.Or);
                        if (pass.Width != 0)
                        {
                            Get(index); Literal(pass.Width); Emit(Op.Rem); Set(temp);
                            Get(temp); Emit(Op.Eqz); Emit(Op.Or);
                            Get(temp); Literal(pass.Width - 1); Emit(Op.Eq); Emit(Op.Or);
                        }
                        Choose(); Literal(0); Else(); Expression(pass.Expression); End();
                        PrivateMemory(0x3c, output);
                    });
                    previous = output;
                }
                PublishPrivate(previous, length);
            }
            Exit(0, length);
            End();
            return Module(4, MaxBufferPages, pages);

            void Address()
            {
                Literal(2); Emit(Op.Shl); body.Add(0xa7);
            }

            void ReadPixel()
            {
                Get(index); Emit(Op.ReadSpanByte); Set(pixel);
            }

            void Histogram()
            {
                const int table = ByteTransform.Keys * sizeof(int);
                ClearPrivate(2 * table);
                Loop(index, length, () =>
                {
                    ReadPixel();
                    // The verifier bounds the key and every intermediate
                    // even when the entire input selects a single bucket.
                    if (plan.Regroup == null) Get(pixel); else Expression(plan.Regroup.Key);
                    Set(key);
                    Get(key); Address();
                    Get(key); Address(); PrivateMemory(0x35, 0);
                    if (plan.Regroup == null) Literal(1); else Expression(plan.Regroup.Weight);
                    Emit(Op.Add); PrivateMemory(0x3e, 0);
                });
                Literal(ByteTransform.Keys); Set(bins);
                int slot = saved;
                foreach (var scan in plan.Scans)
                {
                    // Both next expressions must see the old pair.
                    Expression(scan.Args[0]); Expression(scan.Args[1]); Set(right); Set(left);
                    Loop(index, bins, () =>
                    {
                        Expression(scan.Args[2]); Expression(scan.Args[3]); Set(right); Set(left);
                    });
                    Get(left); Set(slot++);
                    Get(right); Set(slot++);
                }
                // Fill the output lookup lazily in input order. A missing
                // key cannot fault, and the first failing byte wins. Store
                // value + 1 to distinguish a computed zero from a miss.
                Loop(index, length, () =>
                {
                    ReadPixel();
                    Get(pixel); Address(); PrivateMemory(0x35, table); If(Op.Eqz);
                    Expression(plan.Map); Set(temp);
                    Get(temp); Literal(255); Fail(Op.UnsignedGt, 1);
                    Get(pixel); Address(); Get(temp); Literal(1); Emit(Op.Add); PrivateMemory(0x3e, table);
                    End();
                });
                CheckDestination(length);
                Loop(index, length, () =>
                {
                    ReadPixel();
                    Get(pixel); Address(); PrivateMemory(0x35, table);
                    Literal(1); Emit(Op.Sub); Emit(Op.WriteByte);
                });
            }

            // if (result i64) evaluates only the selected expression.
            void Choose() => body.AddRange([0x50, 0x45, 0x04, 0x7e]);

            void Expression(Pixel e)
            {
                switch (e.Op)
                {
                    case "Const": Literal(e.Value); return;
                    case "Index": Get(index); return;
                    case "Pixel": Get(pixel); return;
                    case "Length": Get(length); return;
                    case "A": Get(left); return;
                    case "B": Get(right); return;
                    case "Saved": Get(saved + e.Value); return;
                    case "Frequency": Get(index); Address(); PrivateMemory(0x35, 0); return;
                    case "Popularity": Get(pixel); Address(); PrivateMemory(0x35, 0); return;
                    case "Lookup": Expression(e.Args[0]); Address(); PrivateMemory(0x35, 0); return;
                    case "Select":
                        Expression(e.Args[0]); Choose();
                        Expression(e.Args[1]); Else(); Expression(e.Args[2]); End();
                        return;
                    case "Tap":
                        Get(index); Literal(e.Value); Emit(Op.Add);
                        if (previous < 0) Emit(Op.ReadSpanByte);
                        else { body.Add(0xa7); PrivateMemory(0x31, previous); }
                        return;
                    case "Abs":
                        Expression(e.Args[0]); Set(temp);
                        Get(temp); Literal(0); Emit(Op.Lt); Choose();
                        Literal(0); Get(temp); Emit(Op.Sub); Else(); Get(temp); End();
                        return;
                    case "Min":
                        Expression(e.Args[0]); Set(temp);
                        Get(temp); Literal(e.Args[1].Value); Emit(Op.Gt); Choose();
                        Literal(e.Args[1].Value); Else(); Get(temp); End();
                        return;
                }
                Expression(e.Args[0]);
                Expression(e.Args[1]);
                if (e.Op == "Div")
                {
                    Set(temp); Get(temp); Fail(Op.Eqz, 2); Get(temp);
                }
                Emit(e.Op switch
                {
                    "Add" => Op.Add, "Sub" => Op.Sub, "Mul" => Op.Mul, "Div" => Op.Div,
                    "BitAnd" => Op.And, "BitOr" => Op.Or, "BitXor" => Op.Xor,
                    "Same" or "Different" => Op.Eq, "Less" => Op.Lt, "Greater" => Op.Gt,
                    "AtMost" => Op.Lte, "AtLeast" => Op.Gte,
                    _ => throw new InvalidDataException($"GV3010: Unsupported Wasm transform operation {e.Op}.")
                });
                if (e.Op == "Different") Emit(Op.Eqz);
                // Neighborhood expressions already have a verified 16-bit
                // bound. Pointwise maps can overflow before the final byte.
                if (plan.Passes.Count == 0 && e.Op is "Add" or "Sub" or "Mul" or "Div")
                {
                    Set(temp); Get(temp); Get(temp); Emit(Op.Signed32); Fail(Op.Ne, 1); Get(temp);
                }
            }
        }
    }
}
