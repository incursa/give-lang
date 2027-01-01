// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ProofChecks
{
    private const string Step = "int Inc(int state,int i){return state+5;}";
    private static ScalarPlan Plan(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source, "Proof.gv"));
        if (analysis.Scalar is not { } plan)
            throw new Exception(source + string.Join(" ", analysis.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Scalar proof disagreement.");
    }

    private static void Agree(ScalarPlan plan, object? arg, object expected)
    {
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.Run, ScalarRunner.RunChecked })
        {
            object value;
            try { value = run(plan, arg); }
            catch (Exception e) { value = e.GetType(); }
            if (!Equals(expected, value)) throw new Exception($"Expected {expected}, got {value}.");
        }
    }

    public static void Test()
    {
        ReplayChecks.Test();
        GuardFacts();
        DemandFacts();
        var hundred = Plan("int main(){return Fold(100,0,Inc);}" + Step);
        Check(hundred.Proof.Checks is [{ Proven: true, Operation: "Add", Result: { Min: 5, Max: 500 } }]);
        Agree(hundred, null, 500);
        var trace = ScalarRunner.Trace(hundred);
        Check(!trace.Truncated && trace.Failure == null &&
            trace.Events.Count(e => e.Operation == "Add" && e.Proven) == 100);

        // A later successful iteration or use of the same body must never
        // override an earlier uncertainty. Neither use is allowed to wrap.
        foreach (var calls in new[] { "Fold(2,2147483640,Inc)+Fold(1,0,Inc)",
            "Fold(1,0,Inc)+Fold(2,2147483640,Inc)" })
        {
            var shared = Plan("int main(){return " + calls + ";}" + Step);
            Check(!shared.Proof.Checks.Single(d => d.Function == "Inc").Proven);
            Agree(shared, null, typeof(OverflowException));
        }
        var arbitrary = Plan("int main(int n){return Fold(n,0,Inc);}" + Step);
        Check(arbitrary.Proof.Checks.Single().Proven);
        Agree(arbitrary, 65536, 327680);
        Agree(arbitrary, 65537, typeof(ArgumentOutOfRangeException));
        Agree(arbitrary, -1, typeof(ArgumentOutOfRangeException));
        Check(ScalarRunner.Trace(arbitrary, 2000) is { Truncated: true, Events.Length: 4096 });
        Agree(Plan("int main(){return Fold(0,5,Bad);} int Bad(int x,int i){return x/0;}"), null, 5);
        Agree(Plan("int main(){return Fold(0,1/0,Inc);}" + Step), null, typeof(DivideByZeroException));
        Agree(Plan("int main(){return Recover(2147483647+1-1,12);}"), null, 12);
        Agree(Plan("int main(){return Recover(4,1/0);}"), null, 4);
        Agree(Plan("int main(){return Recover(Require(0,1/0),12);}"), null, 12);
        Agree(Plan("int main(){return Require(1/0,2);}"), null, typeof(DivideByZeroException));
        Agree(Plan("int main(){return Require(0,1/0);}"), null, typeof(ContractException));
        var fail = Plan("int main(){return 2147483647+1-1;}");
        Check(ScalarRunner.TryRun<int>(fail) is ScalarResult<int>.Failure(ScalarFailure.Overflow));
        Check(ScalarRunner.TryRun<int>(hundred) is ScalarResult<int>.Success(500));
        var guarded = Plan("int main(int x){return if(x<100){x+5}else{x-100};}");
        Check(guarded.Proof.Checks.Length == 2 && guarded.Proof.Checks.All(d => d.Proven));
        Agree(guarded, int.MaxValue, int.MaxValue - 100);
        Agree(guarded, int.MinValue, int.MinValue + 5);
        var escape = Plan("int main(int x){return if(x<100){x+5}else{x+5};}");
        Check(escape.Proof.Checks.Count(d => d.Proven) == 1);
        Agree(escape, int.MaxValue, typeof(OverflowException));
        var masked = Plan("int main(int x){return ((x & 255)-128)*23;}");
        Check(masked.Proof.Checks.Length == 2 && masked.Proof.Checks.All(d => d.Proven));
        var index = Plan("int main(){return Fold(100,0,F);} int F(int s,int i){return s+i;}");
        Agree(index, null, 4950);
        Check(index.Proof.Checks.Single().Proven);
        var bytes = Plan("long main(bytes b){return FoldBytes(b,0,Acc);} long Acc(long s,int n){return s+n;}");
        Agree(bytes, new byte[] { 255, 0, 1, 2 }, 258L);
        Agree(bytes, new byte[65537], typeof(ArgumentOutOfRangeException));
        var wide = Plan("long main(long x){return (x+1)-1;}");
        var huge = Plan("long main(long x){return x*x;}");
        var mix = Plan("int main(long x){return Narrow((x & 1023)*3-10);}");
        Check(mix.Proof.Checks.Length == 3 && mix.Proof.Checks.All(d => d.Proven));
        var rng = new Random(313100);
        foreach (long x in new long[] { long.MinValue, long.MaxValue, -3037000500, 3037000499, 0, -1 }
            .Concat(Enumerable.Range(0, 2048).Select(_ => rng.NextInt64(long.MinValue, long.MaxValue))))
        {
            Agree(wide, x, x == long.MaxValue ? typeof(OverflowException) : x);
            var square = (Int128)x * x;
            Agree(huge, x, square > long.MaxValue ? typeof(OverflowException) : (long)square);
            Agree(mix, x, (int)((x & 1023) * 3 - 10));
            Agree(masked, unchecked((int)x), ((int)(x & 255) - 128) * 23);
        }
        foreach (var bad in new[] { "Fold(1,0,Unknown)", "Fold(1,0,Inc(0,1))",
            "FoldBytes(1,0,Inc)", "Fold(1,Byte(1),Inc)", "Recover(1,Byte(1))", "Require(Byte(0),1)" })
            Check(!DataCompiler.BindGive(SyntaxTree.ParseText("int main(){return " + bad + ";}" + Step)).Diagnostics.IsEmpty);
        Console.WriteLine("PASS scalar proofs, shared step bodies, demand, signed boundaries, typed errors and replay");
    }

    private static void DemandFacts()
    {
        // A later requirement constrains an earlier declaration only on
        // paths which actually cross the predicate before demanding it.
        var gated = Plan("""
            long main(long x){
                var y=x*4096;
                return Require(x>=0 && x<=(Widen(1)<<32)-1, y+4);
            }
            """);
        var product = gated.Proof.Checks.Single(d => d.Operation == "Mul");
        Check(product is { Proven: true, Result.Min: 0, Result.Max: 17592186040320 });
        Check(!gated.Proof.Checks.Single(d => d.Operation == "Require").Proven);
        Check(gated.Body.Steps.Any(s => gated.Proof.NumericAt(s.Activity.Id)?.Closed == uint.MaxValue));
        Agree(gated, 4294967295L, 17592186040324L);
        foreach (long x in new long[] { -1, long.MinValue, 4294967296, long.MaxValue })
            Agree(gated, x, typeof(ContractException));
        foreach (string source in new[] {
            "long main(long x){var y=x+1; return Require(y>0 && x<10,y);}",
            "serial long main(long x){var y=x+1; return Require(x<10,y);}",
            "long main(long x){var y=x+1; return if(x<10){Require(x<5,y)}else{y};}",
            "long main(long x){var y=x+1; return Require(x<10 || x>=42,y);}",
            "long main(long x){var y=x+1; return Require(x!=0,y);}"
        })
        {
            var exposed = Plan(source);
            Check(!exposed.Proof.Checks.Single(d => d.Operation == "Add").Proven);
            Agree(exposed, long.MaxValue, typeof(OverflowException));
        }
        var inverse = Plan("long main(long n){return Require(!(n<0 || n>99), (n/2+1)*4);}");
        Check(inverse.Proof.Checks.Single(d => d.Operation == "Mul") is
            { Proven: true, Result.Min: 4, Result.Max: 200 });
        Agree(inverse, 99L, 200L);
        Agree(inverse, -1L, typeof(ContractException));
        var empty = Plan("long main(long n){return Require(n!=0,(1/n)*0);}");
        var divide = empty.Body.Steps.Single(s => s.Activity.Name == "Div").Activity;
        Check(empty.Proof.NumericAt(divide.Id) is { RightNonzero: true, Closed: null });
        Check(empty.Proof.NumericAt(empty.Body.Result)?.Closed == null);
        Agree(empty, 0L, typeof(ContractException));
        Agree(empty, long.MinValue, 0L);
        foreach (var (expr, error) in new (string, Type)[] {
            ("(9223372036854775807+1)*0", typeof(OverflowException)),
            ("(Widen(1)/0)*0", typeof(DivideByZeroException)),
            ("Widen(Narrow(2147483648))", typeof(OverflowException)),
            ("Widen(1)<<64", typeof(ArgumentOutOfRangeException))
        })
        {
            var fault = Plan("long main(){return " + expr + ";}");
            Check(fault.Proof.NumericAt(fault.Body.Result)?.Closed == null);
            Agree(fault, null, error);
        }
        Console.WriteLine("PASS demand intersections, preserved early faults, folded bounds and signed division");
    }

    private static void GuardFacts()
    {
        const string predicate = "int Octet(int n){return if(n<0){0}else{if(n<256){1}else{0}};}";
        var serial = Plan(predicate + """
            serial int main(int x) requires (Octet(x)) {
                var a=1;
                var b=a+4;
                return x*b;
            }
            """);
        // The entry gate remains dynamic. The product is safe even though
        // its immediate predecessors are the two activities producing b.
        Check(serial.Proof.Checks.First() is { Operation: "Require", Proven: false });
        Check(serial.Proof.Checks.Single(d => d.Operation == "Mul") is
            { Proven: true, Result: { Min: 0, Max: 1275 } });
        var guarded = Plan(predicate + "int main(int x){return if(Octet(x)){x*5}else{0};}");
        var inverted = Plan("""
            int Outside(int x){return if(x<0){1}else{if(x<256){0}else{1}};}
            int main(int x){return if(Outside(x)){0}else{x*5};}
            """);
        var wide = Plan("""
            int Octet(long n){return if(n<0){0}else{if(n<256){1}else{0}};}
            int main(long x) requires (Octet(x)){return Narrow(x)*5;}
            """);
        foreach (var branch in new[] { guarded, inverted })
            Check(branch.Proof.Checks is [{ Operation: "Mul", Proven: true, Result: { Min: 0, Max: 1275 } }]);
        Check(wide.Proof.Checks is [{ Proven: false }, { Operation: "Narrow", Proven: true }, { Proven: true }]);
        foreach (int x in Enumerable.Range(-1, 258).Append(int.MinValue).Append(int.MaxValue))
        {
            bool valid = x is >= 0 and < 256;
            Agree(serial, x, valid ? x * 5 : typeof(ContractException));
            Agree(wide, (long)x, valid ? x * 5 : typeof(ContractException));
            Agree(guarded, x, valid ? x * 5 : 0);
            Agree(inverted, x, valid ? x * 5 : 0);
        }
        Agree(wide, long.MinValue, typeof(ContractException));
        Agree(wide, long.MaxValue, typeof(ContractException));

        var alias = Plan("int main(int x){var y=Widen(x);return if(y<100){x+5}else{0};}");
        Check(alias.Proof.Checks is [{ Proven: true, Result.Max: 104 }]);
        Agree(alias, int.MinValue, int.MinValue + 5);
        Agree(alias, int.MaxValue, 0);
        var repeated = Plan("int main(int x) requires (x){return Require(x,42);}");
        Check(repeated.Proof.Checks is [{ Proven: false }, { Proven: true }]);
        Agree(repeated, -1, 42);
        Agree(repeated, 0, typeof(ContractException));

        // A disjunction cannot establish either arm. Recovery observes a
        // failed predicate without guaranteeing it. A value shared by both
        // arms retains its own check.
        foreach (var unsafeAdd in new[] {
            Plan("int main(int x){return if(Maybe(x)){x+1}else{0};}" +
                "int Maybe(int x){return if(x<10){1}else{x};}"),
            Plan(predicate + "serial int main(int x){var b=Recover(Require(Octet(x),12),9);return x+1;}"),
            Plan(predicate + "int main(int x){var y=x+1;return if(Octet(x)){y}else{y};}")
        })
        {
            Check(!unsafeAdd.Proof.Checks.Single(d => d.Operation == "Add").Proven);
            Agree(unsafeAdd, int.MaxValue, typeof(OverflowException));
        }

        // An unguarded gate can remain undemanded if the only activity
        // waiting for it skips. Every step on the After path must run.
        var skip = new ScalarPlan(Monad.Computation.Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(3, Form.Apply, "Less", "int", [1, 2], [], []),
            new(4, Form.Apply, "Require", "int", [3, 3], [], []),
            new(5, Form.Apply, "Copy", "int", [2], [3], [4]),
            new(6, Form.Apply, "Add", "int", [1, 2], [], [2, 5])
        ], 6));
        Check(!skip.Proof.Checks.Single(d => d.Operation == "Add").Proven);
        Agree(skip, int.MaxValue, typeof(OverflowException));
        Agree(skip, 0, 1);
        // Only the final requirement constrains x. Once either analysis
        // limit is reached we retain the add check and still run every gate.
        foreach (var (gates, guards, proven) in new[] { (32, 32, true), (33, 0, false), (32, 33, false) })
        {
            var nodes = new List<Activity> {
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
                new(3, Form.Apply, "Less", "int", [1, 2], [], [])
            };
            var after = new List<int>();
            for (int i = 1; i < gates; i++)
            {
                nodes.Add(new(nodes.Count + 1, Form.Constant, "Const", "int", [], [], [], Literal: 1));
                nodes.Add(new(nodes.Count + 1, Form.Apply, "Require", "int", [nodes.Count, 2], [], []));
                after.Add(nodes.Count);
            }
            nodes.Add(new(nodes.Count + 1, Form.Apply, "Require", "int", [3, 2], [], []));
            after.Add(nodes.Count);
            nodes.Add(new(nodes.Count + 1, Form.Apply, "Add", "int", [1, 2],
                [.. Enumerable.Repeat(2, guards)], [.. after]));
            int add = nodes.Count;
            nodes.Add(new(nodes.Count + 1, Form.Apply, "Copy", "int", [2], [], [add]));
            var limited = new ScalarPlan(Monad.Computation.Plan.Create([.. nodes], nodes.Count));
            Check(limited.Proof.Proven(limited.Body, add) == proven);
            Agree(limited, int.MaxValue, typeof(ContractException));
            Agree(limited, 0, 1);
        }
        Console.WriteLine("PASS guarded and serial contract proofs, alias bounds, skipped paths and recovery");
    }
}
