// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BatchChecks
{
    private static (object Value, int RateRequests, int Elements) Price(byte[] quantities, int size)
    {
        int? rate = null;
        int elements = 0, total = 0;
        foreach (byte n in quantities)
        {
            elements++;
            if (n == 0) continue;
            if (n == 255) break;
            if (n == 254) return (ScalarFailure.Contract, rate.HasValue ? 1 : 0, elements);
            if (size == 0) return (ScalarFailure.DivisionByZero, 1, elements);
            rate ??= 120 / size;
            total = checked(total + rate.Value * n);
        }
        return (total, rate.HasValue ? 1 : 0, elements);
    }

    public static void Run()
    {
        Verify("Batch.gv", false);
        Verify("Scan.gv", true);
    }

    private static void Verify(string file, bool loop)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, file)));
        if (result.Scalar == null || !result.Diagnostics.IsEmpty)
            throw new Exception(string.Join("\n", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        int cases = 0, extra = 0;
        byte[] alphabet = [0, 2, 3, 254, 255];
        for (int length = 0, count = 1; length <= 3; length++, count *= alphabet.Length)
        for (int code = 0; code < count; code++)
        foreach (int size in new[] { 0, 4, 200 })
        {
            byte[] data = new byte[length];
            for (int i = 0, index = code; i < length; i++, index /= alphabet.Length)
                data[i] = alphabet[index % alphabet.Length];
            var input = new PublishedRecord("Order", new Dictionary<string, object>
                { ["quantities"] = data, ["packSize"] = size });
            var (expected, calculations, elements) = Price(data, size);
            var label = $"Batch {Convert.ToHexString(data)} / {size}";
            foreach (bool guided in new[] { false, true })
            {
                object actual;
                try { actual = guided ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input); }
                catch (Exception e) when (expected is ScalarFailure failure && ScalarRunner.Classify(e) == failure)
                { continue; }
                if (!actual.Equals(expected)) throw new Exception($"{label} gave {actual}, expected {expected}");
            }
            var trace = ScalarRunner.Trace(plan, input);
            int rates = trace.Events.Count(e => e.Operation == "Div" && e.Phase is "value" or "fault");
            int iterations = trace.Events.Where(e => e.Iteration >= 0).Select(e => e.Iteration).Distinct().Count();
            if (trace.Truncated || rates != calculations || iterations < elements || iterations > length)
                throw new Exception($"{label} had {rates} rate attempts and {iterations} steps, expected {calculations} and {elements}");
            if (iterations > elements) extra++;
            cases++;
        }
        if (cases != 468 || extra != (loop ? 0 : 125)) throw new Exception($"{file}: {extra} unexpected extra visits");
        if (loop) Console.WriteLine($"PASS {cases} foreach orders with exact visited prefixes and shared lazy rates");
        else Console.WriteLine($"PASS {cases} batches across checked, guided and traced runs. Fold visited a suffix after stop in {extra} cases.");
    }
}
