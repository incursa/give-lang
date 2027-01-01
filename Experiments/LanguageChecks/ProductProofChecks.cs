// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ProductProofChecks
{
    private const string Pair = "record Pair{int count;long sum;}";

    private static ScalarPlan Compile(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source, "ProductProof.gv"));
        return RoundTrip(analysis.Scalar ?? throw new InvalidOperationException(source + string.Join(" ", analysis.Diagnostics)));
    }

    private static ScalarPlan RoundTrip(ScalarPlan plan) => ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Record state proof disagrees: " + label);
    }

    private static void Agree(ScalarPlan plan, object? input, object expected)
    {
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.RunChecked, ScalarRunner.Run })
        {
            object value;
            try { value = run(plan, input); }
            catch (Exception e) when (expected is Type fault && e.GetType() == fault) { continue; }
            Check(expected.Equals(value), $"expected {expected}, got {value}");
        }
    }

    public static void Test()
    {
        const string add = "Pair Step(Pair p,int i){return Pair(p.count+1,p.sum+i);}";
        const string body = "var p=Fold(n,Pair(0,0),Step);return p.sum*2+p.count;";
        var dynamicCount = Compile(Pair + add + "long main(int n){" + body + "}");
        Check(dynamicCount.Proof.Result == new ScalarProof.Interval(0, 4294967296) &&
            dynamicCount.Proof.Checks.Length == 4 && dynamicCount.Proof.Checks.All(d => d.Proven), "sum and count");
        foreach (int n in new[] { 0, 1, 1025, 65536 }) Agree(dynamicCount, n, (long)n * n);

        var bytes = Compile(Pair + add +
            "long main(bytes b){var p=FoldBytes(b,Pair(0,0),Step);return p.sum+p.count;}");
        Check(bytes.Proof.Result == new ScalarProof.Interval(0, 16777216) &&
            bytes.Proof.Checks.All(d => d.Proven), "byte fold");
        Agree(bytes, new byte[] { 3, 17, 255 }, 278L);
        Agree(bytes, Array.Empty<byte>(), 0L);

        const string swap = "Pair Step(Pair p,int i){return Pair(Narrow(p.sum),p.count);}";
        var exact = Compile(Pair + swap +
            "long main(){var p=Fold(3,Pair(2,7),Step);return p.count*10+p.sum;}");
        Check(exact.Proof.Result == new ScalarProof.Interval(72, 72), "simultaneous update");
        Agree(exact, null, 72L);
        var coupled = Compile(Pair + swap +
            "long main(int n){var p=Fold(n,Pair(2,7),Step);return p.count*10+p.sum;}");
        Check(coupled.Proof.Result == new ScalarProof.Interval(22, 77) &&
            coupled.Proof.Checks.All(d => d.Proven), "swap invariant");
        Agree(coupled, 8193, 72L);
        Agree(coupled, 8194, 27L);

        var choice = Compile(Pair +
            "Pair Step(Pair p,int i){return if(i<2){Pair(p.count+1,3)}else{Pair(p.count+1,-4)};}" +
            "long main(int n){var p=Fold(n,Pair(1,1),Step);return p.sum+p.count;}");
        Check(choice.Proof.Result == new ScalarProof.Interval(-3, 65540) &&
            choice.Proof.Checks.All(d => d.Proven), "per-field selection");
        Agree(choice, 2, 6L);
        Agree(choice, 3, 0L);
        var mixed = Compile("record R{bytes b;int count;}" +
            "R Step(R p,int i){return R(p.b,p.count+1);}" +
            "int main(int n){var p=Fold(n,R(Byte(0),1),Step);return p.count;}");
        Check(mixed.Proof.Checks.Single().Proven, "opaque sibling");
        Agree(mixed, 1025, 1026);

        FailureCases();
        WireChoice();
        Console.WriteLine("PASS record fold proofs, field projections, simultaneous updates, checked failures and fallback");
    }

    private static void FailureCases()
    {
        // Strict packing owes every field, even one the caller never reads.
        var intermediate = Compile(Pair +
            "Pair Step(Pair p,int i){return Pair(p.count+1-1,p.sum+1);}" +
            "long main(int n){var p=Fold(n,Pair(2147483647,0),Step);return p.sum;}");
        Check(intermediate.Proof.Checks.Count(d => !d.Proven && d.Operation == "Add") == 1,
            "intermediate boundary");
        Agree(intermediate, 0, 0L);
        Agree(intermediate, 1, typeof(OverflowException));

        // Unpublished invariant probes start with small values. After four
        // steps the next step overflows, so those probes cannot justify elision.
        var grows = Compile(Pair +
            "Pair Step(Pair p,int i){return Pair(p.count*p.count,p.count);}" +
            "long main(int n){var p=Fold(n,Pair(2,1),Step);return p.sum;}");
        Check(!grows.Proof.Checks.Single(d => d.Operation == "Mul").Proven, "nonlinear fallback");
        Agree(grows, 4, 256L);
        Agree(grows, 5, typeof(OverflowException));

        // Two same-width fields must not be conflated. One initial value fits
        // every observed use in the first call. Another overflows on entry.
        var shared = Compile("record R{int a;int b;} R Step(R p,int i){return R(p.a+1,p.b-1);}" +
            "int main(int n){var p=Fold(n,R(0,0),Step);var q=Fold(n,R(1,-2147483648),Step);return p.a+q.a;}");
        Check(!shared.Proof.Checks.Single(d => d.Operation == "Sub").Proven, "shared step");
        Agree(shared, 0, 1);
        Agree(shared, 1, typeof(OverflowException));

        var oversized = Compile(Pair + "Pair Step(Pair p,int i){return Pair(p.count+1,p.sum+9223372036854775807*i*2);}" +
            "int main(int n){var p=Fold(n,Pair(1,0),Step);return p.count;}");
        Check(oversized.Proof.Checks.Any(d => d.Operation == "Add" && d.Proven &&
            d.Result == new ScalarProof.Interval(2, 65537)), "independent field despite oversized coefficient");
        Agree(oversized, 1, 2);
        Agree(oversized, 2, typeof(OverflowException));

        var reverse = Compile("record R{int a;int b;} R Step(R p,int i){return R(p.b+1,p.a);}" +
            "int main(int n){var p=Fold(n,R(0,2147483647),Step);return p.a;}");
        Check(!reverse.Proof.Checks.Single().Proven, "wrong origin");
        Agree(reverse, 1, typeof(OverflowException));
    }

    // A source-free plan can select an entire product and copy it before
    // projection, even when the compiler emits separate per-field choices.
    private static void WireChoice()
    {
        const string layout = "state.int.int";
        var plan = RoundTrip(new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: int.MaxValue),
            new(4, Form.Apply, "Pack", layout, [2, 2], [1], []),
            new(5, Form.Apply, "Pack", layout, [2, 3], [-1], []),
            new(6, Form.Select, "Select", layout, [1, 4, 5], [], []),
            new(7, Form.Apply, "Copy", layout, [6], [], []),
            new(8, Form.Apply, "Field.0", "int", [7], [], []),
            new(9, Form.Apply, "Field.1", "int", [7], [], []),
            new(10, Form.Apply, "Add", "int", [8, 2], [], []),
            new(11, Form.Apply, "Add", "int", [9, 10], [], [])
        ], 11)));
        Check(plan.Proof.Checks is [{ Proven: true }, { Proven: false }], "product join");
        Agree(plan, 1, 3);
        Agree(plan, 0, typeof(OverflowException));
    }
}
