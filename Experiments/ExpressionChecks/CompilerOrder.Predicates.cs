// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Proofs;
using Monad.MapExecution;

internal static partial class CompilerOrder
{
    private const string Predicates = """
        public bool Every<T>(T[] xs, bool(int) test) {
            for (var i=0; i<Count(xs); i++) {
                if (!test(i)) { return false; }
            }
            return true;
        }
        public bool Has<T>(T[] xs, int i) { return i>=0 && i<Count(xs); }
        """;

    // A step has no runtime value. Exercise each proof operand on the tree
    // actually bound by the proof frontend, then recheck the explicit result.
    private static void ProofPositions()
    {
        var library = new SourceText("namespace Rows; " + Predicates, "Rows.gv");
        int checkedCases = 0;
        foreach (bool reverse in new[] { false, true })
        {
            byte[]? reference = null;
            foreach (string i in new[] { "k", "((k))" })
            foreach (string get in new[] { "c[j]", "((c)[(j)])" })
            foreach (bool inferred in new[] { false, true })
            {
                string all = $"requires Every<int>(c, (int j) => {get} == j);";
                string inRange = $"requires Has<int>(c, {i});";
                string steps = inferred ? "" : reverse ? $"by Instantiate(1, {i}, 0);" : $"by Instantiate(0, {i}, 1);";
                string source = "namespace Walk; import Rows; public theorem Read(int[] c, int k) " +
                    $"proves c[{i}] == {i} {{" + (reverse ? inRange + all : all + inRange) + steps + " rewrite forward; }";
                GiveTheorems Bind(string text) => new([new SourceText(text, "Read.gv"), library]);
                var proof = Bind(source);
                var wire = proof.Model.Write();
                var model = ProofModel.Read(wire);
                ProofChecker.Check(model);
                if (!wire.SequenceEqual(reference ??= wire) || model.Theorems is not [{ Steps: [{ Kind: "Instantiate" } step] }]
                    || !step.References.SequenceEqual(reverse ? new[] { 1, 0 } : new[] { 0, 1 }))
                    throw new Exception("Changed instantiation: " + source);
                Coverage.Observe(proof.SourceTree("Read.gv") ?? throw new Exception("Missing bound theorem"));
                void Reject(string text, string code)
                {
                    try { _ = Bind(text); }
                    catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { return; }
                    throw new Exception($"Expected {code} for {text}");
                }
                Reject(source.Replace("proves c[", "proves c[1+"), inferred ? "GV2115" : "GV2112");
                Reject(source.Replace(" == j", " == missing"), "GV2111");
                Reject(source.Replace(" == j", " == c"), inferred ? "GV2115" : "GV2112");
                if (!inferred) Reject(source.Replace(steps, "by Instantiate(0, k, 0);"), "GV2112");
                checkedCases++;
            }
        }
        Console.WriteLine($"PASS {checkedCases} proof forms, reordered citations, grouped operands and rejected edits");
    }

    private static void UpdatePositions()
    {
        const string types = """
            private record Amount { int value; int spare; }
            private Amount Make(int n) { return Amount(n, 1/0); }
            private record Bill {
                int value;
                mut operation void Charge(int x) { self = Bill(self.value+x); }
            }
            private void Apply(int x, mut int balance) { balance = balance+x; }
            """;
        var library = new SourceText("namespace Rows; " + Predicates, "Rows.gv");
        (string Body, int Visits, bool Dormant, Func<int,int> Result)[] cases = [
            ("var a=2; Apply(@,mut a); return a;", 0, false, x => 2+x),
            ("var b=Bill(2); mut b.Charge(@); return b.value;", 0, false, x => 2+x),
            ("var b=Bill(2); var prior=b; mut b.Charge(@); return prior.value;", 0, true, _ => 2),
            ("return if(Every<int>(xs,(int j)=>@ >= j)){1}else{0};", 1, false, x => x>=0 ? 1 : 0),
            ("return if(Every<int>(int[](),(int j)=>@ >= j)){1}else{0};", 0, true, _ => 1)
        ];
        int checks = 0;
        foreach (var (body, visits, dormant, result) in cases)
        foreach (var producer in new[] { "n", "Make(n).value", "1/n", "Byte(n)" })
        foreach (var (setup, value) in Spellings(producer))
        {
            var program = types + " public int main(int n){var xs=Append(int[](),0);" + setup + body.Replace("@", value) + "}";
            var plain = (Predicates + program).Replace("private ", "").Replace("public ", "");
            var tree = Parse(plain);
            var caller = new SourceText("namespace Walk; import Rows; " + program, "Walk.gv");
            GivePackage Bind() => new([caller, library]);
            if (producer == "Byte(n)")
            {
                var errors = DataCompiler.BindGive(tree).Diagnostics;
                if (errors.IsEmpty || !tree.Diagnostics.IsEmpty || errors[0].Code != "MS5108") throw new Exception("Expected type error: " + plain);
                try { _ = Bind().Model; }
                catch (InvalidDataException e) when (e.Message.Contains(errors[0].Code)) { continue; }
                throw new Exception("Missed type error: " + program);
            }
            var scalar = Plan(tree);
            var model = EntryPackage.Read(Bind().Model.Write());
            var runner = new EntryRunner(model.Link(["Walk.main"], [])["Walk.main"], (_, _) => throw new Exception("Host"));
            foreach (int n in new[] { -2, 0, 2 })
            {
                object expected = producer == "1/n" && n == 0 && !dormant
                    ? typeof(DivideByZeroException) : result(producer == "1/n" && n != 0 ? 1/n : n);
                void Run(Func<IterationOptions, object> path)
                {
                    int seen = 0;
                    var quota = new IterationOptions(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                    Expect(() => path(quota), expected, program + " input " + n);
                    if (seen != visits) throw new Exception("Wrong visit count: " + program);
                    checks++;
                }
                Run(q => ScalarRunner.RunChecked(scalar, n, default, q));
                Run(q => ScalarRunner.Run(scalar, n, default, q));
                Run(q => runner.RunChecked([n], default, q));
                Run(q => runner.Run([n], default, q));
            }
        }
        Console.WriteLine($"PASS {checks} writable argument, receiver and predicate results, faults and visits");
    }
}
