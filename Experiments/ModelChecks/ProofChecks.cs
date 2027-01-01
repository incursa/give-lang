// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Proofs;
using Monad.MapExecution;

internal static class ProofChecks
{
    private const string Entry = "Rates.Total";
    private const string Helper = "Rates.Increment";
    private static Activity Input() => new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Const(int id, int value) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Op(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Proof: " + detail);
    }

    // A well-formed declaration can still assert a false equation. Only the
    // checked derivation establishes x + 0 = x, with no claim about effects.
    private static void Equation()
    {
        ProofTerm x = new("Var", "int", [], Name: "x");
        ProofModel Model(int delta)
        {
            ProofTerm add = new("Add", "int", [x, new("Const", "int", [], Number: delta)]);
            return new([new("Rates.Identity", [new("x", "int")], [], new("Eq", "bool", [add, x]),
                [new("AddZero", [], [x])], "forward")]);
        }
        var valid = Model(0);
        ProofChecker.Check(valid);
        ProofChecker.Check(ProofModel.Read(valid.Write()));
        var invalid = Model(1);
        foreach (var claim in new[] { invalid, ProofModel.Read(invalid.Write()) })
        {
            try { ProofChecker.Check(claim); }
            catch (InvalidDataException) { continue; }
            throw new Exception("A well-formed claim was mistaken for a checked equation.");
        }
    }

    public static void Run()
    {
        Equation();
        var helper = Plan.Create([Input(), Const(2, 1), Op(3, "Add", 1, 2)], 3);
        // Both choices return 1 on success. The prerequisite may fail even
        // though the final addition is safe and its value could be folded.
        var root = Plan.Create([
            Input(), Const(2, 0), Const(3, int.MaxValue),
            Op(4, "call." + Helper, 2), Op(5, "call." + Helper, 3),
            new(6, Form.Select, "Select", "int", [1, 4, 5], [], []),
            Op(7, "Add", 4, 2) with { After = [6] }
        ], 7);
        var package = new EntryPackage([new(Entry, root), new(Helper, helper)], [Entry]);
        var bytes = package.Write();
        foreach (var current in new[] { package, EntryPackage.Read(bytes) })
        {
            var summary = current.Analyze(Entry);
            var part = summary.Dependencies.Single().Plan;
            Check(summary.RequiredArguments is [0] && summary.Slots.Contains(5), "lost prerequisite");
            int cost = part.Steps.Length;
            foreach (int budget in new[] { 0, cost - 1, cost, cost * 2 })
            {
                var runner = new EntryRunner(current.Link([Entry], [])[Entry], (_, _) => throw new Exception(),
                    null, budget);
                var proof = runner.Proof;
                Check(proof.Truncated == (budget < cost * 2) && proof.Calls.Count == budget / cost,
                    "wrong proof budget");
                Check(proof.Local.Proven(summary.Plan, 7), "x plus zero needs no overflow check");
                if (budget >= cost)
                {
                    var first = proof.Calls[4].Local;
                    Check(first.Proven(part, 3) && first.Proven(helper, 3) == ReferenceEquals(helper, part),
                        "proof attached to another plan");
                }
                if (budget >= 2 * cost)
                    Check(!proof.Calls[5].Local.Proven(part, 3), "first occurrence proved the second");
                foreach (bool guided in new[] { false, true })
                {
                    object Run(int n) => guided ? runner.Run([n]) : runner.RunChecked([n]);
                    Check(Run(1) is 1, "forced an unselected overflow");
                    try { Run(0); }
                    catch (OverflowException)
                    {
                        Check(Run(1) is 1, "failure survived its invocation");
                        continue;
                    }
                    throw new Exception("A proven result bypassed its failing prerequisite.");
                }
            }
            Check(current.Write().SequenceEqual(bytes), "execution changed model evidence");
        }
        Console.WriteLine("PASS checked equations, proof budgets, per-call facts and prerequisite overflow");
    }
}
