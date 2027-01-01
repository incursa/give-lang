// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep the positions of every expression fixed while changing the annotations.
// This checks source mapping as well as the observable program and its wire.
internal static class LocalReplayChecks
{
    private static readonly string[] Bodies =
    [
        "@int x=value; return x*x;",
        "@int x=value; { @int change=0; x=x+change; } return x*x;",
        "@int x=value; @bool ok=value>=0; if(ok){ @int a=x*x; return a; } @int b=x*x; return b;",
        "@int x=value; var f=(int n)=>{ @int y=x*n; return y; }; x=0; return f(value);",
        "@int x=value; @int sum=0; for(var i=0;i<1;i++){ @int y=x*x; sum=sum+y; } return sum;",
        "@int x=value; @int[] a=Append(int[](),x); @int row=a[0]; return row*x;",
        "@int x=value; @int spare=1/0; return if(true){x*x}else{spare};",
        "@int x=value; serial stage { @int product=x*x; return product; }"
    ];

    private static SyntaxTree Parse(string text) => SyntaxTree.ParseGiveText(new(text, "Square.gv"));

    private static object Outcome(Func<object> run)
    {
        try { return run(); }
        catch (OverflowException) { return ScalarFailure.Overflow; }
    }

    public static void Run()
    {
        int folded = 0, retained = 0, rejected = 0, cutoffs = 0, executions = 0;
        foreach (string body in Bodies)
        foreach (int seed in new[] { 0, 1, -3, 5, 46340, -46340, 46341, -46341 })
        foreach (string rhs in new[] { $"Square({seed})", $"Require(true,Square({seed}))",
            $"if(true){{Square({seed})}}else{{Square(50000)}}" })
        {
            string source = "namespace Check;\nprivate int Square(int value){\n" + body +
                "\n}\nprivate const int Base=" + rhs +
                ";\npublic int main(int entry){\n@int v=Square(entry);\nreturn v+Base;\n}";
            void Check(bool valid, string reason)
            {
                if (!valid) throw new Exception($"Local replay {reason}\n{source}");
            }
            var inferred = Parse(source.Replace("@int[]", "var  ").Replace("@bool", "var ").Replace("@int", "var"));
            var declared = Parse(source.Replace("@", ""));
            var a = DataCompiler.TraceBuild(inferred);
            var b = DataCompiler.TraceBuild(declared);
            Check(a.SourceSha256 != b.SourceSha256 && a.Events.SequenceEqual(b.Events) &&
                a.Diagnostic == b.Diagnostic && !a.Truncated && !b.Truncated, "event mismatch");
            Check(!b.Events.Any(e => e.Function == "main"), "called main");
            var first = DataCompiler.BindGive(inferred).Plan();
            var second = DataCompiler.BindGive(declared).Plan();
            // A call with a serial barrier cannot be a privately deferred
            // argument of Require in a retained body. No operation ran.
            bool blocked = body.Contains("serial stage") && rhs.StartsWith("Require", StringComparison.Ordinal);
            bool success = !blocked && Math.Abs(seed) <= 46340;
            Check(b.Success == success && (success || b.Diagnostic?.Code == "GV2015"), "build verdict");
            Check(first.Diagnostics.IsEmpty == success && second.Diagnostics.IsEmpty == success, "plan verdict");
            if (!success)
                Check(first.Scalar == null && first.Entries == null && second.Scalar == null &&
                    second.Entries == null, "failed build published a plan");
            if (blocked)
            {
                Check(b.Events.IsEmpty && !DataCompiler.TraceBuild(declared, 1).Truncated, "false evaluation");
                rejected++;
                continue;
            }

            var multiply = b.Events.Single(e => e.Operation == "Mul");
            Check(multiply.Origin == "evaluation" && multiply.Value == (success ? (seed * seed).ToString() : "Overflow"),
                "wrong operation");
            if (multiply.Evaluator == "FoldConstant") folded++;
            else if (multiply.Evaluator == "BuildConstant") retained++;
            else throw new Exception("Unexpected constant evaluator");
            int count = b.Events.Length;
            foreach (int size in new[] { 1, 2, count - 1, count, count + 1 }.Distinct())
            {
                var prefix = DataCompiler.TraceBuild(declared, size);
                Check(prefix.Events.SequenceEqual(b.Events.Take(size)) && prefix.Truncated == (count > size) &&
                    prefix.Diagnostic == b.Diagnostic && prefix.SourceSha256 == b.SourceSha256, "wrong prefix");
                cutoffs++;
            }
            if (!success) continue;
            var plan = second.Scalar ?? throw new Exception("Expected a scalar result");
            Check(first.Scalar?.Write() == plan.Write(), "scalar bytes");
            var previous = new GivePackage([inferred.SourceText]).Model.Write();
            var current = new GivePackage([declared.SourceText]).Model.Write();
            Check(previous.SequenceEqual(current), "entry bytes");
            var route = EntryPackage.Read(current).Link(["Check.main"], [])["Check.main"];
            var runner = new EntryRunner(route, (_, _) => throw new Exception("Unexpected provider"));
            foreach (int x in new[] { 0, -3, 4, 5, 46340, 46341, int.MaxValue, int.MinValue })
            {
                object expected = Outcome(() => checked(seed * seed + x * x));
                foreach (Func<object> run in new Func<object>[] { () => ScalarRunner.RunChecked(plan, x),
                    () => ScalarRunner.Run(plan, x), () => runner.RunChecked([x]), () => runner.Run([x]) })
                {
                    Check(Outcome(run).Equals(expected), "runtime value or fault");
                    executions++;
                }
            }
        }
        Console.WriteLine($"PASS local replay pairs, {folded} folded, {retained} retained, " +
            $"{rejected} declined before evaluation, {cutoffs} prefix limits, {executions} runtime checks");
    }
}
