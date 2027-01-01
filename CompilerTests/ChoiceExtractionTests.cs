// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

// Moving a conditional into a helper may change internal occurrence names.
// Keep observable producers and effects at the same sites in main.
internal static class ChoiceExtractionTests
{
    private const int Limit = 40321; // 8! plus one
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Test()
    {
        int pairs = 0, schedules = 0, holds = 0, controls = 0;
        foreach (bool serial in new[] { false, true })
        foreach (var (outer, inner, repeat) in new[]
        {
            (0, 0, false), (0, 1, false), (1, 0, false), (1, 1, false),
            (0, 0, true), (1, 1, true)
        })
        {
            string flag = repeat ? "outer" : "inner";
            string text = (serial ? "serial " : "") + $$"""
                int main(){
                    var outer={{outer}}; var inner={{inner}};
                    var a=read(left); var b=read(right);
                    var result=Pick(outer,{{flag}},a,b);
                    if store(outer){var yes=write(first,result);}else{var no=write(other,result);}
                    return result;
                }
                int Pick(int x,int y,int left,int right){
                    if(x){return left;}else{return Next(y,left,right);}
                }
                int Next(int flag,int left,int right){
                    if(flag){return left;}else{return right;}
                }
                """;
            var emit = new Compilation(SyntaxTree.ParseText(text)).Emit();
            Require(emit.Success, $"Rejected nested helper {text} {string.Join(", ", emit.Diagnostics)}");
            var extracted = emit.Source!;
            var graph = emit.Graph!;
            Validation.CheckTranslation(extracted, graph);

            // Bound form permits nested choices without adding early exits to the grammar.
            var inline = new Source([new Function("main", [], [
                new("outer", "const", Value: outer), new("inner", "const", Value: inner),
                new("a", "read", Resource: "left"), new("b", "read", Resource: "right"),
                new("result", "choose", ["outer", "a", "next"], Body: [], Else: [
                    new("next", "choose", [flag, "a", "b"], Body: [], Else: [])]),
                new("store", "if", ["outer"], Body: [new("yes", "write", ["result"], Resource: "first")],
                    Else: [new("no", "write", ["result"], Resource: "other")])
            ], new() { ["result"] = "result" }) { Serial = serial }]);
            var baseline = Validation.Compile(inline);
            Require(graph.Nodes.Length == 8 && baseline.Nodes.Length == 8, "Unexpected expansion.");
            pairs++;
            string chosen = outer != 0 || inner != 0 ? "main/a" : "main/b";
            foreach (var held in new[] { "main/a", "main/b" })
            {
                var expected = Simulator.Pause(baseline, [], [held]);
                var run = Simulator.Pause(graph, [], [held]);
                // Compare pending and settled operations by lexical expansion position.
                static IEnumerable<string> States(Flow flow, Run prefix) => flow.Nodes.Select(n =>
                    prefix.Trace.SingleOrDefault(f => f.Id == n.Id)?.State ?? "pending");
                Require(Compare.Equal(expected.Observation, run.Observation) &&
                    States(baseline, expected).SequenceEqual(States(graph, run)), $"Changed hold {held} in {text}");
                bool ready = !serial && held != chosen;
                Require(run.Observation.Values.ContainsKey("result") == ready &&
                    run.Observation.Effects.Any(e => e.Op == "write") == ready, "Wrong downstream permission.");
                holds++;
                if (!ready) continue;

                // Negative control forces an eager join at the outer selection.
                string id = graph.Outputs["result"];
                var eager = graph with { Nodes = graph.Nodes.Select(n => n.Id == id ?
                    n with { Success = [held] } : n).ToArray() };
                Verifier.Verify(eager);
                Require(!Simulator.Pause(eager, [], [held]).Observation.Values.ContainsKey("result"),
                    "Eager mutant escaped detection.");
                controls++;
            }
            foreach (var faults in Validation.FaultSets(graph, 4))
            {
                var expected = Reference.Evaluate(inline, faults);
                Require(Compare.Equal(expected, Reference.Evaluate(extracted, faults)), $"Changed reference for {text}");
                if (serial && faults.Any(f => f is "main/a" or "main/b"))
                    Require(expected.Effects.All(e => e.Op != "write"), "Serial write escaped a failed read.");
                foreach (var (source, flow) in new[] { (inline, baseline), (extracted, graph) })
                {
                    bool complete = Simulator.Visit(flow, faults, Limit, run =>
                    {
                        if (!Compare.Equal(expected, run.Observation))
                            throw new InvalidOperationException(Format.Json(new Witness(source, flow, faults, run)));
                        schedules++;
                        return true;
                    });
                    Require(complete, $"Incomplete exploration for {text}");
                }
            }
        }
        Console.WriteLine($"PASS nested extraction, {pairs} pairs, 16 fault sets per pair, {schedules} schedules, " +
            $"{holds} paired holds, {controls} eager controls, complete=true limit={Limit}");
    }
}
