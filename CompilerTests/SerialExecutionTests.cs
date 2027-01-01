// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

/// <summary>Execution contracts checked independently of the text parser and binder.</summary>
public static class SerialExecutionTests
{
    public static void Test()
    {
        var batch = new Batch();
        ResourceSettlement(batch);
        ProcessOrder(batch);
        CallBoundaries(batch);
        Forwarding(batch);
        MissingArgument(batch);
        MixedBlocks(batch);
        Console.WriteLine($"PASS serial execution, {batch.Programs} programs including wrappers, " +
            $"{batch.Scripts} fault sets, {batch.Schedules} schedules");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Node At(Flow graph, string id) => graph.Nodes.Single(n => n.Id == id);
    private static string State(Run run, string id) => run.Trace.Single(f => f.Id == id).State;
    private static bool Before(Run run, string first, string second) =>
        Array.FindIndex(run.Trace, f => f.Id == first) < Array.FindIndex(run.Trace, f => f.Id == second);

    private sealed class Batch
    {
        public int Programs, Scripts, Schedules;

        // Also replace each marked body with one explicit serial region. The
        // wrapper's reserved path segment is the only allowed trace difference.
        public Flow Check(Source input, Action<string[], Run[]> assert)
        {
            var source = Frontend.Parse(Format.Json(input));
            Require(source.Functions.Select(f => f.Serial).SequenceEqual(input.Functions.Select(f => f.Serial)),
                "Lost function seriality in JSON.");
            var graph = Validation.Compile(source);
            Programs++;
            Source? wrapped = null;
            Flow? other = null;
            if (source.Functions.Any(f => f.Serial))
            {
                wrapped = new(source.Functions.Select(f => !f.Serial ? f : f with
                {
                    Serial = false, Body = [new("_serial", "serial", Body: f.Body)]
                }).ToArray());
                other = Validation.Compile(wrapped);
                Programs++;
                Require(other.Nodes.Select(n => Unwrap(n.Id)).SequenceEqual(graph.Nodes.Select(n => n.Id)),
                    "A serial function changed the expanded occurrences.");
            }

            foreach (var faults in Validation.FaultSets(graph, graph.Nodes.Length))
            {
                var runs = Explore(source, graph, faults);
                assert(faults, runs);
                if (other == null) continue;
                var mapped = faults.Select(id => other.Nodes.Single(n => Unwrap(n.Id) == id).Id).ToArray();
                var alternate = Explore(wrapped!, other, mapped);
                Require(runs.Length == alternate.Length && runs.Select(Format.Json).ToHashSet()
                    .SetEquals(alternate.Select(r => Unwrap(Format.Json(r)))),
                    $"Serial wrapper changed eligible choices, states or observations for [{string.Join(',', faults)}].");
            }
            return graph;

            static string Unwrap(string value) => value.Replace("/_serial/", "/", StringComparison.Ordinal);
        }

        private Run[] Explore(Source source, Flow graph, string[] faults)
        {
            Require(graph.Nodes.Length <= 6, "Review the six-node schedule bound.");
            var expected = Reference.Evaluate(source, faults);
            var result = Simulator.Explore(graph, faults, 721);
            Require(result.Complete && result.Runs.Length > 0, "Incomplete serial exploration.");
            Scripts++;
            Schedules += result.Runs.Length;
            foreach (var run in result.Runs)
                if (!Compare.Equal(expected, run.Observation))
                    throw new InvalidOperationException($"Serial mismatch.\n{Format.Json(new Witness(source, graph, faults, run))}");
            return result.Runs;
        }
    }

    private static void ResourceSettlement(Batch batch)
    {
        const string original = """
            {"functions":[{"name":"main","parameters":[],"body":[
              {"id":"a","op":"read","resource":"db"},
              {"id":"b","op":"read","resource":"db"}],"returns":{"result":"b"}}]}
            """;
        var source = Frontend.Parse(original);
        var main = source.Functions.Single();
        Require(!main.Serial && !Format.Json(source).Contains("\"serial\"", StringComparison.Ordinal),
            "Default must preserve v0 JSON.");
        foreach (bool serial in new[] { false, true })
        {
            string flag = serial ? "true" : "false";
            string explicitFlag = original.Replace("\"name\"", $"\"serial\":{flag},\"name\"", StringComparison.Ordinal);
            var marked = Frontend.Parse(explicitFlag);
            Require(marked.Functions[0].Serial == serial, "Ignored explicit serial flag.");
            var graph = batch.Check(marked, (faults, runs) =>
            {
                bool blocked = serial && faults.Contains("main/a");
                var run = runs.Single();
                Require(Before(run, "main/a", "main/b") &&
                    State(run, "main/b") == (blocked ? "blocked" : faults.Contains("main/b") ? "failed" : "ok") &&
                    run.Observation.Effects.Length == (blocked ? 1 : 2),
                    "Same-name ordering must require settlement, seriality must require success.");
            });
            var b = At(graph, "main/b");
            Require(b.Order is ["main/a"] && (serial ? b.Success is ["main/a"] : b.Success.Length == 0),
                "Resource and success edges were conflated.");
        }
    }

    private static void ProcessOrder(Batch batch)
    {
        const string validate = "main/process/validate/check", ship = "main/process/ship/save",
            confirm = "main/process/confirm/send";
        // Only confirmation is returned. Ignoring the first two values does
        // not discard either attempt or its obligation to a serial successor.
        foreach (bool serial in new[] { false, true })
        {
            Source source = new([
                new("main", [], [
                    new("raw", "const", Value: 7), new("id", "copy", ["raw"]),
                    new("process", "call", ["id"], Function: "ProcessOrder")
                ], new() { ["result"] = "process.result" }),
                new("ProcessOrder", ["id"], [
                    new("validate", "call", ["id"], Function: "ValidatePayment"),
                    new("ship", "call", ["id"], Function: "ShipOrder"),
                    new("confirm", "call", ["id"], Function: "SendConfirmation")
                ], new() { ["result"] = "confirm.result" }) { Serial = serial },
                new("ValidatePayment", ["id"], [new("check", "read", Resource: "payment")],
                    new() { ["result"] = "check" }),
                new("ShipOrder", ["id"], [new("save", "write", ["id"], Resource: "shipping")],
                    new() { ["result"] = "save" }),
                new("SendConfirmation", ["id"], [new("send", "write", ["id"], Resource: "mail")],
                    new() { ["result"] = "send" })
            ]);
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool allowShip = !serial || !faults.Contains(validate);
                bool allowConfirm = allowShip && (!serial || !faults.Contains(ship));
                foreach (var run in runs)
                {
                    CheckAttempt(validate, true);
                    CheckAttempt(ship, allowShip);
                    CheckAttempt(confirm, allowConfirm);
                    bool sent = allowConfirm && !faults.Contains(confirm);
                    Require(run.Observation.Values.ContainsKey("result") == sent &&
                        (!sent || run.Observation.Values["result"] == 7), "Incorrect confirmation result.");
                    if (serial)
                        Require((!allowShip || Before(run, validate, ship)) &&
                            (!allowConfirm || Before(run, ship, confirm)), "Premature serial attempt.");

                    void CheckAttempt(string id, bool allowed)
                    {
                        bool fault = faults.Contains(id);
                        Require(State(run, id) == (!allowed ? "blocked" : fault ? "failed" : "ok") &&
                            run.Observation.Effects.Count(e => e.Id == id) == (allowed ? 1 : 0) &&
                            run.Observation.Failures.Any(f => f.Id == id) == (allowed && fault),
                            $"Wrong attempt or failure at {id}.");
                    }
                }
                if (!serial)
                    Require(runs.Any(r => Before(r, confirm, ship) && Before(r, ship, validate)),
                        "Default helper calls lost reverse completion order.");
            });
            Require(At(graph, ship).Inputs is ["main/id"] && At(graph, confirm).Order.Length == 0 &&
                (serial ? At(graph, ship).Success is [validate] && At(graph, confirm).Success is [validate, ship]
                    : graph.Nodes.All(n => n.Success.Length == 0)), "Wrong cross-call permissions.");
        }
    }

    private static void CallBoundaries(Batch batch)
    {
        bool[] modes = [false, true];
        foreach (bool nested in modes)
        foreach (bool caller in modes)
        foreach (bool helper in modes)
        {
            Function main = new("main", [], [
                new("work", "call", Function: nested ? "relay" : "make"),
                new("publish", "write", ["work.result"], Resource: "audit")
            ], new() { ["available"] = "work.result", ["published"] = "publish" }) { Serial = caller };
            Function relay = new("relay", [], [new("inner", "call", Function: "make")],
                new() { ["result"] = "inner.result" });
            Function make = new("make", [], [
                new("v", "const", Value: 7), new("load", "read", Resource: "db")
            ], new() { ["result"] = "v" }) { Serial = helper };
            Source source = new(nested ? [main, relay, make] : [main, make]);
            string prefix = nested ? "main/work/inner/" : "main/work/";
            string value = prefix + "v", load = prefix + "load";
            const string publish = "main/publish";
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool blocked = caller && faults.Contains(load);
                // A known blocker can settle publish even while v is pending.
                int count = caller ? (helper ? 1 : blocked ? 3 : 2) : (helper ? 2 : 3);
                Require(runs.Length == count && runs.Any(r => Before(r, load, value)) == !helper &&
                    runs.Any(r => Before(r, publish, load)) == !caller,
                    $"Call boundary changed overlap, nested={nested} caller={caller} helper={helper}.");
                foreach (var run in runs)
                {
                    bool saved = !blocked && !faults.Contains(publish);
                    Require(run.Observation.Values.GetValueOrDefault("available") == 7 &&
                        run.Observation.Values.ContainsKey("published") == saved &&
                        run.Observation.World.ContainsKey("audit") == saved &&
                        run.Observation.Effects.Any(e => e.Id == publish) == !blocked &&
                        (State(run, publish) == "blocked") == blocked, "Unrelated load hid a result or leaked a write.");
                }
            });
            Require(graph.Outputs["available"] == value && At(graph, publish).Inputs.SequenceEqual([value]) &&
                At(graph, publish).Success.SequenceEqual(caller ? [value, load] : Array.Empty<string>()) &&
                At(graph, load).Success.SequenceEqual(helper ? [value] : Array.Empty<string>()),
                "Seriality crossed a function boundary.");
            if (!nested && caller && !helper) DeletionControl(source, graph, value, load, publish);
        }
    }

    private static void DeletionControl(Source source, Flow graph, string value, string load, string publish)
    {
        var broken = Validation.RemoveSuccess(graph, publish, load);
        Verifier.Verify(broken);
        Require(!Validation.SameGraph(graph, broken), "Success deletion escaped canonical comparison.");
        // Equal observations alone cannot reject the early attempt.
        string[] order = [value, publish, load];
        var early = Simulator.Execute(broken, [], order);
        Require(!Simulator.Execute(graph, []).Trace[1].Eligible.Contains(publish) &&
            Compare.Equal(early.Observation, Reference.Evaluate(source, [])), "Missing early-attempt control.");
        string[] faults = [load];
        var leak = Simulator.Execute(broken, faults, order);
        Witness witness = new(source, broken, faults, leak);
        Require(leak.Observation.World.GetValueOrDefault("audit") == 7 &&
            !Validation.Replay(Format.Parse<Witness>(Format.Json(witness))).Matches,
            "Success deletion escaped behavioral replay.");
    }

    private static void Forwarding(Batch batch)
    {
        const string gate = "main/dispatch/gate", port = "main/dispatch/pass/$port/out";
        foreach (bool serial in new[] { false, true })
        {
            Source source = new([
                new("main", [], [
                    new("x", "const", Value: 7), new("dispatch", "call", ["x"], Function: "dispatch"),
                    new("write", "write", ["dispatch.via"], Resource: "log")
                ], new() { ["raw"] = "dispatch.raw", ["via"] = "dispatch.via" }),
                new("dispatch", ["arg"], [
                    new("gate", "read", Resource: "db"), new("pass", "call", ["arg"], Function: "identity")
                ], new() { ["raw"] = "arg", ["via"] = "pass.out" }) { Serial = serial },
                new("identity", ["x"], [], new() { ["out"] = "x" })
            ]);
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool enabled = !serial || !faults.Contains(gate);
                foreach (var run in runs)
                    Require(run.Observation.Values.GetValueOrDefault("raw") == 7 &&
                        run.Observation.Values.ContainsKey("via") == enabled &&
                        run.Observation.Effects.Any(e => e.Id == "main/write") == enabled,
                        "A disabled call leaked its port or suppressed its caller's independent export.");
            });
            Require(graph.Outputs["raw"] == "main/x" && graph.Outputs["via"] == (serial ? port : "main/x") &&
                (!serial || At(graph, port) is { Op: "copy", Inputs: ["main/x"], Success: [gate] }),
                "Forwarded result lost its call-site permission.");
        }
    }

    private static void MissingArgument(Batch batch)
    {
        // The early port may be consumed before the other argument settles.
        // A later serial sibling also needs the unused forwarded export.
        const string load = "main/load", send = "main/send", save = "main/work/save",
            early = "main/work/pair/$port/early", late = "main/work/pair/$port/late";
        Source source = new([
            new("main", [], [
                new("x", "const", Value: 7), new("load", "read", Resource: "db"),
                new("work", "call", ["x", "load"], Function: "work"),
                new("send", "write", ["work.out"], Resource: "mail")
            ], new() { ["available"] = "work.out" }),
            new("work", ["x", "y"], [
                new("pair", "call", ["x", "y"], Function: "pair"),
                new("save", "write", ["pair.early"], Resource: "audit")
            ], new() { ["out"] = "pair.early" }) { Serial = true },
            new("pair", ["a", "b"], [], new() { ["early"] = "a", ["late"] = "b" })
        ]);
        var graph = batch.Check(source, (faults, runs) =>
        {
            Require(runs.Any(r => Before(r, send, load)), "Ready export waited for its sibling input.");
            foreach (var run in runs)
                Require(run.Observation.Values["available"] == 7 && State(run, early) == "ok" &&
                    run.Observation.Effects.Any(e => e.Id == send) &&
                    run.Observation.Effects.Any(e => e.Id == save) == !faults.Contains(load) &&
                    (State(run, late) == "blocked") == faults.Contains(load),
                    "A missing forwarded argument lost its serial obligation or hid an independent port.");
        });
        Require(At(graph, save) is { Inputs: [early], Success: [early, late] } &&
            At(graph, send) is { Inputs: [early], Success: [] }, "Result readiness and completion were conflated.");
    }

    private static void MixedBlocks(Batch batch)
    {
        const string check = "main/group/chain/check", save = "main/group/chain/save",
            value = "main/group/v", skipped = "main/choose/stop", finish = "main/finish";
        Source source = new([new Function("main", [], [
            new("group", "par", Body: [
                new("v", "const", Value: 7),
                new("chain", "serial", Body: [
                    new("check", "read", Resource: "db"), new("save", "read", Resource: "db")
                ])
            ]),
            new("choose", "if", ["v"], Body: [], Else: [new("stop", "fail")]),
            new("finish", "write", ["v"], Resource: "log")
        ], new() { ["available"] = "v" }) { Serial = true }]);
        var graph = batch.Check(source, (faults, runs) =>
        {
            bool allowed = !faults.Contains(check) && !faults.Contains(save);
            Require(runs.Any(r => Before(r, check, value)) && runs.Any(r => Before(r, value, check)),
                "Serial function serialized a par region.");
            foreach (var run in runs)
                Require(State(run, skipped) == "skipped" && run.Observation.Values["available"] == 7 &&
                    run.Observation.Effects.Any(e => e.Id == save) == !faults.Contains(check) &&
                    run.Observation.Effects.Any(e => e.Id == finish) == allowed,
                    "Nested serial failure or skipped branch changed outer permission.");
        });
        Require(At(graph, check).Success.Length == 0 && At(graph, save) is { Order: [check], Success: [check] } &&
            At(graph, skipped).Guards is [{ Id: value, Nonzero: false }] &&
            At(graph, finish).Success is [value, check, save, skipped], "Mixed region edges changed.");
    }
}
