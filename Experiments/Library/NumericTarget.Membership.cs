// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    protected virtual bool UseMembership => false;

    private sealed partial class Schedule
    {
        // Match contiguous groups of short-circuit equalities only after demand,
        // caching and fault exits are scheduled. Each arm either forwards true
        // or compares the same immutable input against a literal. The reads
        // include returns, so intermediate values cannot escape the chain.
        private (int Input, long Mask, int Result, int Length)? Membership(
            ReadOnlySpan<Instruction> code, int[] reads, int[] writes)
        {
            // Only adjacent loads of an immutable input and a literal commute.
            static (long Input, long Literal)? Pair(Instruction a, Instruction b) => (a.Code, b.Code) switch
            {
                (Op.Load, Op.Constant) => (a.Value, b.Value),
                (Op.Constant, Op.Load) => (b.Value, a.Value),
                _ => null
            };

            if (code is not [var left, var right, { Code: Op.Eq }, { Code: Op.Store, Value: var initial }, ..] ||
                Pair(left, right) is not (var input, var first) ||
                input >= inputs.Length || inputs[(int)input] is not ("int" or "long") || writes[input] != 0 ||
                first is < 0 or > 63 || writes[initial] != 1) return null;

            long mask = 1L << (int)first;
            int count = 1, length = 4;
            bool nested = false;
            long result = initial;
            if (!Group(code, ref result) || count < 4) return null;
            // Do not restart inside a rejected group and fold only a suffix.
            if (nested && code[length..] is [
                { Code: Op.Load, Value: var copy }, { Code: Op.Store }, { Code: Op.End }, ..] &&
                copy == result) return null;
            return ((int)input, mask, (int)result, length);

            // Each descent consumes one more distinct literal before recursion.
            // At most 16 leaves, 15 joins and 14 nested result copies, with no
            // backtracking. Only the outer result may have other consumers.
            bool Group(ReadOnlySpan<Instruction> stream, ref long current)
            {
                while (stream[length..] is [
                    { Code: Op.Load, Value: var test }, { Code: Op.If, Value: (long)Op.Truth },
                    { Code: Op.Load, Value: var prior }, { Code: Op.Store, Value: var next }, { Code: Op.Else },
                    var a, var b, { Code: Op.Eq }, { Code: Op.Store, Value: var alternative }, ..] &&
                    Pair(a, b) is (var subject, var literal))
                {
                    if (count == 16 || test != current || prior != current || reads[current] != 2 ||
                        subject != input || writes[next] != 2 || literal is < 0 or > 63) return false;
                    long bit = 1L << (int)literal;
                    if ((mask & bit) != 0) return false;
                    mask |= bit;
                    count++;
                    length += 9;

                    // A leaf stores directly into the join. A nested group
                    // must forward its sole result to that same join.
                    if (alternative != next)
                    {
                        nested = true;
                        long inner = alternative;
                        if (writes[alternative] != 1 || reads[alternative] != 2 ||
                            !Group(stream, ref inner) || reads[inner] != 1 ||
                            stream[length..] is not [{ Code: Op.Load, Value: var value },
                                { Code: Op.Store, Value: var dest }, ..] ||
                            value != inner || dest != next) return false;
                        length += 2;
                    }
                    if (length == stream.Length || stream[length].Code != Op.End) return false;
                    length++;
                    current = next;
                }
                return true;
            }
        }
    }
}
