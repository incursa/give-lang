// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static (int Runs, int Hits, int Cross) PairRates(ScalarPlan program, PairEvidence evidence)
    {
        var a = Rates(program, evidence.Lanes[0]);
        var b = Rates(program, evidence.Lanes[1]);
        return (a.Runs + b.Runs, a.Hits + b.Hits, a.Cross + b.Cross);
    }

    private static void RoomyBudget(string text, ScalarPlan source, ScalarPlan plan, Func<string, ScalarPlan> link,
        byte[] am, byte[] pm, bool named)
    {
        const int limit = 30_601;
        string label = named ? "named" : "Fare";
        var mixed = Limited(limit, am, pm);
        var tight = new PairEvidence();
        var exact = Limited(limit - 1, am, pm);
        Check((int)ScalarRunner.RunPairChecked(plan, exact, 2, tight) == 500 &&
            tight.DeltaBound == null && tight.InlineReason != null && tight.Lanes[1].ByCaller.Count == 0 &&
            PairRates(plan, tight) == (1, 8, named ? 0 : 1), label + " exact threshold");
        Console.WriteLine($"  roomy {label}, budget {limit - 1}, ceiling 2, ordered, one division -> 500");
        var one = new PairEvidence();
        Check((int)ScalarRunner.RunPairChecked(plan, mixed, 1, one) == 500 &&
            one.StateEdge != null && one.InlineReason != null && one.DeltaBound == null &&
            one.Lanes[1].ByCaller.Count == 0 && PairRates(plan, one) == (1, 8, named ? 0 : 1),
            label + " one worker");
        Console.WriteLine($"  roomy {label}, budget {limit}, ceiling 1, ordered, one division -> 500");
        SpendingObserver(plan, mixed, 500, [6, 6]);
        var observerError = new DivideByZeroException();
        int opened = 0;
        var watched = new PairEvidence();
        try
        {
            ScalarRunner.RunPairChecked(plan, mixed, 2, watched, options: new(observe: e =>
            {
                if (e.Phase == IterationPhase.Open) opened++;
                if (e.Phase == IterationPhase.Visit && e.Visits == 3) throw observerError;
            }));
            throw new Exception("missed observer fault");
        }
        catch (DivideByZeroException e) when (ReferenceEquals(e, observerError)) { }
        Check(opened == 1 && watched.DeltaBound == null && watched.Lanes[1].ByCaller.Count == 0,
            "observer failure must precede the second loop");

        foreach (int first in new[] { 0, 1 })
        {
            var p = first == 0 ? source : plan;
            var seen = Gated("roomy " + label, p, mixed, 2, 500, first: first, meet: 3, rates: false,
                inspect: (lane, e) =>
                {
                    if (e.Phase == IterationPhase.Visit && e.Visits <= 2)
                        Check(Rates(p, lane) == (0, 0, 0), "division before first demand");
                });
            Check(seen.DeltaBound == new DeltaLimit(91_800, 3) && seen.StateEdge != null &&
                PairRates(p, seen) == (1, 8, 1) && Rates(p, seen.Lanes[first]).Runs == 1, "shared rate owner");
            Charges(p, seen, [6, 6], [4, 5], [4, 5]);
            Console.WriteLine($"    bound {seen.DeltaBound!.Value.Numerator} / {seen.DeltaBound.Value.Denominator} < {limit}, 12 visits, 9 prices accepted, " +
                $"one division by loop {first}, 1 sibling hit, 7 local hits");
        }

        var original = Gated("roomy original", plan, Limited(100_000, am, pm), 2, 500, rates: false, meet: 3);
        Charges(plan, original, [6, 6], [4, 5]);
        var negative = Gated("roomy negative", plan, Limited(limit, am, pm, -30, 3), 2, -500,
            first: 1, meet: 3, rates: false);
        Charges(plan, negative, [6, 6], [4, 5]);
        var dormant = Gated("roomy skipped", plan, Limited(limit, [0, 255, 4], [255, 2]), 2, 0,
            rates: false, meet: 1);
        Charges(plan, dormant, [2, 1], [0, 0]);
        var partial = Gated("roomy early stop", plan, Limited(limit, [2, 255, 4], [0, 1, 255, 9]), 2, 30,
            rates: false, meet: 1);
        Charges(plan, partial, [2, 3], [1, 1]);
        var onlyRight = Gated("roomy late demand", plan, Limited(limit, [255, 3], [0, 2]), 2, 20,
            rates: false, meet: 1);
        Charges(plan, onlyRight, [1, 2], [0, 1]);
        foreach (int meet in new[] { 1, 3 })
        {
            var canceled = Gated("roomy canceled", plan, mixed, 2, 500, cancel: true, rates: false, meet: meet);
            Charges(plan, canceled, [meet - 1, meet - 1], [meet / 3, meet / 3]);
        }
        // A changed divisor needs a new admission decision after cancellation.
        var revised = new PairEvidence();
        Check((int)ScalarRunner.RunPairChecked(plan, Limited(limit, am, pm, 30, 2), 2, revised) == 750 &&
            revised.DeltaBound == null && revised.InlineReason != null && revised.Lanes[1].ByCaller.Count == 0 &&
            PairRates(plan, revised).Runs == 1, "smaller divisor raises the bound to 45900");
        Charges(plan, Gated("roomy fresh", plan, Limited(100_000, am, pm, 30, 2), 2, 750,
            rates: false, meet: 3), [6, 6], [4, 5]);
        RoomyControls(text, link, mixed, named);
    }

    private static void RoomyControls(string text, Func<string, ScalarPlan> link, PublishedRecord mixed, bool named)
    {
        string price = named ? "rate * quantity" : "Fare(day.cost, day.rides, quantity)";
        // A different bound and term shape. Both step bodies have a
        // second addition, and each proposed term still has one demand.
        var adjusted = link(text.Replace(price, "day.cost / day.rides + quantity")
            .Replace("var rate = day.cost / day.rides;", ""));
        var proof = Gated("roomy adjusted", adjusted, mixed, 2, 140, rates: false, first: 1, meet: 3);
        Check(proof.DeltaBound == new DeltaLimit(9540, 3) && PairRates(adjusted, proof) == (1, 8, 1), "adjusted bound");

        void Ordered(string before, string after, object expected, PublishedRecord? sample = null, int opened = 2)
        {
            var variant = link(text.Replace(before, after));
            var input = sample ?? mixed;
            var observation = new PairEvidence();
            object reference = Outcome(() => ScalarRunner.RunChecked(variant, input));
            object value = Outcome(() => ScalarRunner.RunPairChecked(variant, input, 2, observation));
            Check(reference.Equals(expected) && value.Equals(expected) && observation.DeltaBound == null &&
                observation.InlineReason != null && observation.Lanes[1].ByCaller.Count == 0 &&
                observation.Lanes[0].ByCaller.Count == opened, $"unsafe translation {after}: {reference}, {value}");
        }

        // The added quantity has no divisor. Scaling the whole expression
        // by three would incorrectly let this case run as two deltas.
        Ordered(price, "day.cost / day.rides + quantity", 140,
            Limited(3180, [0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]));
        Ordered(price, "day.cost / (day.rides - 1) * quantity", 750);
        Ordered(price, "day.cost / (day.rides - 1) * quantity", DivisionByZero,
            Limited(30_601, [1], [2], 30, 1), 1);
        Ordered(price, "day.cost / quantity", 45, Limited(30_601, [1], [2]));
        // Later division cannot undo an earlier checked multiplication.
        Ordered(price, "(day.cost * quantity) / day.rides", Overflow,
            Limited(30_601, [2], [1], int.MaxValue, int.MaxValue), 1);
        Ordered(price, "(day.cost * quantity) / day.rides", 1,
            Limited(30_601, [0, 255, 2], [1], int.MaxValue, int.MaxValue));
        Ordered(price, "(day.cost / day.rides) / day.rides * quantity", 0,
            Limited(30_601, [1], [2], 30, 50_000));

        Ordered("public int main", "public serial int main", 500);
        Ordered("var spent = 0;", "var spent = 1;", 501);
        Ordered("spent >= day.spendingLimit) { return", "spent >= day.cost) { return", 210, opened: 1);
        Ordered("spent >= day.spendingLimit) { break", "spent >= day.cost) { break", 30);
        Ordered("day.spendingLimit - spent", "day.cost - spent", 30);
        Ordered("charge > day.spendingLimit - spent", "charge < day.spendingLimit - spent", 0);
        Ordered("quantity == 255", "spent == day.cost", 30);
        Ordered("quantity == 255", "1 / (quantity - 255) == 42", 500);
        Ordered("quantity == 255", "1 / (quantity - 255) == 42", DivisionByZero,
            Limited(100_000, [255], [3]), 1);
        Ordered("spent + charge", "spent + (charge + 2147483647)", Overflow, opened: 1);
        Ordered("spent + charge", "spent + (charge + 2147483647)", Overflow,
            Limited(100_000, [0, 255], [1]));
        Ordered("spent + charge", "spent + (charge + 2147483647)", 0, Limited(100_000, [0], [255]));
        const string end = "return spent;\n}";
        Gated("strict suffix", link(text.Replace(end, "return spent + 1;\n}")), mixed, 2, 501,
            rates: false, meet: 3);
        Ordered(end, "return 1 + spent;\n}", 501);
        Ordered(end, "return 1 / (day.cost - 30) + spent;\n}", DivisionByZero, opened: 1);
    }
}
