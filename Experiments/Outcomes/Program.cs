// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Data;

namespace Monad.Outcomes;

internal static class Program
{
    // The caller chooses the recovery policy. A fallback must never mask a
    // conversion error or turn a partially successful run into full success.
    internal static string Display(DataOutcome outcome) => outcome switch
    {
        DataOutcome.Success success => success.Value,
        DataOutcome.Partial partial => $"{partial.Value} (warning: {partial.Faults[0].Message})",
        DataOutcome.Failed { Faults: [{ Node: { Op: "ReadText", Resource: "headline" } }] } =>
            "Offline (cached headline)",
        _ => "Headline unavailable"
    };

    public static async Task Main()
    {
        const string source = """
            text main(text source)
            {
                var remote = ReadText(input.headline);
                var n = Length(source);
                if (n) { return source; }
                else { return remote; }
            }
            """;
        var analysis = DataCompiler.Analyze(SyntaxTree.ParseText(source, "headline.msf"));
        var graph = analysis.Graph ?? throw new InvalidDataException(string.Join(", ", analysis.Diagnostics));

        // An existing local headline makes a supplier unnecessary. Under
        // prefetch, a request may already be underway when the branch resolves.
        foreach (var (input, mode) in new[]
        {
            ("Local headline", DemandMode.Deferred),
            ("Local headline", DemandMode.Prefetch),
            ("", DemandMode.Deferred)
        })
        {
            var report = await DataRuntime.RunAsync(graph, input,
                (_, _) => Task.FromException<string>(new IOException("feed unavailable")), mode: mode);
            var outcome = DataOutcome.From(graph, report);
            Console.WriteLine($"{outcome.GetType().Name}  {Display(outcome)}");
            if (input.Length == 0)
                Tests.Require(outcome is DataOutcome.Failed && Display(outcome) == "Offline (cached headline)",
                    "Missing fallback for selected provider failure.");
            else if (mode == DemandMode.Prefetch)
                Tests.Require(outcome is DataOutcome.Partial && Display(outcome) == "Local headline (warning: feed unavailable)",
                    "Missing partial result warning.");
            else
                Tests.Require(outcome is DataOutcome.Success && Display(outcome) == input,
                    "Deferred execution should not contact the unused provider.");
        }
        await Tests.Run();
    }
}
