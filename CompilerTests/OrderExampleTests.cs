// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class OrderExampleTests
{
    public static void Test()
    {
        // The same six helper completion orders must survive a source-level reorder.
        const string file = "examples/typed/order-summary.msf";
        var original = File.ReadAllText(file);
        const string goods = "var goods = PriceGoods(count);";
        const string taxes = "var taxes = CalculateTaxes(count);";
        int first = original.IndexOf(goods, StringComparison.Ordinal);
        int last = original.IndexOf(taxes, StringComparison.Ordinal);
        Require(first >= 0 && last > first, "summary reorder fixture");
        string swapped = original[..first] + taxes + original[(first + goods.Length)..last] +
            goods + original[(last + taxes.Length)..];
        var orders = Schedules(original);
        Require(orders.Count == 70 && orders.SetEquals(Schedules(swapped)), "reordering changed permitted traces");

        const string process = "examples/typed/process-order.msf";
        const string fault = "main/receipt/validation/paid";
        var program = Input.Read(process);
        var summaries = EffectAnalysis.Analyze(Input.ReadSource(process));
        var summary = summaries.Single(s => s.Function == "ProcessOrder");
        Require(summary is { Serial: true, MayFail: true, Opaque: false }
            && summary.MayWrite.SequenceEqual(["confirmation", "payment", "shipping"]), "serial summary");
        Require(!summaries.Single(s => s.Function == "main").Serial, "serial leaked into caller");
        var failed = Simulator.Execute(program.Graph, [fault]);
        Require(failed.Observation is { Effects: [{ Id: fault, Error: "injected" }], World.Count: 0 }
            && Compare.Equal(Reference.Evaluate(program.Source, [fault]), failed.Observation), "missing success gate");
        var witness = new Witness(program.Source, program.Graph, [fault], failed);
        Require(Validation.Replay(Format.Parse<Witness>(Format.Json(witness))).Matches, "typed witness drift");

        var invalid = new Compilation(SyntaxTree.ParseText(Input.ReadText("fixtures/typed/swapped-ids.msf"))).Emit();
        Require(invalid is { Source: null, Graph: null, Diagnostics: [{ Code: "MS3040" }, { Code: "MS3040" }] },
            "both swapped argument sites must be diagnosed");
        Console.WriteLine($"PASS typed summary, {orders.Count} schedules unchanged after reordering, serial failure and ID checks");
    }

    private static HashSet<string> Schedules(string text)
    {
        var emit = new Compilation(SyntaxTree.ParseText(text)).Emit();
        Require(emit.Success, "could not compile summary");
        var source = emit.Source!;
        var graph = emit.Graph!;
        Validation.CheckTranslation(source, graph);
        var expected = Reference.Evaluate(source, []);
        Require(expected.Values["result"] == 21 && expected.Effects.Length == 0, "summary result");
        var orders = new HashSet<string>(StringComparer.Ordinal);
        var completions = new HashSet<string>(StringComparer.Ordinal);
        bool complete = Simulator.Visit(graph, [], 1000, run =>
        {
            Require(Compare.Equal(run.Observation, expected), "summary changed with schedule");
            Require(orders.Add(string.Join(",", run.Trace.Select(t => t.Id))), "duplicate schedule");
            completions.Add(string.Join(",", run.Trace.Where(t => t.Id.EndsWith("/charge", StringComparison.Ordinal))
                .Select(t => t.Id)));
            return true;
        });
        Require(complete && completions.Count == 6, "unexpected cross-call dependency");
        return orders;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Order examples: {message}");
    }
}
