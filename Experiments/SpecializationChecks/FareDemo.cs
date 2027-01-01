// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FareDemo
{
    public static void Run()
    {
        var source = GiveModule.Create("Transit", [Load("Tariff.gv")]);
        byte[] bytes = source.Write();
        string pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var caller = SyntaxTree.ParseGiveText(Load("Trip.gv"));
        var direct = Link(source);
        var saved = Link(GiveModule.Read(bytes, pin));
        if (direct.Write() != saved.Write()) throw new Exception("Source and pinned plans differ.");
        Console.WriteLine($"Transit pin {pin}");
        Show(direct, "Source");
        Show(ScalarPlan.Read(Encoding.UTF8.GetBytes(saved.Write())), "Pinned");

        ScalarPlan Link(GiveModule library)
        {
            var model = library.Link(caller).Plan();
            return model.Scalar ?? throw new InvalidDataException(string.Join(", ", model.Diagnostics));
        }
        static SourceText Load(string name) =>
            new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fares", name)), name);
    }

    private static void Show(ScalarPlan plan, string route)
    {
        var tariff = new Dictionary<string, object> { ["cost"] = 30, ["rides"] = 3 };
        var original = new ScalarBinding(plan, tariff);
        Console.WriteLine(route);
        foreach (var row in original.Inspect())
            Console.WriteLine($"  #{row.Slot} {row.Operation}  value [{string.Join(", ", row.ValueFields)}]  " +
                $"including control [{string.Join(", ", row.RequiredFields)}]  reusable={row.Eligible}");
        var prediction = Division(original);
        if (prediction.Executions != 0 || prediction.Reuses != 0 ||
            !prediction.ValueFields.SequenceEqual(["cost", "rides"]) ||
            !prediction.RequiredFields.SequenceEqual(["cost", "rides", "eligible"]))
            throw new Exception("Invalid prediction or speculative evaluation.");
        int ordinary = 0;
        Trip(original, 3, false, 2, 0, 0, 0);
        Trip(original, 3, true, 2, 20, 1, 0);
        Trip(original, 3, true, 4, 40, 1, 1);
        if (ordinary != 2) throw new Exception("Unexpected checked division count.");
        Console.WriteLine($"  First three trips used {ordinary} ordinary divisions and {Division(original).Executions} bound.");
        tariff["rides"] = 2;
        var revised = new ScalarBinding(plan, tariff);
        Trip(revised, 2, true, 2, 30, 1, 0);
        Trip(original, 3, true, 2, 20, 1, 2);
        Trip(original, 3, false, 2, 0, 1, 2);
        tariff["rides"] = 0;
        var broken = new ScalarBinding(plan, tariff);
        Trip(broken, 0, false, 2, 0, 0, 0);
        Trip(broken, 0, true, 2, ScalarFailure.DivisionByZero, 1, 0);
        Trip(broken, 0, true, 4, ScalarFailure.DivisionByZero, 2, 0);

        static ScalarWork Division(ScalarBinding binding) => binding.Inspect().Single(w => w.Operation == "Div");

        void Trip(ScalarBinding binding, int rides, bool eligible, int quantity, object expected, int runs, int hits)
        {
            var request = new Dictionary<string, object> { ["eligible"] = eligible, ["quantity"] = quantity };
            var input = new PublishedRecord("Trip", new Dictionary<string, object>(request)
                { ["cost"] = 30, ["rides"] = rides });
            var reference = ScalarRunner.TraceChecked(plan, input);
            if (reference.Truncated || reference.Failure != (expected as ScalarFailure?) ||
                (reference.Failure == null && reference.Events.Single(e => e.Slot == plan.Body.Result).Value != expected.ToString()))
                throw new Exception("Unexpected ordinary checked result.");
            int divisions = reference.Events.Count(e => e.Operation == "Div" && e.Phase is "value" or "fault");
            ordinary += divisions;
            object result;
            try { result = binding.RunChecked(request); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { result = fault; }
            var div = Division(binding);
            var mul = binding.Inspect().Single(w => w.Operation == "Mul");
            if (!result.Equals(expected) || divisions != (eligible ? 1 : 0) || !div.Eligible || mul.Eligible ||
                div.Executions != runs || div.Reuses != hits || mul.Reuses != 0 ||
                mul.Executions != (rides == 0 ? 0 : runs + hits))
                throw new Exception("Unexpected bound result or work.");
            Console.WriteLine($"  30/{rides} eligible={eligible,-5} quantity={quantity} -> {result,-14} " +
                $"ordinary Div {divisions}   binding totals  Div {div.Executions}, hits {div.Reuses}, Mul {mul.Executions}");
        }
    }
}
