// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Test-side inference for one count parameter, constant seed and a straight-line
// affine transition. Never pass any decision to a runner or the package.
internal static class CountedLoopStudy
{
    internal sealed record Bound(int Slot, BigInteger Intercept, BigInteger Slope, int SafeVisits);
    internal sealed record Boundary(int Count, int Index, int State, int PredictedSlot, ScalarFailure ProjectedFailure);
    internal sealed record Proof(string Step, int Seed, BigInteger Delta, int SafeThrough,
        int LastResult, ImmutableArray<Bound> Obligations, Boundary? Boundary);

    private readonly record struct Form(BigInteger State, BigInteger Index, BigInteger Constant)
    {
        public Form Plus(Form x, int sign) => new(State + sign*x.State, Index + sign*x.Index,
            Constant + sign*x.Constant);
    }

    // The package verifier supplies signatures, topological order and step arity.
    // Reject extra roots, predecessor work and all unsupported operations.
    internal static Proof? Infer(EntryPackage package, string entry, int budget = 4096)
    {
        var root = package.Analyze(entry);
        if (package.Library != null || root.Inputs is not ["int"] || root.Output != "int" ||
            root.Dependencies is not [var step] || step.Inputs is not ["int","int"] ||
            budget < 0 || budget > 500000) return null;
        foreach (var body in new[] { root, step })
        {
            if (body.Plan.Roots is not [var result] || result != body.Plan.Result) return null;
            foreach (var item in body.Plan.Steps)
            {
                var a = item.Activity;
                budget -= 1 + a.Inputs.Length;
                if (budget < 0 || item.Previous != null || !item.Predecessors.IsDefault ||
                    a.Effect != Effect.Pure || !a.After.IsEmpty || !a.Guards.IsEmpty) return null;
            }
        }

        var loop = root.Plan.Steps[root.Plan.Result - 1].Activity;
        if (loop.Name != "Iterate." + step.Name || loop.Inputs is not [1, var initial] ||
            root.Plan.Steps[initial - 1].Activity is not { Name: "Const", Literal: int seed }) return null;
        var bodyPlan = step.Plan;
        Activity Slot(int id) => bodyPlan.Steps[id-1].Activity;
        if (Slot(bodyPlan.Result) is not { Name: "IterationResult", Inputs: [var stop, var next] } ||
            Slot(stop) is not { Name: "Truth", Inputs: [var flag] } ||
            Slot(flag) is not { Name: "Const", Literal: 0 }) return null;

        var terms = new Form[bodyPlan.Steps.Length + 1];
        terms[1] = new(1,0,0);
        terms[2] = new(0,1,0);
        for (int i = 3; i < bodyPlan.Result; i++)
        {
            if (i == stop) continue;
            var a = Slot(i);
            if (a.Type != "int") return null;
            if (a.Name == "Const") terms[i] = new(0,0,a.Literal!.Value);
            else if (a.Name == "Copy") terms[i] = terms[a.Inputs[0]];
            else if (a.Name is "Add" or "Sub")
                terms[i] = terms[a.Inputs[0]].Plus(terms[a.Inputs[1]], a.Name == "Add" ? 1 : -1);
            else return null;
        }
        if (terms[next].State != 1 || terms[next].Index != 0) return null;
        var delta = terms[next].Constant;

        // On entry to visit i the state is seed + i*delta. Compute every
        // demanded intermediate on this invariant, including cancelled terms.
        var seen = new HashSet<int>();
        var bounds = ImmutableArray.CreateBuilder<Bound>();
        void Visit(int id)
        {
            if (!seen.Add(id)) return;
            var a = Slot(id);
            foreach (int input in a.Inputs) Visit(input);
            if (a.Name is not ("Add" or "Sub")) return;
            var t = terms[id];
            var start = seed*t.State + t.Constant;
            var slope = delta*t.State + t.Index;
            BigInteger count = int.MaxValue;
            if (start < int.MinValue || start > int.MaxValue) count = 0;
            else if (slope > 0) count = (int.MaxValue - start)/slope + 1;
            else if (slope < 0) count = (start - int.MinValue)/-slope + 1;
            bounds.Add(new(id, start, slope, (int)BigInteger.Min(int.MaxValue, count)));
        }
        Visit(next);
        var first = bounds.MinBy(b => b.SafeVisits);
        int safe = first?.SafeVisits ?? int.MaxValue;
        int last = (int)(seed + safe*delta);
        Boundary? boundary = null;
        if (safe < int.MaxValue)
        {
            // Reuse the original activities and formal state/index exactly.
            // Project away only the fixed false stop and iteration wrapper.
            if (budget < bodyPlan.Steps.Length) return null;
            var projection = Plan.Create([.. bodyPlan.Steps.Take(bodyPlan.Result-1).Select(s => s.Activity)], next);
            var probe = new EntryPackage([new NamedPlan("Audit.Step",projection)], ["Audit.Step"]);
            var run = new EntryRunner(probe.Link(["Audit.Step"], [])["Audit.Step"], (_,_) => throw new Exception());
            try { run.RunChecked([last,safe]); }
            catch (OverflowException)
            {
                boundary = new(safe+1,safe,last,first!.Slot,ScalarFailure.Overflow);
            }
            if (boundary == null) return null;
        }
        return new(step.Name, seed, delta, safe, last, bounds.ToImmutable(), boundary);
    }

