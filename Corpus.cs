// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

internal static class Corpus
{
    private sealed record Entry(string Name, Source Source, Scenario[] Cases);
    private sealed record Scenario(string[] Faults, Observation Expected);

    public static void Test()
    {
        foreach (var path in Directory.GetFiles("fixtures", "graph-invalid*.json"))
        {
            var malformed = Format.Parse<Flow>(File.ReadAllText(path));
            try { Verifier.Verify(malformed); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException($"Expected structural rejection of {path}.");
        }
        foreach (var path in Directory.GetFiles("fixtures", "graph-valid*.json"))
            Verifier.Verify(Format.Parse<Flow>(File.ReadAllText(path)));

        var corpus = Format.Parse<Entry[]>(File.ReadAllText("fixtures/oracle.json"));
        int cases = 0, schedules = 0;
        foreach (var entry in corpus)
        {
            var graph = Validation.Compile(entry.Source);
            foreach (var scenario in entry.Cases)
            {
                cases++;
                string context = $"{entry.Name} [{string.Join(", ", scenario.Faults)}]";
                var reference = Reference.Evaluate(entry.Source, scenario.Faults);
                if (!Compare.Equal(scenario.Expected, reference))
                    throw new InvalidDataException($"Unexpected source result for {context}: {Format.Json(reference)}");
                bool complete = Simulator.Visit(graph, scenario.Faults, 10000, run =>
                {
                    schedules++;
                    if (!Compare.Equal(scenario.Expected, run.Observation))
                        throw new InvalidDataException($"Divergence for {context}: {Format.Json(run)}");
                    Explain.Render(graph, run);
                    return true;
                });
                if (!complete) throw new InvalidDataException($"Incomplete search for {context}");
            }
        }
        Console.WriteLine($"PASS {corpus.Length} oracle programs, {cases} scenarios, {schedules} schedules explained");

        Snapshot("sample.json", "sample", []);
        Snapshot("sample.json", "early", [], Format.Parse<string[]>(File.ReadAllText("fixtures/early-order.json")));
        Snapshot("fixtures/explain-effects-input.txt", "effects", ["main/z"]);
    }

    private static void Snapshot(string path, string name, string[] faults, string[]? order = null)
    {
        var graph = Validation.Compile(Frontend.Parse(File.ReadAllText(path)));
        var text = Explain.Render(graph, Simulator.Execute(graph, faults, order));
        var expected = File.ReadAllText($"fixtures/explain-{name}.txt").ReplaceLineEndings("\n");
        if (text.TrimEnd() != expected.TrimEnd())
            throw new InvalidDataException($"Stale explanation fixture '{name}'.");
    }
}
