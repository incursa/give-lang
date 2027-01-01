// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

// Prove a sum of distinct bits of one loop-invariant word. Enumerate the
// bounded *index domain*, never sample a word. A permutation or a subset
// gives the same reduction with a different mask. Keep unsupported loops.
internal static class PopCountLowering
{
    internal static bool TryMask(Activity call, Activity bound, Activity seed, Activity word, Plan step, out ulong mask)
    {
        mask = 0;
        if (call.Type != "int" || !call.Name.StartsWith("Iterate.", StringComparison.Ordinal) ||
            !call.Inputs.AsSpan().SequenceEqual([bound.Id, seed.Id, word.Id]) ||
            bound is not { Form: Form.Constant, Name: "Const", Type: "int", Literal: > 0 and <= 64 } ||
            seed.Type != "int" || !Integral.Integer(word.Type) ||
            step.Roots is not [var root] || root != step.Result || step.Steps.Length < 4) return false;
        foreach (var s in step.Steps)
            if (s.Activity is not { Guards.IsEmpty: true, After.IsEmpty: true, Effect: Effect.Pure } ||
                s.Previous != null || !s.Predecessors.IsDefaultOrEmpty) return false;

        Activity At(int i) => step.Steps[i - 1].Activity;
        if (At(root) is not { Name: "IterationResult" or "BlockResult", Inputs: [var stop, var next] } ||
            At(stop) is not { Name: "Truth", Inputs: [var flag] } || At(flag) is not { Name: "Const", Literal: 0 } ||
            At(next) is not { Name: "Add", Type: "int", Inputs: [var x, var y] } ||
            (x != 1 && y != 1) ||
            At(x == 1 ? y : x) is not { Name: "CastChecked", Type: "int", Inputs: [var term] } ||
            At(term) is not { Name: "BitAt" or "BitAtEnd", Inputs: [3, var position] } bit ||
            At(1).Form != Form.Argument || At(2).Form != Form.Argument || At(3).Form != Form.Argument)
            return false;

        // Only use index-dependent pure integer expressions. Checked faults,
        // dependencies on the state/word, duplicate positions and early
        // termination all leave the original schedule in place.
        int width = Integral.Width(word.Type);
        // The visit bound limits bit positions, not the size of their
        // expressions. Nested array steps can exceed the standalone profile.
        int length = step.Steps.Length + 1;
        Span<int?> values = step.Steps.Length <= Plan.MaxActivities
            ? stackalloc int?[length] : new int?[length];
        values.Clear();
        for (int i = 0; i < bound.Literal.Value; i++)
        {
            values[2] = i;
            for (int k = 4; k <= position; k++)
            {
                var op = At(k);
                if (op.Type != "int") continue;
                if (op.Name == "Const") values[k] = op.Literal;
                else if (op.Inputs is [var a, var b] && values[a] is int l && values[b] is int r)
                {
                    long n = op.Name switch
                    {
                        "Add" => (long)l + r, "Sub" => (long)l - r, "Mul" => (long)l * r,
                        "BitAnd" => l & r, "BitOr" => l | r, "BitXor" => l ^ r,
                        _ => long.MaxValue
                    };
                    values[k] = n is >= int.MinValue and <= int.MaxValue ? (int)n : null;
                }
                else values[k] = null;
            }
            if (values[position] is not int index) return false;
            long lane = bit.Name == "BitAtEnd" ? (long)width - index : index;
            if (lane < 0 || lane >= width) return false;
            ulong one = 1UL << (int)lane;
            if ((one & mask) != 0) return false;
            mask |= one;
        }
        return true;
    }
}