    internal static void Test()
    {
        var path = Path.Combine(AppContext.BaseDirectory,"../../../../../examples/learn/Savings.gv");
        string original = File.ReadAllText(path);
        static EntryPackage Build(string source) =>
            EntryPackage.Read(new GivePackage([new(source,"Counter.gv")]).Model.Write());
        static void Check(bool valid) { if (!valid) throw new Exception("Counted loop inference"); }
        var package = Build(original);
        const string name = "Savings.main";
        var proof = Infer(package,name)!;
        Check(proof.Delta == 5 && proof.SafeThrough == 429496729 && proof.LastResult == 2147483645 &&
            proof.Boundary is { Count: 429496730, Index: 429496729, State: 2147483645 } &&
            proof.Obligations.Single().Slope == 5);
        Check(Infer(package,name,0) == null);
        var runner = new EntryRunner(package.Link([name],[])[name], (_,_) => throw new Exception());
        foreach (int n in new[] { int.MinValue, -1,0,1,2,100 })
            Check((int)runner.RunChecked([n]) == 5*Math.Max(n,0));

        EntryPackage Edit(string expression, int seed = 0) => Build(original
            .Replace("dollars = 0", $"dollars = {seed}").Replace("dollars + 5", expression));
        Check(Infer(Edit("dollars - 2"),name) is { SafeThrough: 1073741824, LastResult: int.MinValue });
        Check(Infer(Edit("dollars + 1"),name) is { SafeThrough: int.MaxValue, Boundary: null });
        var cancellation = Edit("(dollars + 1) - 1", int.MaxValue);
        Check(Infer(cancellation,name) is { SafeThrough: 0, Boundary.Count: 1 });
        Check(Infer(Edit("(dollars + week) - week",int.MaxValue-2),name) is { SafeThrough: 3, Boundary.Count: 4 });
        foreach (string expr in new[] { "dollars + week", "dollars / 0", "dollars * 2" })
            Check(Infer(Edit(expr),name) == null);
        Check(Infer(Build(original.Replace("dollars = dollars + 5;", "if (week == 1) { break; } dollars = dollars + 5;")),name) == null);

        int pairs = 0;
        foreach (int seed in new[] { 0, 1, -1, int.MaxValue-2, int.MaxValue })
        foreach (string expr in new[] { "dollars + 5", "dollars - 3", "(dollars + 1) - 1",
            "(dollars + week) - week", "dollars - 2147483647" })
        {
            var edit = Edit(expr,seed);
            var bound = Infer(edit,name)!;
            var checkedRun = new EntryRunner(edit.Link([name],[])[name], (_,_) => throw new Exception());
            for (int count = -1; count <= 9; count++)
            {
                try
                {
                    int value = (int)checkedRun.RunChecked([count]);
                    Check(count <= bound.SafeThrough && value == seed + Math.Max(0,count)*bound.Delta);
                }
                catch (OverflowException) { Check(count > bound.SafeThrough); }
                pairs++;
            }
        }
        Console.WriteLine($"PASS counted loops, {pairs} checked cases, safe through {proof.SafeThrough}, " +
            $"projected overflow at index {proof.Boundary!.Index} from {proof.LastResult}");
    }
}
