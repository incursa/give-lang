// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Computation;

public sealed partial class ScalarProof
{
    /// <summary>Facts at the point where a checked scalar instruction executes.
    /// Closed is a successfully evaluated constant tree, excluding guards.
    /// A singleton Result alone says nothing about faults or prerequisites.</summary>
    public readonly record struct NumericFact(Interval Left, Interval Right, Interval Result,
        bool RightNonzero, long? Closed);

    private readonly NumericFact[]? numeric;
    public NumericFact? NumericAt(int slot) => numeric?[slot];

    // A lazy contract establishes its predicate before its payload runs,
    // even when the payload was declared first. Propagate toward producers in
    // reverse topological order. Every incoming edge must agree. Include guards,
    // earlier computations in After and the contract's own predicate, so no
    // proof assumes the truth of a test still waiting for this value.
    private static ImmutableArray<int>[] DemandConditions(Plan body)
    {
        var at = new ImmutableArray<int>[body.Steps.Length + 1];
        foreach (int root in body.Roots) at[root] = [];
        for (int id = body.Steps.Length; id > 0; id--)
        {
            var conditions = at[id];
            if (conditions.IsDefault) continue;
            var a = body.Steps[id - 1].Activity;
            foreach (int guard in a.Guards) Visit(Math.Abs(guard), conditions);
            foreach (int edge in a.After) Visit(edge, conditions);
            for (int i = 0; i < a.Inputs.Length; i++)
            {
                var incoming = conditions;
                if (i > 0 && (a.Name == "Require" || a.Form == Form.Select))
                {
                    int predicate = i == 1 ? a.Inputs[0] : -a.Inputs[0];
                    if (incoming.Length < 32 && !incoming.Contains(predicate)) incoming = incoming.Add(predicate);
                }
                Visit(a.Inputs[i], incoming);
            }
        }
        return at;

        void Visit(int id, ImmutableArray<int> incoming)
        {
            var previous = at[id];
            if (previous.IsDefault || incoming.IsEmpty) at[id] = incoming;
            else if (previous != incoming && !previous.IsEmpty)
                at[id] = previous.RemoveAll(p => !incoming.Contains(p));
        }
    }

    private static long? FoldClosed(Activity a, NumericFact[] facts)
    {
        if (!a.After.IsEmpty) return null;
        if (a.Form == Form.Constant) return a.Literal;
        if (a.Inputs.Length is < 1 or > 2 || facts[a.Inputs[0]].Closed is not long x) return null;
        long y = 0;
        if (a.Inputs.Length > 1)
        {
            if (facts[a.Inputs[1]].Closed is not long right) return null;
            y = right;
        }
        try
        {
            return a.Name switch
            {
                "Not" => x == 0 ? 1 : 0,
                "Flag" or "Truth" => x != 0 ? 1 : 0,
                "Same" => x == y ? 1 : 0,
                "Different" => x != y ? 1 : 0,
                "Greater" => x > y ? 1 : 0,
                "AtMost" => x <= y ? 1 : 0,
                "AtLeast" => x >= y ? 1 : 0,
                "Copy" => x,
                "Widen" or "Narrow" or "Const64" or "Nonzero" or "Less" or
                "Add" or "Sub" or "Mul" or "Div" or "Mod" or "BitAnd" or "BitOr" or "BitXor" or
                "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight" =>
                    CheckedInteger.Apply(a.Name, a.Type, x, y),
                _ => null
            };
        }
        catch (Exception error) when (error is ArithmeticException or ArgumentOutOfRangeException)
        {
            // Leave a failing constant expression at its original demand site.
            return null;
        }
    }

    // Quotients are monotone on each side of zero. Evaluate the corners
    // there in a wider type, including MinValue / -1. The bounds describe
    // successful results only. Check elimination requires separate evidence.
    private static Interval Division(Interval x, Interval y, Interval width, bool remainder)
    {
        if (y == default) return width;
        if (remainder)
        {
            if (x.Min == x.Max && y.Min == y.Max)
                return Interval.Point(y.Min == -1 ? 0 : x.Min % y.Min);
            long limit = (long)(Int128.Max(Int128.Abs(y.Min), Int128.Abs(y.Max)) - 1);
            return new(Math.Max(Math.Min(x.Min, 0), -limit), Math.Min(Math.Max(x.Max, 0), limit));
        }
        Int128 lo = Int128.MaxValue, hi = Int128.MinValue;
        void Include(long divisor)
        {
            Int128 left = (Int128)x.Min / divisor, right = (Int128)x.Max / divisor;
            lo = Int128.Min(lo, Int128.Min(left, right));
            hi = Int128.Max(hi, Int128.Max(left, right));
        }
        if (y.Min < 0) { Include(y.Min); Include(Math.Min(y.Max, -1)); }
        if (y.Max > 0) { Include(Math.Max(y.Min, 1)); Include(y.Max); }
        lo = Int128.Max(lo, width.Min);
        hi = Int128.Min(hi, width.Max);
        return lo <= hi ? new((long)lo, (long)hi) : width;
    }
}
