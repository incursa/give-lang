// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

internal static class SafetyIntervals
{
    internal sealed class Unknown(string reason) : Exception(reason);
    internal sealed class Split(int input, int boundary) : Exception
    {
        public int Input => input;
        public int Boundary => boundary;
    }
    internal sealed class Fault(int slot, ScalarFailure failure) : Exception
    {
        public int Slot => slot;
        public ScalarFailure Failure => failure;
    }

    // When Input >= 0 this value equals the incoming coordinate plus Offset.
    internal readonly record struct Value(int Low, int High, int Input = -1, long Offset = 0)
    {
        public bool Exact => Low == High;
        public bool Contains(int n) => Low <= n && n <= High;
        public SafetyRange Bounds => new(Low, High);
        public Split Cut(long pivot) => Input < 0 ? new(-1, 0) : new(Input, checked((int)(pivot - Offset)));
        public static Value Point(int n) => new(n, n);
    }

    internal static void Partition(Stack<ImmutableArray<SafetyRange>> pending, ImmutableArray<SafetyRange> box, Split cut)
    {
        static long Width(SafetyRange range) => (long)range.High - range.Low;
        // Replace the parent by disjoint, exhaustive nonempty parts.
        // Restart from main so the caller's decisions are rechecked.
        int axis = cut.Input;
        if (axis < 0)
        {
            for (int i = 0; i < box.Length; i++)
                if (axis < 0 || Width(box[i]) > Width(box[axis])) axis = i;
        }
        if (axis < 0 || Width(box[axis]) == 0) throw new Unknown("Unresolved predicate.");
        var bounds = box[axis];
        int pivot = cut.Input < 0 ? (int)(bounds.Low + Width(bounds) / 2) : cut.Boundary;
        if (pivot < bounds.Low || pivot > bounds.High) throw new Unknown("Unresolved split.");
        if (bounds.High > pivot) pending.Push(box.SetItem(axis, new(pivot + 1, bounds.High)));
        if (bounds.Low < pivot) pending.Push(box.SetItem(axis, new(bounds.Low, pivot - 1)));
        pending.Push(box.SetItem(axis, new(pivot, pivot)));
    }

    internal static bool Truth(Value x)
    {
        if (!x.Contains(0)) return true;
        if (x.Exact) return false;
        throw x.Cut(0);
    }

    internal static Value Bit(bool value) => Value.Point(value ? 1 : 0);

    internal static Value Binary(Activity a, Value x, Value y, bool useInputAliases)
    {
        if (a.Name == "Div")
        {
            if (!Truth(y)) throw new Fault(a.Id, ScalarFailure.DivisionByZero);
            if (x.Contains(int.MinValue) && y.Contains(-1))
            {
                if (!y.Exact) throw y.Cut(-1);
                if (!x.Exact) throw x.Cut(int.MinValue);
                throw new Fault(a.Id, ScalarFailure.Overflow);
            }
            // Fixed-sign denominators. Truncation preserves the enclosure.
            int ll = x.Low / y.Low, lh = x.Low / y.High, hl = x.High / y.Low, hh = x.High / y.High;
            return new(Math.Min(Math.Min(ll, lh), Math.Min(hl, hh)), Math.Max(Math.Max(ll, lh), Math.Max(hl, hh)));
        }
        if (a.Name is "Add" or "Sub")
        {
            long lo = a.Name == "Add" ? (long)x.Low + y.Low : (long)x.Low - y.High;
            long hi = a.Name == "Add" ? (long)x.High + y.High : (long)x.High - y.Low;
            if (lo > int.MaxValue || hi < int.MinValue) throw new Fault(a.Id, ScalarFailure.Overflow);
            // Invert a constant shift to cut the responsible coordinate.
            // A translated endpoint can be outside int, so keep it widened.
            if (x.Input >= 0 && y.Exact)
            {
                long shift = a.Name == "Add" ? y.Low : -(long)y.Low;
                if (lo < int.MinValue) throw x.Cut(int.MinValue - shift);
                if (hi > int.MaxValue) throw x.Cut(int.MaxValue - shift);
                return new((int)lo, (int)hi, x.Input, x.Offset + shift);
            }
            if (lo < int.MinValue || hi > int.MaxValue) throw new Split(-1, 0);
            return new((int)lo, (int)hi);
        }
        bool sameAxis = useInputAliases && x.Input >= 0 && x.Input == y.Input;
        int order = a.Inputs[0] == a.Inputs[1] ? 0 : sameAxis ? x.Offset.CompareTo(y.Offset) :
            x.High < y.Low ? -1 : x.Low > y.High ? 1 :
            x.Exact && y.Exact ? 0 : throw (y.Exact ? x.Cut(y.Low) :
                x.Exact ? y.Cut(x.Low) : new Split(-1, 0));
        return Bit(a.Name switch
        {
            "Same" => order == 0, "Different" => order != 0,
            "Less" => order < 0, "Greater" => order > 0,
            "AtLeast" => order >= 0, "AtMost" => order <= 0,
            _ => throw new Unknown("Unsupported comparison.")
        });
    }
}
