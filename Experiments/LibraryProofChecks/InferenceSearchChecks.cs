// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using Monad.Compiler;
using Monad.Computation.Proofs;

public static class InferenceSearchChecks
{
    private static readonly MethodInfo Search = typeof(GivePackage).Assembly
        .GetType("Monad.Compiler.GiveProofInference", throwOnError: true)!
        .GetMethod("Infer", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static ProofTheorem Infer(ProofTheorem theorem, ImmutableArray<ProofTheorem> earlier)
    {
        try { return (ProofTheorem)Search.Invoke(null, [theorem, earlier])!; }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException invalid)
        { throw invalid; }
    }
    private static ProofTerm V(string name, string type = "int") => new("Var", type, [], Name: name);
    private static ProofTerm N(int number) => new("Const", "int", [], Number: number);
    private static ProofTerm Add(ProofTerm x, ProofTerm y) => new("Add", "int", [x, y]);
    private static ProofTerm Get(ProofTerm c, ProofTerm i) => new("ColumnGet.int", "int", [c, i]);
    private static ProofTerm Eq(ProofTerm x, ProofTerm y) => new("Eq", "bool", [x, y]);
    private static ProofTerm Bound(ProofTerm c, ProofTerm i) => new("InBounds", "bool", [c, i]);
    private static ProofTerm All(ProofTerm c, string name, ProofTerm predicate) =>
        new("ForAll", "bool", [c, predicate], Name: name);
    private static ProofTheorem Ordinal(string name = "Give.Library.Ordinal")
    {
        var c = V("c", "int[]"); var i = V("i"); var row = V("row");
        return new(name, [new("c", "int[]"), new("i", "int")],
            [All(c, "row", Eq(Get(c, row), row)), Bound(c, i)], Eq(Get(c, i), i), [], "forward");
    }
    private static ProofTheorem Zero(string name = "Give.Library.Zero")
    {
        var x = V("x");
        return new(name, [new("x", "int")], [], Eq(Add(x, N(0)), x), [], "forward");
    }

    public static int Run()
    {
        int checks = 0;
        void Good(ProofTheorem candidate, ImmutableArray<ProofTheorem> earlier = default,
            params string[] kinds)
        {
            if (earlier.IsDefault) earlier = [];
            var found = Infer(candidate, earlier);
            if (found.Steps.IsEmpty || kinds.Length > 0 && !found.Steps.Select(s => s.Kind).SequenceEqual(kinds))
                throw new Exception("Unexpected inferred steps for " + candidate.Name);
            ProofChecker.Check(new([.. earlier, found]));
            checks++;
        }
        void Bad(ProofTheorem candidate, ImmutableArray<ProofTheorem> earlier = default,
            string? message = null)
        {
            if (earlier.IsDefault) earlier = [];
            try { Infer(candidate, earlier); }
            catch (InvalidDataException error) when (message == null ||
                error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { checks++; return; }
            throw new Exception("Inferred an invalid theorem or gave the wrong failure: " + candidate.Name);
        }

        Good(Ordinal(), kinds: "Instantiate");
        var baseRead = Ordinal();
        Good(baseRead with { Name = "Give.Library.Reordered", Premises =
            [baseRead.Premises[1], baseRead.Premises[0]] }, kinds: "Instantiate");
        var rates = V("rates", "int[]"); var x = V("x"); var j = V("j");
        Good(new("Give.Library.DoubleRate", [new("rates", "int[]"), new("x", "int")],
            [All(rates, "j", Eq(Get(rates, j), Add(j, j))), Bound(rates, x)],
            Eq(Get(rates, x), Add(x, x)), [], "forward"), kinds: "Instantiate");
        Good(Zero(), kinds: "AddZero");
        Good(Zero() with { Name = "Give.Library.ZeroReverse", Conclusion =
            Eq(V("x"), Add(V("x"), N(0))) }, kinds: ["AddZero", "Symmetry"]);
        var cc = V("cc", "int[]"); var xx = V("xx");
        var leftBound = Bound(cc, Add(xx, N(0))); var rightBound = Bound(cc, xx);
        var prior = new ProofTheorem("Give.Library.TotalBound", [new("cc", "int[]"), new("xx", "int")], [],
            Eq(leftBound, rightBound), [new("AddZero", [], [xx]),
                new("Congruence", [0], [leftBound, rightBound])], "none");
        ProofChecker.Check(new([prior]));
        var data = V("data", "int[]"); var y = V("y");
        Good(new("Give.Client.Reuse", [new("data", "int[]"), new("y", "int")], [],
            Eq(Bound(data, Add(y, N(0))), Bound(data, y)), [], "forward"), [prior], "Use");
        var arr = V("array", "int[]"); var index = V("index"); var row = V("row");
        var imported = Ordinal() with { Steps = [new("Instantiate", [0, 1], [V("i")])] };
        ProofChecker.Check(new([imported]));
        Good(new("Give.Client.Alpha", [new("array", "int[]"), new("index", "int")],
            [Bound(arr, index), All(arr, "row", Eq(Get(arr, row), row))],
            Eq(Get(arr, index), index), [], "forward"), [imported], "Instantiate");

        Bad(Zero() with { Conclusion = Eq(Add(V("x"), N(1)), V("x")) }, message: "No checked derivation");
        Bad(Ordinal() with { Premises = [Ordinal().Premises[0], Bound(V("other", "int[]"), V("i"))] });
        Bad(Ordinal() with { Conclusion = Eq(Get(V("c", "int[]"), V("i")), Add(V("i"), N(1))) });
        Bad(Zero() with { Steps = [new("AddZero", [], [V("x")])] });
        Bad(Zero(), [Zero() with { Steps = [new("AddZero", [], [V("x")])] }]);
        Bad(Zero(), [Zero() with { Name = "Give.Library.Unproved" }]);
        var many = Enumerable.Range(0, 8).Select(i => new ProofParameter("v" + i, "int")).ToImmutableArray();
        var wide = new ProofTheorem("Give.Library.Wide", many, [],
            Eq(Add(V("v0"), N(0)), V("v0")), [new("AddZero", [], [V("v0")])], "none");
        Bad(new("Give.Client.Unrelated", many, [], Eq(Add(V("v0"), N(1)), V("v0")), [], "none"),
            [wide], "exceeded");
        return checks;
    }
}
