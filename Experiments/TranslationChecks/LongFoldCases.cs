// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace TranslationChecks;

internal static class LongFoldCases
{
    private const string Root = "Client.Reduce";
    private const string Seed = "2147483648L";

    private static byte[] Build(bool bytes, string seed = Seed, string combine = "return s+i;")
    {
        var client = new SourceText($$"""
            namespace Client;
            import Engine;
            private const int Enabled=1;
            public int Reduce({{(bytes ? "bytes" : "int")}} n){
                if(Enabled>0){return Narrow({{(bytes ? "FoldBytes" : "Fold")}}(n,{{seed}},Step)-2147483648L);}
                return 1/0;
            }
            """, "Client.gv");
        var engine = new SourceText($$"""
            namespace Engine;
            private long Combine(long s,int i){ {{combine}} }
            public long Step(long s,int i){return Combine(s,i);}
            """, "Engine.gv");
        return new GivePackage([client, engine], entries: [Root]).Model.Write();
    }

    private static byte[] Optimize(byte[] wire) =>
        GiveSpecialization.Apply(EntryPackage.Read(wire)).Write();

    private static void Expect(byte[] wire, object input, object expected)
    {
        var entry = EntryPackage.Read(wire).Link([Root], [])[Root];
        var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
        foreach (bool prepared in new[] { false, true })
        {
            object result;
            try
            {
                result = prepared ? runner.Run([input], default, new(0))
                    : runner.RunChecked([input], default, new(0));
            }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { result = kind; }
            if (!result.Equals(expected)) throw new Exception($"Expected {expected}, got {result}");
        }
    }

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        Report Check(string label, byte[] a, byte[] b, Verdict expected, int fuel = 65536)
        {
            var r = Validation.Check(a, b, fuel);
            emit("long-fold-" + label, a, b, r);
            if (a.SequenceEqual(b) || r.Verdict != expected || r.DifferentialPairs == 0 ||
                r.Reason.Contains("contradicted", StringComparison.Ordinal) ||
                (r.Witness != null) != (expected == Verdict.Counterexample))
                throw new Exception($"Long fold {label}: {r}");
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
            if (fold.Type != "long" || fold.Name != (bytes ? "FoldBytes.Engine.Step" : "Fold.Engine.Step") ||
                model.Analyze(Root).Plan.Steps.Any(s => s.Activity.Name == "Div") ||
                original.Length <= optimized.Length) throw new Exception("Expected a retained long fold");
            Check(tag, original, optimized, Verdict.Proved);
            Check(tag + "-budget", original, optimized, Verdict.Unknown, 1);
            foreach (var wire in new[] { original, optimized })
            {
                Expect(wire, empty, 0);
                Expect(wire, bytes ? new byte[] { 255, 1 } : 3, bytes ? 256 : 3);
            }

            // The low word is unchanged. Losing the high word hides a checked narrowing fault.
            var high = Optimize(Build(bytes, "6442450944L"));
            Check(tag + "-high", original, high, Verdict.Counterexample);
            Expect(high, empty, ScalarFailure.Overflow);

            // Change only the transitive helper, leaving the named step intact.
            var wrong = Optimize(Build(bytes, combine: "return s-i;"));
            var witness = Check(tag + "-helper", original, wrong, Verdict.Counterexample).Witness!;
            if (bytes ? witness.BytesHex != "01" : witness.Input != 3)
                throw new Exception("Unexpected helper witness");
            var rare = Optimize(Build(bytes, combine: "if(i==57){return 2147483648L;}return s+i;"));
            var report = Check(tag + "-rare", original, rare, Verdict.Unknown);
            if (!report.Reason.StartsWith("fold closure", StringComparison.Ordinal))
                throw new Exception("Missed a changed transitive helper");
            object outside = bytes ? new byte[] { 57 } : 58;
            Expect(original, outside, bytes ? 57 : 1653);
            Expect(rare, outside, 0);

            var strict = Build(bytes, "1L/0L");
            var kept = Optimize(strict);
            Check(tag + "-strict", strict, kept, Verdict.Proved);
            foreach (var wire in new[] { strict, kept })
            {
                Expect(wire, empty, ScalarFailure.DivisionByZero);
                Expect(wire, bytes ? new byte[65537] : -1, ScalarFailure.Bounds);
            }
            // The step is never reached, but evidence still binds its entire closure.
            var dormant = Optimize(Build(bytes, "1L/0L", "return s-i;"));
            Check(tag + "-dormant", strict, dormant, Verdict.Unknown);
            if (bytes) continue;

            var candidate = EntryPackage.Read(kept);
            var reduce = candidate.Definitions.Single(d => d.Name == Root);
            var early = new NamedPlan(Root, Plan.Create([.. reduce.Plan.Steps.Select(s =>
                ScalarPlan.FoldName(s.Activity.Name) != null ? s.Activity with { After = [s.Activity.Inputs[1]] }
                    : s.Activity)], reduce.Plan.Result));
            var reordered = new EntryPackage(candidate.Definitions.Replace(reduce, early), candidate.Exports);
            if (Check("seed-first", strict, reordered.Write(), Verdict.Counterexample).Witness is not
                { Input: -1, Before.Outcome: "Bounds", After.Outcome: "DivisionByZero" })
                throw new Exception("Expected source validation before the seed");
        }
    }
}
