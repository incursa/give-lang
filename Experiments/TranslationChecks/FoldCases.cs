// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace TranslationChecks;

internal static class FoldCases
{
    private const string Root = "Client.Reduce";
    private const string Direct = "Client.Direct";
    private const string Combine = "return s*10+i;";

    // Step is both a fold transition and an ordinary callee. The latter's
    // constant item is not an invariant of the transition.
    private static byte[] Build(bool bytes, string seed = "7", string combine = Combine,
        string source = "n", bool shared = true, string guard = "true")
    {
        var client = new SourceText($$"""
            namespace Client;
            import Engine;
            private const int Enabled=1;
            public int Reduce({{(bytes ? "bytes" : "int")}} n){
                if(Enabled>0){
                    if({{guard}}){return {{(bytes ? "FoldBytes" : "Fold")}}({{source}},{{seed}},Step);}
                    return -2;
                }
                return 1/0;
            }
            public int Direct(int n){return Step(n,0);}
            """, "Client.gv");
        var engine = new SourceText($$"""
            namespace Engine;
            private int Combine(int s,int i){ {{combine}} }
            public int Step(int s,int i){return Combine(s,i);}
            """, "Engine.gv");
        return new GivePackage([client, engine], entries: shared ? [Root, Direct] : [Root]).Model.Write();
    }

    private static byte[] Optimize(byte[] wire) =>
        GiveSpecialization.Apply(EntryPackage.Read(wire)).Write();

