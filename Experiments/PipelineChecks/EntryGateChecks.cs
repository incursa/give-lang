using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class EntryGateChecks
{
    private delegate int Kernel(long[] cells, out long value);

    internal static void Run()
    {
        const string price = "1+if(n==1||n==4||n==13||n==63){(n+7)/8}else{n}";
        const string body = "{return " + price + ";}";
        var declared = Check("int main(int n) requires(n>0 && n<=100) " + body, 4);
        var inline = Check("int main(int n){return Require(n>0 && n<=100," + price + ");}", 4);
        EqualImages(declared, inline);
        EqualImages(Check("int main(int n) requires(true) " + body, 0), Check("int main(int n)" + body, 0));

        foreach (string prefix in new[] { "", "serial " })
        {
            Check(prefix + "int main(int n) requires(n>0){var v=7/n;return v;}", 4);
            Check(prefix + "int main(int n){var v=7/n;return Require(n>0,v);}", prefix == "" ? 4 : 2);
        }

        // Even a known predicate outcome can require a failing computation.
        Check("int main(int n) requires(7/n<8){return 9;}", 2);
        Check("int main(int n) requires(7/n>8){return 9;}", 2);
        Check("int main(int n) requires(n!=0 && 7/n>0){return 9/n;}", 4);
        Check("int main(int n) requires(n==0 || 7/n>0){return 9/n;}", 2);
        Check("int main(int n) requires(false){return 7/n;}", 4);
        Check("int main(int n) requires(n+1>0){return 8/n;}", 2);
        Check("int main(int n) requires(n>0){return n;}", 4);

        // The argument is shared by the predicate and the payload. An
        // unselected invocation cannot establish a prerequisite at entry.
        const string helper = "int Read(int x) requires(x>0){return x+1;}";
        var shared = Check(helper + "int main(int n){var x=7/n;return Read(x);}", 2);
        var il = Method(shared).GetMethodBody()!.GetILAsByteArray()!;
        if (FixedEditCilChecks.Decode(il).Count(op => op == OpCodes.Div || op == OpCodes.Div_Un) != 1)
            throw new Exception("Predicate and payload must share the same quotient.");
        Check(helper + "int main(int n){return if(n==0){8}else{Read(7/n)};}", 0);

        // An After edge alone does not imply a successful condition. A
        // guarded gate may be skipped, and a gate value must still be stored.
        Activity[] steps = [
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Apply, "Greater", "bool", [1, 2], [], []),
            new(4, Form.Apply, "Flag", "int", [3], [], []),
            new(5, Form.Apply, "Require", "int", [4, 4], [4], []),
            new(6, Form.Constant, "Const", "int", [], [], [5], Literal: 9)
        ];
        Check(new ScalarPlan(Plan.Create([.. steps], 6)), 0);
        steps[4] = steps[4] with { Guards = [] };
        steps[5] = new(6, Form.Apply, "Add", "int", [5, 1], [], [5]);
        Check(new ScalarPlan(Plan.Create([.. steps], 6)), 4);

        // The earlier division wins even though the gate itself is false.
        Activity div = new(5, Form.Apply, "Div", "int", [2, 1], [], []);
        Activity gate = new(6, Form.Apply, "Require", "int", [4, 4], [], [5]);
        Activity result = new(7, Form.Constant, "Const", "int", [], [], [6], Literal: 9);
        Check(new ScalarPlan(Plan.Create([.. steps[..4], div, gate, result], 7)), 2);
        // A different payload can itself fail after a successful predicate.
        div = div with { Inputs = [1, 2] };
        gate = gate with { Inputs = [4, 5], After = [] };
        Check(new ScalarPlan(Plan.Create([.. steps[..4], div, gate, result], 7)), 4);
    }

    private static MethodInfo Method(ScalarPlan plan) =>
        Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;

    private static void EqualImages(ScalarPlan a, ScalarPlan b)
    {
        if (!Cil.EmitNumeric(a).SequenceEqual(Cil.EmitNumeric(b)) ||
            !NumericWasm.Emit(a).SequenceEqual(NumericWasm.Emit(b)))
            throw new Exception("The equivalent prerequisite still changes the deployment.");
    }

    private static ScalarPlan Check(string source, int zero)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Gate.gv")));
        return Check(result.Scalar ?? throw new Exception(source + string.Join(", ", result.Diagnostics)), zero);
    }

    private static ScalarPlan Check(ScalarPlan original, int zero)
    {
        string wire = original.Write();
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
        var run = Method(plan).CreateDelegate<Kernel>();
        if (plan.Write() != wire) throw new Exception("Lowering mutated the verified plan.");
        foreach (long n in new long[] { long.MinValue, int.MinValue, -1, 0, 1, 4, 7, 8, 13, 63, 100, 101, int.MaxValue, long.MaxValue })
        {
            (int, long) Reference(bool prepared)
            {
                if ((int)n != n) return (5, 0);
                try { return (0, (int)(prepared ? ScalarRunner.Run(plan, (int)n) : ScalarRunner.RunChecked(plan, (int)n))); }
                catch (OverflowException) { return (1, 0); }
                catch (DivideByZeroException) { return (2, 0); }
                catch (ContractException) { return (4, 0); }
            }
            var expected = Reference(false);
            int status = run([n], out long value);
            if (expected != (status, value) || expected != Reference(true) || (n == 0 && status != zero))
                throw new Exception($"Input {n}, expected {expected}, got {(status, value)} for {wire}");
        }
        return plan;
    }
}
