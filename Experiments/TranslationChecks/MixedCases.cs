// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;

namespace TranslationChecks;

internal static class MixedCases
{
    private const string Source = """
        namespace Posting;
        read int Probe(int n);
        ordered ledger int Write(int n);
        ordered journal(alpha, beta) int Post(int n);

        private int Rate(int n){return n+7;}
        private int Price(int n){return Rate(n);}
        private const int Enabled=1;
        public int Quote(int n){
            if(Enabled>0){return Rate(n);}
            return 1/0;
        }
        public int Log(int n){
            var started=Write(n);
            if(n>0){var recorded=Write(Price(n));}
            var done=Post(n);
            return Probe(n);
        }
        public int Batch(int n){
            var total=0;
            for(var i=0;i<n;i++){
                var recorded=Write(Price(i));
                total=total+i;
            }
            return total;
        }
        """;

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        static EntryPackage Build(string source) =>
            new GivePackage([new(source,"Posting.gv")], entries:["Posting.Quote","Posting.Log","Posting.Batch"]).Model;
        var model = Build(Source);
        var before = model.Write();
        var optimized = EntryPackage.Read(GiveSpecialization.Apply(EntryPackage.Read(before)).Write());
        var after = optimized.Write();
        if (before.Length <= after.Length || model.Analyze("Posting.Batch").Requirements.IsEmpty ||
            model.Analyze("Posting.Log").Requirements.IsEmpty || !model.Analyze("Posting.Quote").Requirements.IsEmpty)
            throw new Exception("missing mixed-root fixture");

        void Check(string name, byte[] original, byte[] candidate, Verdict verdict, int pairs, int fuel = 65536)
        {
            var result = Validation.Check(original, candidate, fuel);
            emit(name, original, candidate, result);
            if (result.Verdict != verdict || result.DifferentialPairs != pairs || result.InconclusivePairs != 0 ||
                result.Reason.Contains("contradicted", StringComparison.Ordinal))
                throw new Exception($"unexpected mixed-root result {name} {result}");
        }
        Check("mixed-protected", before, after, Verdict.Proved, 39);
        Check("protected-quota", before, after, Verdict.Unknown, 0, 1);
        void Alter(string name, string from, string to)
        {
            var edit = Build(Source.Replace(from, to, StringComparison.Ordinal));
            Check(name, before, GiveSpecialization.Apply(edit).Write(), Verdict.Unknown, 0);
        }
        Alter("protected-resource", "ordered ledger", "ordered book");
        Alter("protected-signature", "Log(int n){", "Log(char key){var n=(int)key;");
        Alter("protected-mode", "read int Probe", "ordered sensor int Probe");
        Alter("protected-groups", "alpha, beta", "alpha, gamma");
        Alter("protected-guard", "if(n>0)", "if(n>=0)");
        Alter("protected-shared", "n+7", "n+8");
        Alter("protected-step", "total+i", "total-i");
        Alter("protected-order", "var started=Write(n);", "var started=Write(n);var next=Write(n);");
        Alter("protected-helper", "Price(int n){return Rate(n);}", "Price(int n){return Rate(n+1);}");
        var wrong = Build(Source.Replace("if(Enabled>0){return Rate(n);}",
            "if(Enabled>0){return Rate(n)+1;}", StringComparison.Ordinal));
        Check("mixed-wrong-pure", before, GiveSpecialization.Apply(wrong).Write(), Verdict.Counterexample, 1);

        var missed = Build(Source.Replace("if(Enabled>0){return Rate(n);}",
            "if(Enabled>0){return if(n==12345){0}else{Rate(n)};}", StringComparison.Ordinal));
        Check("mixed-unproved-pure", before, GiveSpecialization.Apply(missed).Write(), Verdict.Unknown, 39);

        // Give a second site the same step, but a literal zero count. Even if
        // this is the only exported site, its unvisited step is protected.
        var batch = model.Analyze("Posting.Batch").Plan;
        var loop = batch.Steps.Single(s => Iteration.StepName(s.Activity.Name) != null).Activity;
        var target = Iteration.StepName(loop.Name)!;
        if (batch.Steps[loop.Inputs[1]-1].Activity.Literal != 0) throw new Exception("expected zero seed");
        var idle = new NamedPlan("Posting.Idle", Plan.Create([.. batch.Steps.Select(s =>
            s.Activity.Id == loop.Id ? loop with { Inputs = loop.Inputs.SetItem(0, loop.Inputs[1]) } : s.Activity)],
            batch.Result));
        foreach (bool shared in new[] { true, false })
        {
            string label = shared ? "shared-step" : "dormant-step";
            var family = new EntryPackage([.. model.Definitions, idle], shared
                ? ["Posting.Quote", "Posting.Batch", "Posting.Idle"] : ["Posting.Quote", "Posting.Idle"]);
            var original = family.Write();
            var kept = EntryPackage.Read(GiveSpecialization.Apply(EntryPackage.Read(original)).Write());
            Check(label, original, kept.Write(), Verdict.Proved, 39);
            var step = kept.Definitions.Single(d => d.Name == target);
            var add = step.Plan.Steps.Single(s => s.Activity.Name == "Add").Activity;
            var edit = new NamedPlan(target, Plan.Create([.. step.Plan.Steps.Select(s =>
                s.Activity.Id == add.Id ? add with { Name = "Sub" } : s.Activity)], step.Plan.Result));
            var altered = new EntryPackage(kept.Definitions.Replace(step, edit), kept.Exports);
            Check(label + "-edited", original, altered.Write(), Verdict.Unknown, 0);
        }

        // A provider can observe the result of a fold. Changing only a callee
        // of its step must withhold proof even when the count is zero.
        foreach (string mode in new[] { "count", "bytes", "empty" })
        {
            byte[] Pair(bool compact, string arithmetic)
            {
                static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
                var zero = new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: 0);
                var source = mode == "bytes"
                    ? new Activity(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new([3, 7]) }
                    : zero;
                string op = mode == "bytes" ? "FoldBytes.Posting.Step" : "Fold.Posting.Step";
                var root = Plan.Create([Arg(1), source,
                    new(3, Form.Apply, op, "int", [mode == "count" ? 1 : 2, 1], [], []),
                    new(4, Form.Apply, "host.Posting.Write", "int", [3], [], [], Effect.Ordered, "ledger")], 4);
                var step = Plan.Create([Arg(1), Arg(2),
                    new(3, Form.Apply, "call.Posting.Combine", "int", [1, 2], [], [])], 3);
                var combine = Plan.Create([Arg(1), Arg(2),
                    new(3, Form.Apply, arithmetic, "int", [1, 2], [], [])], 3);
                var pure = Plan.Create(compact ? [Arg(1)] : [Arg(1), zero], 1);
                return new EntryPackage([new("Posting.Log", root), new("Posting.Step", step),
                    new("Posting.Combine", combine), new("Posting.Quote", pure)],
                    ["Posting.Log", "Posting.Quote"]).Write();
            }

            string label = "protected-fold-" + mode;
            var baseline = Pair(false, "Add");
            Check(label, baseline, Pair(true, "Add"), Verdict.Proved, 39);
            Check(label + "-edited", baseline, Pair(true, "Sub"), Verdict.Unknown, 0);
        }
    }
}
