// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class ExclusiveDemandChecks
{
    private delegate int Kernel(long[] input, out long value);

    internal static void Run()
    {
        // These small bit-mask bodies have no other brtrue instructions.
        // Only one equality-dominated earlier site may exclude a cache hit.
        foreach (var (test, ready) in new (string, int)[]
        {
            ("n>2", 0), ("n>=2", 1), ("n<=1", 0), ("n<=2", 1),
            ("n==3", 0), ("n==2", 1), ("n!=2", 0), ("n!=1", 1),
            ("n>=2+1", 0), ("n==n%3", 1), ("n+1>2", 1)
        })
            Body($"var a=if(n==2){{x}}else{{11}};var b=if({test}){{x}}else{{13}};return a+b;", ready);

        // Mirror either side independently. Less feeds Select without Flag.
        foreach (var (test, ready) in new (string, int)[]
        {
            ("2<n", 0), ("2<=n", 1), ("2>n", 0), ("2>=n", 1),
            ("2==n", 1), ("2!=n", 0), ("3==n", 0), ("3!=n", 1),
            ("n<2", 0), ("n<3", 1), ("2<n+1", 1)
        })
            Body($"var a=if(2==n){{x}}else{{11}};var b=if({test}){{x}}else{{13}};return a+b;", ready);
        Body("var a=if(n==2){x}else{11};var b=if(2<n){x}else{13};return a+b;", 0);
        Body("var a=if(2!=n){11}else{x};var b=if(2>=n){13}else{x};return a+b+x;", 1);
        foreach (string limit in new[] { "(-9223372036854775807L-1L)", "9223372036854775807L" })
            Verify($$"""
                long main(long n){
                    var x=n&7L;
                    var a=if({{limit}}==n){x}else{11L};
                    var b=if({{limit}}<n){x}else{13L};
                    return a+b;
                }
                """, 0);
        Verify("""
            record Cell { int n; }
            record Pair { Cell a; Cell b; }
            int main(Pair p) {
                var x=p.a.n&7;
                var a=if(2==p.a.n){x}else{11};
                var b=if(2<p.b.n){x}else{13};
                return a+b;
            }
            """, 1);
        // At zero, the first demanded arm determines which fault is observed.
        foreach (string sum in new[] { "a+b", "b+a" })
            Verify($$"""
                int main(int n){
                    var x=12/n;
                    var a=if(0==n){x}else{11};
                    var b=if(Require(n!=0,0)<n){x}else{13};
                    return {{sum}};
                }
                """);

        Body("var a=if(n!=2){11}else{x};var b=if(n<=2){13}else{x};return a+b;", 0);
        Body("var a=if(n>=2){x}else{11};var b=if(n==2){x}else{13};return a+b;", 1);
        // A post-join use or third arm cannot discard either earlier
        // definition. If x runs first unconditionally, both arms reuse it.
        Body("var a=if(n==2){x}else{11};var b=if(n>2){x}else{13};return a+b+x;", 1);
        Body("var a=if(n==2){x}else{11};var b=if(n==3){x}else{13};var c=if(n==2){x}else{17};return a+b+c;", 1);
        Body("var a=if(n==2){x}else{11};var b=if(n==3){x}else{13};return x+a+b;", 0);
        Body("var a=if(n==2){x}else{11};var b=if(n>2){x}else{13};return if(n==0){x}else{a+b};", 1);

        // A captured value can be demanded from both calls. A
        // computed argument must not be mistaken for a direct input.
        Verify("""
            int main(int n){
                var x=12/n;
                var f=(int k)=>if(k==2){x}else{7};
                return f(n)+f(n&3);
            }
            """);
        Verify("""
            int main(int n){
                var x=12/n;
                var a=if(n==2){x}else{11};
                var f=(int k)=>if(k>2){x}else{13};
                return a+f(n+1);
            }
            """);

        // Tests on separate input cells must not be conflated.
        Verify("""
            record Pair { int a; int b; }
            int main(Pair p) {
                var x=p.a&7;
                var left=if(p.a==2){x}else{11};
                var right=if(p.b>2){x}else{13};
                return left+right;
            }
            """, 1);

        foreach (string limit in new[] { "(-2147483647-1)", "2147483647" })
            Body($"var a=if(n=={limit}){{x}}else{{11}};var b=if(n!={limit}){{x}}else{{13}};return a+b;", 0);
        foreach (string limit in new[] { "(-9223372036854775807L-1L)", "9223372036854775807L" })
            Verify($$"""
                long main(long n){
                    var x=n&7L;
                    var a=if(n=={{limit}}){x}else{11L};
                    var b=if(n!={{limit}}){x}else{13L};
                    return a+b;
                }
                """, 0);

        // A failed or skipped operand must remain behind the original test.
        // A comparison that fails at run time is not a closed constant.
        Verify("int main(int n){var x=12/n;var a=if(n==2){x}else{11};var b=if(n>2){x}else{13};return a+b;}");
        Verify("int main(int n){var x=12/n;var a=if(n==0){x}else{11};var b=if(n>0){x}else{13};return a+b;}");
        Verify("int main(int n){var x=Require(n!=0,n);var a=if(n==0){x}else{1};var b=if(n==1/0){x}else{2};return a+b;}");
        Verify("int main(int n){var x=Require(n!=0,n);var a=if(n==0){x}else{1};var b=if(n>0){x}else{2};return a+b;}");
        Verify("""
            int main(int n){
                var x=12/n;
                var a=if(n==2){if(x>0){x}else{0}}else{3};
                var b=if(n<=2){5}else{if(x>0){x}else{0}};
                return a+b+x;
            }
            """);
    }

    private static void Body(string body, int ready) => Verify("int main(int n){var x=n&7;" + body + "}", ready);

    private static void Verify(string source, int? ready = null)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Exclusive.gv")));
        var plan = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        var image = Cil.EmitNumeric(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
        var method = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;
        if (ready != null)
        {
            int tests = FixedEditCilChecks.Decode(method.GetMethodBody()!.GetILAsByteArray()!)
                .Count(op => op == OpCodes.Brtrue);
            if (tests != ready) throw new Exception($"Expected {ready} ready tests, got {tests} for {source}");
        }
        var run = method.CreateDelegate<Kernel>();
        long[] edges = [int.MinValue, -3, -2, -1, 0, 1, 2, 3, 4, 5, int.MaxValue];
        if (plan.Input == "long") edges = [long.MinValue, .. edges, long.MaxValue];
        foreach (long n in edges)
        {
            if (plan.InputLayout is { } layout)
            {
                object Cell(int field, long v) => layout.Fields[field].Child is { } child
                    ? new PublishedRecord(child.Name, new Dictionary<string, object> { ["n"] = (int)v })
                    : (int)v;
                foreach (long m in edges)
                    Check(new PublishedRecord(layout.Name, new Dictionary<string, object> { ["a"] = Cell(0, n), ["b"] = Cell(1, m) }), [n, m]);
            }
            else Check(plan.Input == "long" ? (object)n : (int)n, [n]);
        }

        void Check(object input, long[] cells)
        {
            (int, long) Reference(bool prepared)
            {
                try { return (0, Convert.ToInt64(prepared ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input))); }
                catch (OverflowException) { return (1, 0); }
                catch (DivideByZeroException) { return (2, 0); }
                catch (ContractException) { return (4, 0); }
            }
            int status = run(cells, out long value);
            var expected = Reference(false);
            if ((status, value) != expected || Reference(true) != expected)
                throw new Exception($"Mismatch for {source} at {string.Join(",", cells)} expected {expected}, got {(status, value)}");
        }
    }
}
