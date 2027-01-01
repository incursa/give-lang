// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

// Recognize the checked byte pack, including its precondition, byte order and
// high-bit reinterpretation. Never grant an intrinsic based on a library name.
internal sealed partial class ArrayLoops
{
    internal sealed class Rows(Plan plan)
    {
        internal int Count => plan.Steps.Length;
        internal Activity this[int n] => plan.Steps[n - 1].Activity;

        internal bool Is(int n, string name, ReadOnlySpan<int> inputs, int? literal = null,
            int guard = 0, int after = 0)
        {
            var a = this[n];
            return a.Name == name && a.Literal == literal && a.Inputs.AsSpan().SequenceEqual(inputs) &&
                (guard == 0 ? a.Guards.IsEmpty : a.Guards is [var g] && g == guard) &&
                (after == 0 ? a.After.IsEmpty : a.After is [var d] && d == after);
        }
    }

    // The short-circuit prefix proves equal lengths and a whole number of
    // words. The failed first comparison never forces the second expression.
    private static bool Paired(Rows p) =>
        p.Count > 14 && p[1].Form == Form.Argument && p[2].Form == Form.Argument &&
        p[p.Count].After is [14] && p.Is(3, "ByteCount", [1]) && p.Is(4, "ByteCount", [2]) &&
        p.Is(5, "Same", [3, 4]) && p.Is(6, "Flag", [5]) &&
        p.Is(7, "ByteCount", [1], guard: 6) && p.Is(8, "Const", [], 8, 6) &&
        p.Is(9, "Mod", [7, 8], guard: 6) && p.Is(10, "Const", [], 0, 6) &&
        p.Is(11, "Same", [9, 10], guard: 6) && p.Is(12, "Select", [6, 11, 5]) &&
        p.Is(13, "Flag", [12]) && p.Is(14, "Require", [13, 13]);

    private bool WordReader(Rows p, out bool big) => WordReader(functions, p, out big);

    internal static bool WordReader(Dictionary<string, Plan> functions, Rows p, out bool big)
    {
        big = false;
        if (p.Count != 4 || !Call(functions, p, 3, [1, 2], out var read) || !Call(functions, p, 4, [3], out var cast) ||
            cast.Count != 10 || cast[1].Type != "long" || cast[4].Type != "bit" ||
            cast[6].Type != "ulong" || !cast.Is(2, "Const", [], 1) || !cast.Is(3, "Const", [], 0) ||
            !cast.Is(4, "CastChecked", [3]) || !cast.Is(5, "WithBitEnd", [1, 2, 4]) ||
            !cast.Is(6, "CastChecked", [5]) || !cast.Is(7, "Const", [], 1) ||
            !cast.Is(8, "Const", [], 1) || !cast.Is(9, "BitAtEnd", [1, 8]) ||
            !cast.Is(10, "WithBitEnd", [6, 7, 9]) ||
            read.Count != 6 || !read.Is(3, "Const", [], 8) ||
            !(read.Is(4, "Const", [], 1) || read.Is(4, "Const", [], 0)) ||
            !read.Is(5, "Truth", [4]) || !Call(functions, read, 6, [1, 2, 3, 5], out var w) ||
            w.Count != 17 || w[16].Type != "long" || !w.Is(5, "Const", [], 0) || !w.Is(6, "AtLeast", [2, 5]) ||
            !w.Is(7, "Flag", [6]) || !w.Is(8, "ByteCount", [1], guard: 7) ||
            !w.Is(9, "Sub", [8, 3], guard: 7) || !w.Is(10, "AtMost", [2, 9], guard: 7) ||
            !w.Is(11, "Select", [7, 10, 6]) || !w.Is(12, "Flag", [11]) ||
            !w.Is(13, "Require", [12, 12]) || !w.Is(14, "Const", [], 0, after: 13) ||
            !w.Is(15, "Widen", [14], after: 13) || !w.Is(17, "Copy", [16], after: 13) ||
            !w[16].Name.StartsWith("Iterate.", StringComparison.Ordinal) ||
            !w.Is(16, w[16].Name, [3, 15, 4, 3, 1, 2], after: 13)) return false;
        var s = new Rows(functions[w[16].Name[8..]]);
        big = read[4].Literal == 0;
        return s.Count == 24 && s.Is(7, "Flag", [3]) && s.Is(8, "Sub", [4, 2], guard: -7) &&
            s.Is(9, "Const", [], 1, -7) && s.Is(10, "Sub", [8, 9], guard: -7) &&
            s.Is(11, "Select", [7, 2, 10]) && s.Is(12, "Const", [], 0) &&
            s.Is(13, "Truth", [12]) && s.Is(14, "Add", [6, 2]) && s.Is(15, "Const", [], 0) &&
            s.Is(16, "Const", [], 1) && s.Is(17, "Slice", [5, 14, 16]) &&
            s.Is(18, "ByteAt", [17, 15]) && s.Is(19, "Widen", [18]) &&
            s.Is(20, "Const", [], 8) && s.Is(21, "Mul", [11, 20]) &&
            s.Is(22, "Shl", [19, 21]) && s.Is(23, "BitOr", [1, 22]) &&
            s.Is(24, "IterationResult", [13, 23]);
    }

    private static bool Call(Dictionary<string, Plan> functions, Rows p, int i, ReadOnlySpan<int> args, out Rows body)
    {
        body = p;
        var op = p[i].Name;
        if (!op.StartsWith("call.", StringComparison.Ordinal) || !p.Is(i, op, args)) return false;
        body = new Rows(functions[op[5..]]);
        return true;
    }
}
