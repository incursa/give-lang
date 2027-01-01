// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LanguageProbes
{
    public static void Check(GiveModule module)
    {
        void Probe(string label, string expected, string source)
        {
            var result = module.Link(SyntaxTree.ParseText(source)).Plan();
            if (!result.Diagnostics.Any(d => d.Code == expected))
                throw new Exception($"Revisit {label}. Expected {expected}, received {string.Join(", ", result.Diagnostics)}");
            Console.WriteLine($"{expected} {label}");
        }
        Probe("legacy fieldless shorthand", "GV2004", "interface Numeric {operation Double;} int Double(Numeric x){return 0;} int main(){return 0;}");
        Probe("missing helper", "GV2011", "interface Seller {int cents; operation Pay;} int main(){return 0;}");
        Probe("unclaimed", "MS3058", "record Raw {long coefficient;int scale;} long main(){var a=Raw(1,0);var b=a.Add(a);return b.coefficient;}");
        Probe("two implementations", "MS5103", "record Price implements AdditiveDecimal {long coefficient;int scale;} Price Add(Price a,Price b){return a;} int main(){return 0;}");
        Probe("operator", "MS5108", "long main(){var a=Decimal(1,0);var b=a+a;return b.coefficient;}");
        object Run(string source)
        {
            var result = module.Link(SyntaxTree.ParseText(source)).Plan();
            if (!result.Diagnostics.IsEmpty || result.Scalar == null)
                throw new Exception($"Expected a scalar plan, received {string.Join(", ", result.Diagnostics)}");
            return ScalarRunner.Run(result.Scalar);
        }
        if (Run("int main(){var a=Attempt(Decimal(1,0));return a.ok;}") is not 1 ||
            Run("Decimal main(){return Decimal(1,0);}") is not PublishedRecord { Type: "Decimal" } amount ||
            amount.Fields["coefficient"] is not 1L || amount.Fields["scale"] is not 0 ||
            Run("DecimalResult main(){return Attempt(Decimal(1,19));}") is not PublishedResult { Error: 4, Value: null })
            throw new Exception("Expected complete Decimal publication and atomic failure on an invalid scale.");
        Console.WriteLine("PASS Decimal attempt, owned result and rejected scale");
        var price = File.ReadAllText("Experiments/DecimalChecks/OverBudget.gv");
        Fee(module, price);
        ReceiptChecks.Run(module);
        Probe("unrelated shared operation", "GV2011", "interface Cost {long coefficient; int scale; operation Add;} int main(){return 0;}");
    }

    private static void Fee(GiveModule module, string source)
    {
        var result = module.Link(SyntaxTree.ParseText(source)).Plan();
        if (result.Transform == null || !result.Diagnostics.IsEmpty)
            throw new Exception("Expected a retained price transform. " + string.Join(", ", result.Diagnostics));
        var plan = TransformPlan.Read(result.Transform.Write());
        if (!plan.Package.UsesRetainedFolds || plan.Package.Definitions.Any(d => d.Plan.Steps.Length > 256))
            throw new Exception("Expected bounded helpers with retained folds.");
        var runner = new EntryRunner(plan.Package.Link([plan.Name], [])[plan.Name], (_, _) =>
            throw new Exception("The price transform is pure."));
        (string Input, object Expected)[] cases = [
            ("0", "0.00"), ("1.00", "1.08"), ("3.00", "3.22"), ("-1.00", "-1.08"), ("-3.00", "-3.22"),
            ("12.340", "13.270"), ("1.", ScalarFailure.Contract), ("9223372036854775807", ScalarFailure.Overflow)
        ];
        foreach (var (input, expected) in cases)
        foreach (bool guided in new[] { false, true })
        {
            object actual;
            try { actual = guided ? runner.Run([input]) : runner.RunChecked([input]); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
            if (!actual.Equals(expected)) throw new Exception($"Price {input}, expected {expected}, got {actual}");
        }
        Console.WriteLine($"PASS price plus fee in {plan.Package.Definitions.Length} retained bodies, {cases.Length} cases per mode");
    }
}
