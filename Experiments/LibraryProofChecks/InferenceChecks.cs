// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation.Proofs;

public static class InferenceChecks
{
    private static ProofTerm V(string name, string type = "int") => new("Var", type, [], Name: name);
    private static ProofTerm N(int number) => new("Const", "int", [], Number: number);
    private static ProofTerm Add(ProofTerm a, ProofTerm b) => new("Add", "int", [a, b]);
    private static ProofTerm Get(ProofTerm a, ProofTerm i) => new("ColumnGet.int", "int", [a, i]);
    private static ProofTerm Eq(ProofTerm a, ProofTerm b) => new("Eq", "bool", [a, b]);
    private static ProofTerm Bounds(ProofTerm a, ProofTerm i) => new("InBounds", "bool", [a, i]);
    private static ProofTerm All(ProofTerm a, string row, ProofTerm predicate) =>
        new("ForAll", "bool", [a, predicate], Name: row);
    private static ProofStep Inst(int forall = 0, int bounds = 1, string index = "i") =>
        new("Instantiate", [forall, bounds], [V(index)]);
    private static ProofTheorem Ordinal(string name = "Give.Collections.OrdinalRead")
    {
        var c = V("c", "int[]"); var i = V("i"); var j = V("j");
        return new(name, [new("c", "int[]"), new("i", "int")],
            [All(c, "j", Eq(Get(c, j), j)), Bounds(c, i)], Eq(Get(c, i), i), [Inst()], "forward");
    }
    private static ProofTheorem DoubleRate()
    {
        var rates = V("rates", "int[]"); var x = V("x"); var row = V("row");
        return new("Give.Collections.DoubleRate", [new("rates", "int[]"), new("x", "int")],
            [All(rates, "row", Eq(Get(rates, row), Add(row, row))), Bounds(rates, x)],
            Eq(Get(rates, x), Add(x, x)),
            [new("Instantiate", [0, 1], [x])], "forward");
    }
    private static ProofTheorem KeepLeft()
    {
        var x = V("x");
        return new("Give.Collections.KeepLeft", [new("x", "int")], [],
            Eq(Add(x, N(0)), x), [new("AddZero", [], [x])], "forward");
    }

    public static int Run()
    {
        int count = 0;
        void Good(params ProofTheorem[] theorems)
        {
            ProofChecker.Check(new([.. theorems]));
            count++;
        }
        void Bad(params ProofTheorem[] theorems)
        {
            try { ProofChecker.Check(new([.. theorems])); }
            catch (InvalidDataException) { count++; return; }
            throw new Exception("Accepted an invalid theorem: " + theorems[^1].Name);
        }
        Good(Ordinal());
        Good(DoubleRate());
        Good(KeepLeft());
        var ordinal = Ordinal();
        var reused = new ProofTheorem("Give.Client.Reused",
            [new("array", "int[]"), new("j", "int")],
            [All(V("array", "int[]"), "row", Eq(Get(V("array", "int[]"), V("row")), V("row"))),
             Bounds(V("array", "int[]"), V("j"))],
            Eq(Get(V("array", "int[]"), V("j")), V("j")),
            [new("Use", [0, 1], [V("array", "int[]"), V("j")], ordinal.Name)], "none");
        Good(ordinal, reused); // Includes alpha-renaming and a caller 'j' that would capture the lemma binder.
        var x = V("x"); var c = V("c", "int[]");
        var congruent = new ProofTheorem("Give.Client.TotalCongruence",
            [new("c", "int[]"), new("x", "int")], [],
            Eq(Bounds(c, Add(x, N(0))), Bounds(c, x)),
            [new("AddZero", [], [x]),
             new("Congruence", [0], [Bounds(c, Add(x, N(0))), Bounds(c, x)])], "none");
        Good(congruent);
        var symmetry = new ProofTheorem("Give.Client.Symmetry", [new("x", "int")], [],
            Eq(x, Add(x, N(0))),
            [new("AddZero", [], [x]), new("Symmetry", [0], [])], "none");
        Good(symmetry);
        var transitive = new ProofTheorem("Give.Client.Transitive", [new("x", "int")], [],
            Eq(Add(x, N(0)), Add(x, N(0))),
            [new("AddZero", [], [x]), new("Symmetry", [0], []), new("Transitive", [0, 1], [])], "none");
        Good(transitive);
        Bad(KeepLeft() with { Conclusion = Eq(Add(x, N(1)), x) });
        Bad(KeepLeft() with { Steps = [new("AddZero", [], [Add(x, N(0))])] });
        Bad(KeepLeft() with { Steps = [new("AddZero", [], [x], "Give.Other.Fake")] });
        Bad(KeepLeft() with { Steps = [new("Trust", [], [x])] });
        Bad(KeepLeft() with { Conclusion = Eq(Add(V("missing"), N(0)), x) });
        Bad(KeepLeft() with { Conclusion = Eq(Add(V("x", "bool"), N(0)), x) });
        Bad(KeepLeft() with { Conclusion = Eq(Add(x, V("x", "int[]")), x) });
        Bad(KeepLeft() with { Conclusion = Eq(Get(V("c", "int[]"), x), x) });
        Bad(KeepLeft() with { Steps = [] });
        Bad(KeepLeft(), KeepLeft());
        Bad(KeepLeft() with { Name = "Give.Client.Later" },
            reused with { Steps = [new("Use", [0, 1], [V("array", "int[]"), V("j")],
                "Give.Client.Unknown")] });
        Bad(reused, ordinal); // A lemma cannot cite a theorem declared later.
        Bad(ordinal with { Premises = [ordinal.Premises[0], Bounds(V("other", "int[]"), V("i"))] });
        Bad(ordinal with { Steps = [Inst(1, 0)] });
        Bad(ordinal with { Steps = [Inst(0, 1, "j")] });
        Bad(ordinal with { Steps = [new("Instantiate", [0, 1], [Add(V("i"), N(0))])] });
        Bad(ordinal with { Premises = [All(V("c", "int[]"), "i", Eq(Get(V("c", "int[]"), V("i")), V("i"))),
            ordinal.Premises[1]] });
        Bad(DoubleRate() with { Conclusion = Eq(Get(V("rates", "int[]"), V("x")), Add(V("x"), N(1))) });
        Bad(reused with { Premises = [reused.Premises[0], Bounds(V("array", "int[]"), N(1))] });
        Bad(congruent with { Steps = [congruent.Steps[0], new("Congruence", [0],
            [Get(c, Add(x, N(0))), Get(c, x)])] });
        Bad(congruent with { Steps = [congruent.Steps[0], new("Congruence", [0],
            [Add(x, N(1)), Add(Add(x, N(0)), N(1))])] });
        Bad(transitive with { Steps = [transitive.Steps[0], transitive.Steps[1],
            new("Transitive", [1, 0], [])] });
        return count;
    }
}
