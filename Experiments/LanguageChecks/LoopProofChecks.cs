// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LoopProofChecks
{
    private static ScalarPlan Compile(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source, "Loop.gv"));
        if (analysis.Scalar is not { } plan)
            throw new InvalidOperationException(source + string.Join(" ", analysis.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException($"Incorrect loop proof: {label}.");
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
        const string inc = "int Step(int s,int i){return s+5;}";
        var large = Compile("int main(){return Fold(65536,0,Step);}" + inc);
        Check(large.Proof.Result == new ScalarProof.Interval(327680, 327680) &&
            large.Proof.Checks is [{ Proven: true, Result: { Min: 5, Max: 327680 } }], "exact long fold");
        Agree(large, null, 327680);

        var triangle = Compile("int main(int n){return Fold(n,0,Step);} int Step(int s,int i){return s+i;}");
        Check(triangle.Proof.Result == new ScalarProof.Interval(0, 2147450880) &&
            triangle.Proof.Checks.Single().Proven, "dynamic triangular sum");
        foreach (int n in new[] { 0, 1, 2, 1024, 1025, 65536 })
            Agree(triangle, n, checked((int)((long)n * (n - 1) / 2)));
        Agree(triangle, -1, typeof(ArgumentOutOfRangeException));
        Agree(triangle, 65537, typeof(ArgumentOutOfRangeException));

        var octets = Compile("long main(bytes b){return FoldBytes(b,0,Step);} long Step(long s,int x){return s-x;}");
        Check(octets.Proof.Result == new ScalarProof.Interval(-65536L * 255, 0) &&
            octets.Proof.Checks.Single().Proven, "byte range");
        Agree(octets, Enumerable.Repeat((byte)255, 65536).ToArray(), -65536L * 255);
        Agree(octets, Array.Empty<byte>(), 0L);

        var bounded = Compile("int main(int n){return if(n<11){Fold(n,2147483597,Step)}else{0};}" + inc);
        Check(bounded.Proof.Checks.Single().Proven, "guarded trip count");
        Agree(bounded, 10, int.MaxValue);
        Agree(bounded, 11, 0);

        // The first difference crosses zero. Looking at just the total
        // change would miss the excursion above MaxValue in the middle.
        const string hump = "int Step(int s,int i){return s+(1000-i);}";
        var crosses = Compile("int main(){return Fold(2001,2147483000,Step);}" + hump);
        Check(!crosses.Proof.Checks.Single(d => d.Operation == "Add").Proven, "interior maximum");
        Agree(crosses, null, typeof(OverflowException));

        var cancelled = Compile("int main(int n){return Fold(n,2147483647,Step);}" +
            "int Step(int s,int i){return s+1-1;}");
        Check(!cancelled.Proof.Checks.Single(d => d.Operation == "Add").Proven, "intermediate overflow");
        Agree(cancelled, 1, typeof(OverflowException));
        Agree(cancelled, 0, int.MaxValue);

        var shared = Compile("int main(int n){return Fold(n,0,Step)+Fold(n,2147483647,Step);}" + inc);
        Check(!shared.Proof.Checks.Single(d => d.Function == "Step").Proven, "shared body");
        Agree(shared, 1, typeof(OverflowException));

        var nonlinear = Compile("int main(int n){return Fold(n,2,Step);} int Step(int s,int i){return s*s;}");
        Check(!nonlinear.Proof.Checks.Single().Proven, "nonlinear fallback");
        Agree(nonlinear, 3, 256);
        Agree(nonlinear, 5, typeof(OverflowException));

        var coefficient = Compile("long main(int n){return Fold(n,0,Step);}" +
            "long Step(long s,int i){return s+9223372036854775807*i*2;}");
        Check(coefficient.Proof.Checks.Any(d => !d.Proven), "symbolic coefficient overflow");
        Agree(coefficient, 1, 0L);
        Agree(coefficient, 2, typeof(OverflowException));

        Contracts();
        Sweep();
        Console.WriteLine("PASS full-range and dynamic fold proofs, fallback, checked parity and inherited contracts");
    }

    private static void Contracts()
    {
        var inherited = Compile("""
            shape NonNegative { int x; requires Lower; }
            shape Octet extends NonNegative { requires Upper; }
            record Raw { int x; }
            int Lower(int x){return if(x<0){0}else{1};}
            int Upper(int x){return if(x<256){1}else{0};}
            int Scale(Octet o){return o.x*1000;}
            int main(int n){return Scale(Raw(n));}
            """);
        Check(inherited.Proof.Checks.Single(d => d.Operation == "Mul") is
            { Proven: true, Result: { Min: 0, Max: 255000 } }, "inherited field bounds");
        Agree(inherited, 255, 255000);
        Agree(inherited, -1, typeof(ContractException));
        Agree(inherited, int.MaxValue, typeof(ContractException));

        // A guarded predecessor can complete by skipping. Its predicate
        // establishes no fact on an unguarded consumer's path.
        var skipped = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(4, Form.Apply, "Less", "int", [1, 3], [], []),
            new(5, Form.Apply, "Require", "int", [4, 4], [2], []),
            new(6, Form.Apply, "Add", "int", [1, 3], [], [5])
        ], 6));
        Check(!skipped.Proof.Checks.Single(d => d.Operation == "Add").Proven, "skipped requirement");
        Agree(skipped, int.MaxValue, typeof(OverflowException));

        var code = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(3, Form.Apply, "Add", "int", [1, 2], [], []),
            new(4, Form.Apply, "FailureCode", "int", [3], [], []),
            new(5, Form.Apply, "Add", "int", [4, 2], [], [])
        ], 5));
        Check(code.Proof.Checks is [{ Proven: false }, { Proven: true }], "observed failure");
        Agree(code, int.MaxValue, 2);
        Agree(code, 2, 1);
    }

    // Compare the closed-form extrema with direct enumeration for
    // ascending, descending and sign-changing sequences.
    private static void Sweep()
    {
        foreach (int b in new[] { -3, -1, 0, 1, 3 })
        foreach (int c in new[] { -301, 0, 301 })
        {
            var plan = Compile($"int main(int n){{return Fold(n & 2047,7,Step);}}" +
                $"int Step(int s,int i){{return s+({b}*i+{c});}}");
            int state = 7, lo = 7, hi = 7;
            for (int i = 0; i < 2047; i++)
            {
                state = checked(state + b * i + c);
                lo = Math.Min(lo, state);
                hi = Math.Max(hi, state);
            }
            Check(plan.Proof.Result == new ScalarProof.Interval(lo, hi), $"b={b}, c={c}");
            Agree(plan, 2047, state);
        }
    }
}