    private static void Expect(byte[] wire, object input, object expected)
    {
        var entry = EntryPackage.Read(wire).Link([Root], [])[Root];
        var runner = new EntryRunner(entry, (_, _) => throw new Exception("unexpected host"));
        // Fold is independent of the ordinary iteration visit limit.
        object result;
        try { result = runner.RunChecked([input], default, new(0)); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { result = kind; }
        if (!result.Equals(expected)) throw new Exception($"Expected {expected}, got {result}");
    }

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        Report Check(string label, byte[] a, byte[] b, Verdict verdict, int fuel = 65536, int budget = 2 << 20)
        {
            var r = Validation.Check(a, b, fuel, budget);
            emit("fold-" + label, a, b, r);
            if (a.SequenceEqual(b) || r.Verdict != verdict || r.DifferentialPairs == 0 ||
                r.Reason.Contains("contradicted", StringComparison.Ordinal) ||
                (r.Witness != null) != (verdict == Verdict.Counterexample))
                throw new Exception($"Fold {label}: {r}");
            return r;
        }

        foreach (bool bytes in new[] { false, true })
        {
            string tag = bytes ? "bytes" : "count";
            object empty = bytes ? Array.Empty<byte>() : 0;
            var original = Build(bytes);
            var optimized = Optimize(original);
            var model = EntryPackage.Read(optimized);
            var fold = model.Analyze(Root).Plan.Steps.Single(s =>
                ScalarPlan.FoldName(s.Activity.Name) != null).Activity;
            if (fold.Name != (bytes ? "FoldBytes.Engine.Step" : "Fold.Engine.Step") ||
                !model.Analyze(Direct).Dependencies.Any(d => d.Name == "Engine.Step") ||
                model.Analyze(Root).Plan.Steps.Any(s => s.Activity.Name == "Div") ||
                original.Length <= optimized.Length) throw new Exception("Missing live shared fold rewrite");
            Check(tag, original, optimized, Verdict.Proved);
            Check(tag + "-budget", original, optimized, Verdict.Unknown, fuel: 1);
            foreach (var wire in new[] { original, optimized })
            {
                Expect(wire, empty, 7);
                Expect(wire, bytes ? new byte[] { 255, 0 } : 3, bytes ? 3250 : 7012);
            }

            // Only the transitive helper changes in this valid reloaded package.
            var helper = model.Definitions.Single(d => d.Name == "Engine.Combine");
            var edit = new NamedPlan(helper.Name, Plan.Create([.. helper.Plan.Steps.Select(s =>
                s.Activity.Name == "Add" ? s.Activity with { Name = "Sub" } : s.Activity)], helper.Plan.Result));
            var wrong = new EntryPackage(model.Definitions.Replace(helper, edit), model.Exports);
            var witness = Check(tag + "-helper", original, wrong.Write(), Verdict.Counterexample).Witness!;
            if (witness.Entry != Root || (bytes ? witness.BytesHex != "01" : witness.Input != 3))
                throw new Exception("Wrong fold witness");
            // The sampler misses item 57. Independently reach it and check
            // that equal samples never overrule the changed closure.
            var sum = Build(bytes, combine: "return s+i;");
            var rare = Optimize(Build(bytes, combine: "if(i==57){return 0;}return s+i;"));
            Check(tag + "-rare", sum, rare, Verdict.Unknown);
            object outside = bytes ? new byte[] { 57 } : 58;
            Expect(sum, outside, bytes ? 64 : 1660);
            Expect(rare, outside, 0);

            var strict = Build(bytes, "1/0");
            var kept = Optimize(strict);
            Check(tag + "-strict", strict, kept, Verdict.Proved);
            Expect(kept, empty, ScalarFailure.DivisionByZero);
            Expect(kept, bytes ? new byte[65537] : -1, ScalarFailure.Bounds);
            if (bytes && Check("empty-bytes-seed", strict, optimized, Verdict.Counterexample)
                    .Witness is not { BytesHex: "", Before.Outcome: "DivisionByZero", After.Outcome: "value 7" })
                throw new Exception("Expected a strict empty byte seed");
            var fails = Build(bytes, combine: "return s+1/(1-i);");
            Check(tag + "-failure", fails, Optimize(fails), Verdict.Proved);
            Expect(fails, bytes ? new byte[] { 0, 1 } : 2, ScalarFailure.DivisionByZero);
        }

        // A new predecessor can force a faulting seed before the invalid
        // source is rejected. The first propagated fault matters.
        var strictCount = Build(false, "1/0", shared: false);
        var candidate = EntryPackage.Read(Optimize(strictCount));
        var reduce = candidate.Definitions.Single(d => d.Name == Root);
        var early = new NamedPlan(Root, Plan.Create([.. reduce.Plan.Steps.Select(s =>
            ScalarPlan.FoldName(s.Activity.Name) != null ? s.Activity with { After = [s.Activity.Inputs[1]] }
                : s.Activity)], reduce.Plan.Result));
        var reordered = new EntryPackage(candidate.Definitions.Replace(reduce, early), candidate.Exports);
        if (Check("seed-first", strictCount, reordered.Write(), Verdict.Counterexample).Witness is not
            { Input: -1, Before.Outcome: "Bounds", After.Outcome: "DivisionByZero" })
            throw new Exception("Expected source validation before the seed");

        var guarded = Build(false, "1/n", guard: "n>0");
        Check("guarded", guarded, Optimize(guarded), Verdict.Proved);
        Check("guard-edit", guarded, Optimize(Build(false, "1/n", guard: "n>=0")), Verdict.Counterexample);
        Expect(guarded, 0, -2);

        var literal = Build(false, combine: "return s+i+Length(\"abc\");", shared: false);
        var reduced = Optimize(literal);
        Check("literal", literal, reduced, Verdict.Proved);
        var limited = Check("literal-budget", literal, reduced, Verdict.Unknown, budget: 2);
        if (!limited.Reason.StartsWith("fold closure", StringComparison.Ordinal))
            throw new Exception("Missing transitive byte debit");

        var boolean = new GivePackage([new SourceText("""
            namespace Client;
            private const int Enabled=1;
            private bool Step(bool s,int i){return !s;}
            public int Reduce(int n){
                if(Enabled>0){return if(Fold(n,false,Step)){1}else{0};}
                return 1/0;
            }
            """, "Client.gv")], entries: [Root]).Model.Write();
        Check("unsupported-state", boolean, Optimize(boolean), Verdict.Unknown);

        var idle = Build(false, "1/n", source: "0", shared: false);
        Check("empty", idle, Optimize(idle), Verdict.Proved);
        Check("empty-edited", idle, Optimize(Build(false, "1/n", "return s-i;", "0", false)), Verdict.Unknown);
        Check("empty-seed", idle, Optimize(Build(false, "0", source: "0", shared: false)), Verdict.Counterexample);
        Check("swapped", Build(false), Optimize(Build(false, "n", source: "7")), Verdict.Counterexample);
    }
}
