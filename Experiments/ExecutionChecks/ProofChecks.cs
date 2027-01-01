// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using Monad.Computation;
using Monad.MapExecution;
using static Verify;

internal static class ProofChecks
{
    public static void Solver()
    {
        string[] names = ["guard", "price", "association", "merge"];
        string output = TestProcess.Execute(AppContext.BaseDirectory, "z3", ["-smt2", "Obligations.smt2"], "");
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var expected = names.SelectMany(name => new[] { name, "sat", "unsat", "sat" });
        That(lines.SequenceEqual(expected), $"Unexpected solver results:\n{output}");
        Console.WriteLine($"{names.Length} valid obligations, each with a witness and a counterexample to a weaker rule");
    }

    public static void Run()
    {
        int[] offsets = [2, 7, 80, 65537, int.MaxValue, -2, -7, -80, -65537, int.MinValue];
        foreach (int delta in offsets)
        foreach (bool weaken in new[] { false, true })
            GuardedAddition(delta, weaken);
        Price();
        Regrouping();
        Console.WriteLine($"{offsets.Length} safe guards and {offsets.Length} one-step counterexamples, " +
            "12 price residue classes and signed grouping bounds");
    }

    // For a fixed offset, addition is monotone on mathematical integers.
    // The endpoints therefore decide safety for the entire selected interval.
    private static void GuardedAddition(int delta, bool weaken)
    {
        bool positive = delta > 0;
        int cut = positive ? int.MaxValue - delta + 1 : int.MinValue - delta - 1;
        if (weaken) cut += positive ? 1 : -1;
        var plan = Reopen(new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: cut),
            new(3, Form.Apply, "Less", "int", positive ? [1, 2] : [2, 1], [], []),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: delta),
            new(5, Form.Apply, "Add", "int", [1, 4], [3], []),
            new(6, Form.Select, "Select", "int", [3, 5, 1], [], [])
        ], 6)));
        int first = positive ? int.MinValue : cut + 1;
        int last = positive ? cut - 1 : int.MaxValue;
        BigInteger lo = (BigInteger)first + delta, hi = (BigInteger)last + delta;
        bool fits = lo >= int.MinValue && hi <= int.MaxValue;
        string label = $"cut {cut}, offset {delta}";
        That(first <= last && fits != weaken, $"Invalid guard witness for {label}");
        var decision = plan.Proof.Checks.Single(d => d.Function == "main" && d.Slot == 5);
        That(decision.Operation == "Add" && decision.Proven == fits &&
            plan.Proof.Proven(plan.Body, 5) == fits, $"Incorrect proof at {label}: {decision}");
        if (fits)
            That(decision.Result.Min <= lo && decision.Result.Max >= hi, $"Unsound output range at {label}");

        // Check both sides of the actual emitted guard, including a dormant
        // overflow. A proof at one use does not cover its unguarded sibling.
        foreach (int n in new[] { int.MinValue, first, cut, last, int.MaxValue }.Distinct())
        {
            bool selected = positive ? n < cut : n > cut;
            var row = new Example([n], Outcome.Int(selected ? (BigInteger)n + delta : n));
            row.Check("guarded checked " + label, Outcome.Observe(() => ScalarRunner.RunChecked(plan, n)));
            row.Check("guarded guided " + label, Outcome.Observe(() => ScalarRunner.Run(plan, n)));
        }
    }

    private static void Price()
    {
        var plan = Reopen(new ScalarPlan(Differential.PriceGraph()));
        That(plan.Proof.Checks.Single(d => d.Slot == 9 && d.Operation == "Add").Proven,
            "Rounding a quotient by 12 cannot overflow");
        foreach (int slot in new[] { 12, 13 })
            That(!plan.Proof.Checks.Single(d => d.Slot == slot).Proven,
                $"Unrestricted labels still need the price check at {slot}");

        // Each nonnegative n has a unique n = 12q + r. On each class the
        // price is affine in q. Check the closed safe range and its successor.
        for (int r = 0; r < 12; r++)
        {
            int bump = r == 0 ? 0 : 1;
            int last = int.MaxValue / 80 - bump;
            int max = (int.MaxValue - r) / 12;
            That(last >= 0 && last < max && max + bump <= int.MaxValue, "Vacuous price interval");
            foreach (int q in new[] { 0, last, last + 1, max })
            {
                int n = checked(12 * q + r);
                BigInteger cents = ((BigInteger)q + bump) * 80;
                That((cents <= int.MaxValue) == (n <= 322122540) && Oracle.Price(n) == Outcome.Int(cents),
                    $"Incorrect price boundary at {n}");
                var row = new Example([n], Outcome.Int(cents));
                row.Check("price proof witness", Outcome.Observe(() => ScalarRunner.Run(plan, n)));
            }
        }
    }

    private static void Regrouping()
    {
        // X15. A tree of three contributions may combine any disjoint subsets.
        // Check every possible pair of subtree sizes, including an empty seed.
        const int lo = -715827882, hi = 715827882;
        for (int u = 0; u <= 3; u++)
        for (int v = 0; v <= 3 - u; v++)
        {
            BigInteger min = (BigInteger)u * lo + (BigInteger)v * lo;
            BigInteger max = (BigInteger)u * hi + (BigInteger)v * hi;
            That(min >= int.MinValue && max <= int.MaxValue, $"Unsafe merge of {u} and {v} rows");
        }
        That(Outcome.Int((BigInteger)3 * (lo - 1)) == Outcome.Overflow &&
            Outcome.Int((BigInteger)3 * (hi + 1)) == Outcome.Overflow, "Loose grouping bounds");
        That(Oracle.Arithmetic(8, 1, -1, int.MaxValue) == Outcome.Int(int.MaxValue) &&
            Oracle.Arithmetic(8, 1, int.MaxValue, -1) == Outcome.Overflow,
            "Final sum hid a failing intermediate");
    }
}
