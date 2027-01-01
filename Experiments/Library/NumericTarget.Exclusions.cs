// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    private sealed partial class Schedule
    {
        // Only an actual Select arm supplies a fact. Require the same validated
        // signed input slot and width, not a computed value or an interval.
        private (int Slot, string Op, long Limit)? InputTest(int flag)
        {
            var test = At(flag);
            if (!test.After.IsEmpty) return null;
            // Less already produces the integer condition consumed by Select.
            if (test.Name is not ("Flag" or "Less")) return null;
            var comparison = test.Name == "Flag" ? At(test.Inputs[0]) : test;
            if (comparison.Name is not ("Same" or "Different" or "Less" or "AtMost" or "Greater" or "AtLeast") ||
                !comparison.After.IsEmpty || comparison.Inputs is not [var left, var right]) return null;
            // Orient only the exclusion fact. Demand both operands as written.
            string op = comparison.Name;
            if (Fact(left).Closed.HasValue)
            {
                (left, right) = (right, left);
                op = op switch
                {
                    "Less" => "Greater", "Greater" => "Less",
                    "AtMost" => "AtLeast", "AtLeast" => "AtMost",
                    _ => op
                };
            }
            int slot = slots[left];
            if (!direct[left] || slot >= inputs.Length || inputs[slot] is not ("int" or "long") ||
                At(left).Type != inputs[slot] || Fact(right).Closed is not long limit) return null;
            return (slot, op, limit);
        }

        // One word per activity, constant work per emitted site. Record even
        // uncached sites, including those on separate arms. Zero is unseen,
        // MinValue means unconditional, unknown, or more than one prior site.
        private int[]? firstGuard;

        private bool NeedsReadyTest(int id, Path path)
        {
            bool cached = id <= path.RepeatedThrough || path.Possible.Contains(id);
            if (DynamicChecks) return cached;
            firstGuard ??= new int[plan.Body.Steps.Length + 1];
            int prior = firstGuard[id], current = path.InputGuard;
            firstGuard[id] = prior == 0 && current != 0 ? current : int.MinValue;
            if (!cached || prior is 0 or int.MinValue || current == 0) return cached;

            // The sole earlier site must imply equality. Test that exact
            // value against the current arm without shifting either endpoint.
            if (InputTest(Math.Abs(prior)) is not { } before || InputTest(Math.Abs(current)) is not { } now ||
                before.Slot != now.Slot || before.Op != (prior > 0 ? "Same" : "Different")) return true;
            bool taken = now.Op switch
            {
                "Same" => before.Limit == now.Limit,
                "Different" => before.Limit != now.Limit,
                "Less" => before.Limit < now.Limit,
                "AtMost" => before.Limit <= now.Limit,
                "Greater" => before.Limit > now.Limit,
                "AtLeast" => before.Limit >= now.Limit,
                _ => throw new InvalidOperationException()
            };
            return taken == (current > 0);
        }
    }
}
