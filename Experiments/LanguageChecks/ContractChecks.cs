// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ContractChecks
{
    public static void Test()
    {
        // The first requirement establishes the precondition for the byte
        // read in the second. A bad length must fail before the read.
        const string layout = """
            shape Versioned extends Octets { requires VersionFour; }
            shape Octets { bytes canonical; requires Sixteen; }
            record Raw { bytes canonical; }
            int Sixteen(bytes x){return if(ByteCount(x)-16){0}else{1};}
            int VersionFour(bytes x){return if(ByteAt(x,6)/16-4){0}else{1};}
            int Version(Versioned x){return ByteAt(x.canonical,6)/16;}
            """;
        var shape = Plan(layout + "int main(bytes x){return Version(Raw(x));}");
        var bytes = new byte[16];
        bytes[6] = 0x48;
        Expect(shape, bytes, 4);
        bytes[6] = 0x71;
        Failure(shape, bytes);
        for (int length = 0; length <= 32; length++)
            if (length != 16) Failure(shape, new byte[length]);
        Expect(Plan(layout + "int main(){return if(0){Version(Raw(Byte(0)))}else{9};}"), null, 9);

        const string view = """
            interface Pair extends Positive { long y; requires Smaller; }
            interface Positive { int x; requires Valid; }
            record Both implements Pair { long y; int x; }
            int Valid(int x){return if(0<x){1}else{0};}
            int Smaller(int x,long y){return if(x<y){1}else{0};}
            int First(Positive p){return p.x;}
            int Read(Pair p){return First(p);}
            """;
        // Declaration order differs from storage order, both validators
        // are observed even when only the inherited field is requested.
        var pair = Plan(view + "int main(int x){return Read(Both(4,x));}");
        Expect(pair, 3, 3);
        Failure(pair, -1);
        Failure(pair, 4);
        Expect(Plan(view + "int main(){return First(Both(4,5));}"), null, 5);
        Reject(view.Replace(" implements Pair", "") + "int main(){return Read(Both(4,3));}", "MS3058");

        const string prefix = """
            shape B { int x; requires Forward; requires Probe; }
            record R {int x;}
            int Forward(int x){return x;}
            int Probe(int x){return 1/x;}
            int Read(B b){return b.x;}
            """;
        var ordered = Plan(prefix + "int main(int x){return Read(R(x));}");
        Failure(ordered, 0);
        Expect(ordered, -1, -1);
        Failure(ordered, 2);
        var proven = Plan(prefix + "int main(){return Read(R(1));}");
        Expect(proven, null, 1);
        if (proven.Proof.Checks.Count(d => d.Operation == "Require" && d.Proven) != 2 ||
            ordered.Proof.Checks.Any(d => d.Operation == "Require" && d.Proven))
            throw new InvalidOperationException("Expected proofs only for constant requirements.");
        Expect(Plan(prefix + "int main(){var unused=Read(R(0));return 10;}"), null, 10);
        Failure(Plan(prefix + "serial int main(){var used=Read(R(0));return 10;}"), null);

        const string predicate = "shape C { int x; requires Valid; }";
        foreach (string declarations in new[]
        {
            predicate,
            predicate + "long Valid(int n){return n;}",
            predicate + "int Valid(long n){return 1;}",
            predicate + "int Valid(int x,int y){return 1;}",
            predicate + "serial int Valid(int n){return n;}",
            predicate + "int Valid(int n){return Hidden(n);} serial int Hidden(int n){return n;}",
            "interface A extends Missing { int x; }",
            "shape A extends B {} shape B extends A {}",
            "shape A extends A {}",
            "shape A { int x; } interface B extends A {}",
            "shape A { int x; } shape B extends A { int x; }",
            "record R extends R { int x; }"
        }) Reject(declarations + "int main(){return 0;}", "GV2006");

        string Chain(int n) => "shape R0 { int x; }" +
            string.Concat(Enumerable.Range(1, n-1).Select(i => $"shape R{i} extends R{i-1} {{}}")) +
            "int main(){return 1;}";
        Expect(Plan(Chain(16)), null, 1);
        Reject(Chain(17), "GV2006");
        const string cycle = "shape A {int x; requires Validate;} record R{int x;} " +
            "int Validate(int x){return Read(R(x));}int Read(A a){return a.x;}int main(){return 1;}";
        Reject(cycle, "MS5110");
        var legacy = SyntaxTree.ParseText(predicate + "int Valid(int n){return n;} int main(){return 0;}");
        if (!Binder.Bind(legacy.Root).Diagnostics.Any(d => d.Code == "GV2006"))
            throw new InvalidOperationException("Legacy Flow discarded a requirement.");
        Console.WriteLine("PASS checked contract projections, inherited order, demand, invalid and legacy declarations");
    }

    private static ScalarPlan Plan(string source)
    {
        var tree = SyntaxTree.ParseText(source);
        var analysis = DataCompiler.AnalyzeGive(tree);
        if (!analysis.Diagnostics.IsEmpty || analysis.Scalar is not { } plan || tree.ToFullString() != source)
            throw new InvalidOperationException(string.Join(", ", analysis.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
    }

    private static void Reject(string source, string code)
    {
        var binding = DataCompiler.BindGive(SyntaxTree.ParseText(source));
        if (!binding.Diagnostics.Any(d => d.Code == code) || binding.Diagnostics.Any(d => d.Span.End > source.Length))
            throw new InvalidOperationException($"Missing {code} in {source}: {string.Join(", ", binding.Diagnostics)}");
    }

    private static void Failure(ScalarPlan plan, object? input)
    {
        if (ScalarRunner.TryRun<int>(plan, input) is not ScalarResult<int>.Failure(ScalarFailure.Contract))
            throw new InvalidOperationException("Expected a contract failure.");
        try { ScalarRunner.RunChecked(plan, input); }
        catch (ContractException) { return; }
        throw new InvalidOperationException("Checked execution bypassed a contract.");
    }

    private static void Expect(ScalarPlan plan, object? input, int expected)
    {
        if (!expected.Equals(ScalarRunner.Run(plan, input)) || !expected.Equals(ScalarRunner.RunChecked(plan, input)))
            throw new InvalidOperationException($"Expected {expected}.");
    }
}
