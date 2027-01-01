// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static partial class GeneratedChecks
{
    private enum Mutation { None, DisabledPort, MissingSuccess }
    private const string Gate = "main/s/c/choose/gate";
    private const string Port = "main/s/c/p/$port/value";

    // Start with an indirect argument and an irrelevant arm. Removing the check
    // requires rewriting its use first. Both original programs have six nodes.
    private static Source Control(Mutation mutation)
    {
        bool disabled = mutation == Mutation.DisabledPort;
        Step x = new("x", "const", Value: 1);
        Step alias = new("alias", "check", ["x"]);
        Step choose = new("choose", "if", [disabled ? "x" : "a"],
            Body: [disabled ? new("stop", "fail") : new("gate", "read", Resource: "db")],
            Else: [new("spare", "read", Resource: "db")]);
        Step inner = new("p", "call", ["a"], Function: "pass");
        Step call = new("c", "call", ["alias"], Function: "relay");
        Step publish = new("publish", "write", ["c.first"], Resource: "log");
        Step serial = new("s", "serial", Body: disabled ? [choose, call] : [call, publish]);
        return new([
            new("main", [], disabled ? [x, alias, serial, publish] : [x, alias, serial],
                new() { ["forwarded"] = "c.first" }),
            new("relay", ["a"], disabled ? [inner] : [inner, choose], new() { ["first"] = "p.value" }),
            Pass
        ]);
    }

    private static Flow? Mutate(Flow graph, Mutation mutation)
    {
        if (mutation == Mutation.None) return graph;
        if (mutation == Mutation.MissingSuccess)
        {
            // Keep the observed port and the payload tied to the same helper
            // result. Replacing both with a constant would lose the partial result.
            string output = graph.Outputs["forwarded"];
            return output.StartsWith("main/s/c/", StringComparison.Ordinal) &&
                graph.Nodes.Any(n => n.Id == "main/s/publish" && n.Inputs.Contains(output) && n.Success.Contains(Gate))
                ? Validation.RemoveSuccess(graph, "main/s/publish", Gate) : null;
        }

        // Recreate the old alias lowering. Remove the permission copy and route
        // both the returned value and its external consumer to the raw argument.
        var copy = graph.Nodes.SingleOrDefault(n => n.Id == Port);
        if (copy == null || graph.Outputs["forwarded"] != Port ||
            !graph.Nodes.Any(n => n.Id == "main/publish" && n.Inputs.Contains(Port))) return null;
        return graph with
        {
            Nodes = graph.Nodes.Where(n => n != copy).Select(n => n.Id == "main/publish"
                ? n with { Inputs = copy.Inputs } : n).ToArray(),
            Outputs = new() { ["forwarded"] = copy.Inputs[0] }
        };
    }

    private static void Regression(Finding reduced, Mutation mutation)
    {
        var (source, graph, faults, run) = reduced.Witness;
        bool disabled = mutation == Mutation.DisabledPort;
        string target = disabled ? "main/publish" : "main/s/publish";
        string[] expectedFaults = disabled ? [] : [Gate];
        var canonical = Validation.Compile(source);
        // Both controls must lose the extra arm and the indirect argument.
        if (canonical.Nodes.Length != 4 || !faults.SequenceEqual(expectedFaults) ||
            reduced.Issue != new Issue("unauthorized-attempt", target) ||
            run.Observation.World.GetValueOrDefault("log") != 1 ||
            run.Observation.Values.GetValueOrDefault("forwarded") != 1 ||
            Format.Json(graph) == Format.Json(canonical))
            throw new InvalidOperationException($"Unexpected reduced {mutation} witness. {Format.Json(reduced)}");

        // Simulate a shared bug by feeding the actual observation as the oracle.
        if (Diagnose(source, run, run.Observation) != reduced.Issue)
            throw new InvalidOperationException($"Agreement concealed {mutation}.");

        if (disabled)
        {
            // With no write to expose the leak, publication itself must fail.
            var main = source.Functions[0];
            var onlyPort = source with { Functions = [main with { Body = main.Body[..^1] }, .. source.Functions[1..]] };
            var alias = graph with { Nodes = graph.Nodes[..^1] };
            var leak = Simulator.Execute(alias, []);
            if (Diagnose(onlyPort, leak, leak.Observation) != new Issue("unauthorized-port", "forwarded"))
                throw new InvalidOperationException("Undetected publication from a disabled call.");
        }
        else
        {
            // Without injection, the missing edge permits the write to run early
            // even though the drained observations still agree.
            var early = Script(source, graph, [], new(), new("premature-attempt", target));
            if (early == null || !Validation.Replay(early.Witness).Matches)
                throw new InvalidOperationException("Missed a premature write with equal observations.");
        }

        Observation fixedResult = disabled
            ? new([], [], [new("main/s/choose/stop", "explicit")], [])
            : new(new() { ["forwarded"] = 1 }, [new(Gate, "db", "read", null, "injected")],
                [new(Gate, "injected")], []);
        if (!Compare.Equal(fixedResult, Reference.Evaluate(source, faults)) ||
            !Compare.Equal(fixedResult, Simulator.Execute(canonical, faults).Observation))
            throw new InvalidOperationException($"Canonical {mutation} regression.");
    }
}
