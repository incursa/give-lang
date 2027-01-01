// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        private sealed record Term(int Id)
        {
            public List<int> Established { get; } = [];
        }

        // A failed left side of && already determines the contract. Emit
        // the failure at that point and keep each right side lazy. Flatten
        // only the verified short-circuit shape, never arbitrary selections.
        private void Require(int predicate, Path path)
        {
            var terms = new List<Term>();
            var split = new HashSet<int>();
            var root = At(predicate);
            if (root.Name == "Flag" && root.After.IsEmpty) Add(root.Inputs[0]);
            else Add(predicate);
            for (int i = 0; i < terms.Count; i++)
            {
                var first = terms[i];
                if (i + 1 < terms.Count && Bounds(first.Id, terms[i + 1].Id) is { } bounds)
                {
                    Count();
                    Demand(bounds.Subject, path);
                    Interval(slots[bounds.Subject], bounds.Min, bounds.Max);
                    path.Conditions.UnionWith(first.Established);
                    i++;
                }
                else
                {
                    Demand(first.Id, path);
                    Get(slots[first.Id]);
                }
                Emit(Op.Eqz); FailIf(4);
                path.Conditions.UnionWith(terms[i].Established);
            }

            void Add(int id)
            {
                var a = At(id);
                if (a.Form == Form.Select && a.After.IsEmpty && !path.Ready.Contains(id) &&
                    At(a.Inputs[0]) is { Name: "Flag", After.IsEmpty: true } test &&
                    test.Inputs[0] == a.Inputs[2] && split.Add(id))
                {
                    Count();
                    Add(a.Inputs[2]);
                    terms[^1].Established.Add(test.Id);
                    Add(a.Inputs[1]);
                }
                else terms.Add(new(id));
            }
        }

        private int intervals;
        private void Interval(int subject, long minimum, long maximum)
        {
            intervals++;
            Get(subject);
            if (minimum != 0) { Literal(minimum); Emit(Op.Sub); }
            Literal(unchecked(maximum - minimum));
            Emit(Op.UnsignedLte);
        }

        private (int Subject, long Min, long Max)? Range(Activity select)
        {
            var flag = At(select.Inputs[0]);
            return flag.Name == "Flag" && flag.Inputs[0] == select.Inputs[2] && flag.After.IsEmpty
                ? Bounds(select.Inputs[2], select.Inputs[1]) : null;
        }

        // Convert two complementary bounds into one unsigned comparison.
        // The first subject can fault and must still run. The other is the
        // same activity or a direct, validated input with no prerequisites.
        private (int Subject, long Min, long Max)? Bounds(int first, int second)
        {
            if (Bound(At(first)) is not { } a || Bound(At(second)) is not { } b ||
                a.Lower == b.Lower || (a.Subject != b.Subject &&
                    (!direct[a.Subject] || !direct[b.Subject] || slots[a.Subject] != slots[b.Subject])))
                return null;
            var (lo, hi) = a.Lower ? (a.Limit, b.Limit) : (b.Limit, a.Limit);
            return lo <= hi ? (a.Subject, lo, hi) : null;
        }

        private (int Subject, bool Lower, long Limit)? Bound(Activity a)
        {
            if (a.Name == "Truth" && a.After.IsEmpty) a = At(a.Inputs[0]);
            if (a.Name is not ("AtMost" or "AtLeast" or "Less" or "Greater") || !a.After.IsEmpty)
                return null;
            int subject = a.Inputs[0];
            bool lower = a.Name is "AtLeast" or "Greater";
            if (Fact(a.Inputs[1]).Closed is not long limit)
            {
                if (Fact(subject).Closed is not long left) return null;
                subject = a.Inputs[1];
                limit = left;
                lower = !lower;
            }
            if (a.Name is "Less" or "Greater")
            {
                if (limit == (lower ? long.MaxValue : long.MinValue)) return null;
                limit += lower ? 1 : -1;
            }
            return (subject, lower, limit);
        }
    }
}
