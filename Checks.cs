// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

internal static class Checks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action operation, string context)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Accepted invalid {context}");
    }

    public static void Test()
    {
        var sample = Frontend.Parse(File.ReadAllText("sample.json"));
        var graph = Validation.Compile(sample);
        var manual = Format.Parse<Flow>(File.ReadAllText("fixtures/graph-valid.json"));
        Validation.CheckTranslation(sample, manual);
        Reject(() => Verifier.Verify(Format.Parse<Flow>(File.ReadAllText("fixtures/graph-invalid-order.json"))), "resource order");
        Reject(() => Format.Parse<Source>("""{"functions":[],"functions":[]}"""), "duplicate key");
        Reject(() => Validation.CheckFaults(graph, ["main/one"]), "pure fault");
        Reject(() => Validation.CheckFaults(graph, ["main/delay","main/delay"]), "duplicate fault");
        Require(!Simulator.Explore(graph, [], 1).Complete, "truncation was hidden");
        var broken = Validation.RemoveSuccess(graph, "main/commit/save", "main/commit/gate");
        Reject(() => Validation.CheckTranslation(sample, broken), "missing success");
        var violation = Simulator.Execute(broken, ["main/delay"]);
        Require(violation.Observation.World["audit"] == 2, "negative control did not publish");
        var witness = new Witness(sample, broken, ["main/delay"], violation);
        Require(!Validation.Replay(Format.Parse<Witness>(Format.Json(witness))).Matches, "mutation escaped replay");
        Reject(() => Validation.Replay(witness with { Run = violation with
            { Observation = violation.Observation with { World = new() } } }), "forged observation");

        var recorded = Format.Parse<Witness>(File.ReadAllText("fixtures/counterexample.json"));
        Require(!Validation.Replay(recorded).Matches && Format.Json(recorded) == Format.Json(witness),
            "published replay fixture drifted");
        Source MainWith(params Step[] body) => new([new("main", [], body, [])]);
        Reject(() => Frontend.Lower(MainWith(new Step("again", "call", Function: "main"))), "recursion");
        Reject(() => Frontend.Lower(MainWith(new Step("db", "read", Resource: "*"))), "wildcard name");
        Reject(() => Frontend.Lower(MainWith(new Step("u", "unmodeled"))), "unknown operation");
        Reject(() => Frontend.Lower(MainWith(new("a", "const", Value: 1), new("a", "fail"))), "duplicate id");
        Reject(() => Frontend.Lower(MainWith(new("a", "const", Value: 0),
            new("b", "if", ["a"], Body: [new("x", "check", ["missing"])]))), "invalid unselected arm");
        Reject(() => Frontend.Lower(MainWith(new("a", "const", Value: 1),
            new("b", "if", ["a"], Body: [new("x", "check", ["a"])]),
            new("c", "check", ["x"]))), "branch escape");

        int schedules = 0, cases = 0;
        var files = Directory.GetFiles("examples", "*.json").Order(StringComparer.Ordinal).Prepend("sample.json").ToArray();
        foreach (var file in files)
        {
            var program = Frontend.Parse(File.ReadAllText(file));
            var flow = Validation.Compile(program);
            Require(flow.Nodes.Count(n => n.Resource != null) <= 10, $"Review fault bound for {file}");
            var sets = Validation.FaultSets(flow, flow.Nodes.Length).ToList();
            Require(sets.Count == 1 << flow.Nodes.Count(n => n.Resource != null), "missing fault combinations");
            foreach (var faults in sets)
            {
                cases++;
                var expected = Reference.Evaluate(program, faults);
                var result = Simulator.Explore(flow, faults, 10000);
                Require(result.Complete && result.Runs.Length > 0, $"incomplete {file}");
                foreach (var run in result.Runs)
                {
                    schedules++;
                    if (!Compare.Equal(expected, run.Observation))
                        throw new InvalidOperationException($"{file}, faults {string.Join(',', faults)}\n{Format.Json(run)}");
                    Require(Validation.Replay(new(program, flow, faults, run)).Matches, "replay mismatch");
                }
            }
        }
        Console.WriteLine($"PASS {cases} fault sets, {schedules} complete schedules replayed over {files.Length} programs");
    }
}
