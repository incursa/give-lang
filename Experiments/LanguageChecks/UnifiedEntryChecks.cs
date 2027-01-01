// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class UnifiedEntryChecks
{
    private static void Check(bool value, string detail)
    {
        if (!value) throw new Exception(detail);
    }

    private static ScalarPlan Scalar(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source, "Part.gv"));
        return analysis.Scalar ?? throw new Exception(string.Join(", ", analysis.Diagnostics));
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid package accepted.");
    }

    public static void Test()
    {
        string declaration = "record Amount {int units;} ";
        var make = Scalar(declaration + "Amount main(int n){return Amount(n);}");
        var add = Scalar(declaration + "int main(Amount x){return x.units+5;}");
        var limit = Scalar("int main(int n){return n & 255;}");
        var inc = Scalar("int main(int n){return n+1;}");
        string pin = new('a', 64);
        ScalarComposition Build(string identity) => ScalarComposition.Create([
            new("Make", make, OutputModule: pin), new("Add", add, InputModule: identity),
            new("Limit", limit), new("Inc", inc)
        ], [
            new("M.Make", ["Make"]), new("M.Add", ["Add"]),
            new("M.Bounded", ["Limit", "Inc"]), new("M.Direct", ["Inc"])
        ]);
        var library = Build(pin);
        var bounded = library.Analyze("M.Bounded").Stages[1]!;
        Check(bounded.Checks.Single().Proven && !library.Analyze("M.Direct").Stages[0]!.Checks.Single().Proven
            && !inc.Proof.Checks.Single().Proven, "Context leaked to shared part");
        const string text = """
            namespace Billing;
            import M;
            int Plus(int n){return n+5;}
            public int Restricted(int n) requires (n < 200) ensures (result < 205) { return Plus(n); }
            public int Projection(int n){var a=Make(n & 255);return a.units+10;}
            public int Conditional(int n){return if(n < 200){Restricted(n)}else{n};}
            Amount Snapshot(Amount x){return x;}
            public int Across(int n){return Add(Snapshot(Make(n & 255)));}
            public int Unsafe(int n){return Add(Make(n));}
            public int Mixed(int n){return Plus(n & 255)+Plus(n);}
            public int ReturnFact(int n){return Bounded(n)+5;}
            public int Checked(int n){return Require(n, 1/n);}
            public int Unused(int n){var unused=Direct(n);return 7;}
            public int Selected(int n){var a=if(n){Make(1)}else{Make(2)};return a.units;}
            """;
        var source = new SourceText(text);
        var package = new GivePackage([source], library: library);
        Reject(() => new GivePackage([source], package, Build(new string('b', 64))));
        var bytes = package.Model.Write();
        var model = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(model.Write()), "Unstable package round trip");
        EntryRunner Run(string entry)
        {
            string name = "Billing." + entry;
            return new(model.Link([name], [])[name], (_, _) => throw new Exception("Unexpected callback"));
        }

        var across = Run("Across");
        var direct = Run("Unsafe");
        var mixed = Run("Mixed");
        var restricted = Run("Restricted");
        var conditional = Run("Conditional");
        var projection = Run("Projection");
        var returned = Run("ReturnFact");
        var require = Run("Checked");
        var selected = Run("Selected");
        Check(across.Proof.Scalars.Values.SelectMany(p => p.Stages).SelectMany(p => p!.Checks).Single().Proven,
            "Record fact lost");
        Check(!direct.Proof.Scalars.Values.SelectMany(p => p.Stages).SelectMany(p => p!.Checks).Single().Proven,
            "Unbounded record trusted");
        Check(mixed.Proof.Calls.Values.Count(p => p.Local.Checks.Single().Proven) == 1,
            "Shared helper call contexts merged");
        Check(conditional.Proof.Calls.Values.Single().Local.Checks.First(d => d.Operation == "Require").Proven &&
            !restricted.Proof.Local.Checks.First(d => d.Operation == "Require").Proven, "Guard scope");
        Check(projection.Proof.Local.Checks.Single().Proven && returned.Proof.Local.Checks.Single().Proven,
            "Published range did not return to caller");
        Check(Run("Unused").Run([int.MaxValue]) is 7, "Undemanded scalar call");
        Check(Outcome(require, 0, true) == nameof(ContractException), "Require payload forced before gate");
        Check(Outcome(direct, int.MaxValue, true) == nameof(OverflowException), "Missing checked arithmetic");
        Check(Outcome(restricted, 200, true) == nameof(ContractException), "Missing precondition");
        var random = new Random(736);
        int[] edges = [int.MinValue, -1, 0, 1, 199, 200, int.MaxValue - 5, int.MaxValue - 4, int.MaxValue];
        int checks = 0;
        foreach (int n in edges.Concat(Enumerable.Range(0, 256).Select(_ => (int)random.NextInt64(int.MinValue, 1L + int.MaxValue))))
        {
            foreach (var runner in new[] { across, direct, mixed, restricted, conditional, projection, returned, require, selected })
            {
                Check(Outcome(runner, n, true) == Outcome(runner, n, false), $"Differential failure for {n}");
                checks++;
            }
            Check((int)across.Run([n]) == (n & 255) + 5 && (int)returned.Run([n]) == (n & 255) + 6 &&
                (int)selected.Run([n]) == (n == 0 ? 2 : 1), "Independent numeric oracle");
        }
        Reject(() => new GivePackage([new("namespace F; read int H(int n); public int F(int n) requires(H(n)){return n;}")]));
        Reject(() => new GivePackage([new("namespace F; ordered res(a,a) int H(int n); public int F(int n){return H(n);}")]));
        ProvenPredicateFailure();
        // Bounded proof work on a diamond DAG. Only the chosen path executes.
        var branches = "namespace D; int A0(int n){return n+1;}" + string.Concat(Enumerable.Range(1, 17)
            .Select(i => $"public int A{i}(int n){{return if(n){{A{i-1}(n)}}else{{A{i-1}(n)}};}}"));
        var diamond = new GivePackage([new(branches)]).Model;
        var runnerD = new EntryRunner(diamond.Link(["D.A17"], [])["D.A17"], (_, _) => 0);
        Check(runnerD.Proof.Truncated && runnerD.Run([0]) is 1 &&
            Outcome(runnerD, int.MaxValue, true) == nameof(OverflowException), "Checked fallback");
        Console.WriteLine($"PASS {checks} contextual vs checked calls, shared helpers, guards, record fields and proof budget");
    }

    // The predicate's value is always 1 on success. It must still run,
    // and its fault must prevent publication even across a helper call.
    private static void ProvenPredicateFailure()
    {
        const string source = """
            namespace Test;
            ordered ledger(a,b) int Publish(int n);
            int TestArg(int n){return Require(((1/n)&0)+1,n);}
            public int Main(int n){return Publish(TestArg(n));}
            """;
        var model = EntryPackage.Read(new GivePackage([new(source)]).Model.Write());
        var binding = new HostBinding(model.Analyze("Test.Main").Requirements.Single(), "book");
        int calls = 0;
        var runner = new EntryRunner(model.Link(["Test.Main"], [binding])["Test.Main"],
            (_, args) => { calls++; return args[0]; });
        Check(runner.Proof.Calls.Single().Value.Local.Checks.Single(c => c.Operation == "Require").Proven,
            "Expected predicate proven on success");
        foreach (bool proof in new[] { false, true })
        {
            int before = calls;
            Check(Outcome(runner, 0, proof) == nameof(DivideByZeroException) && calls == before,
                "Faulting predicate bypassed");
            Check(Outcome(runner, 123, proof) == "123" && calls == before + 1, "Publication after recovery");
        }
    }

    private static string Outcome(EntryRunner runner, int n, bool proof)
    {
        try { return (proof ? runner.Run([n]) : runner.RunChecked([n])).ToString()!; }
        catch (Exception e) when (e is ArithmeticException or CompositionException or ContractException)
        { return e.GetBaseException().GetType().Name; }
    }
}
