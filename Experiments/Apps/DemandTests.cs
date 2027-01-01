// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Apps;

public static class DemandTests
{
    public static void Test()
    {
        SharedChoices();
        FailureAndSelection();
        IndependentRoots();
        Permissions();
    }

    private static string Id(string name) => $"main/{name}";

    private static Node Op(string name, string op, params string[] inputs) =>
        new(Id(name), "main", "/functions/0/body/0", op, inputs.Select(Id).ToArray(),
            null, op == "read" ? name : null, [], [], []);

    private static Node Read(string name) => Op(name, "read");

    private static Flow Graph(params Node[] nodes) => new(1,
        nodes.Select((node, i) => node with { Location = $"/functions/0/body/{i}" }).ToArray(),
        new() { ["result"] = Id("result") });

    private static void Expect(string scenario, Flow graph, Dictionary<string, Outcome> settled,
        string[] optional, params string[] expected)
    {
        Verifier.Verify(graph);
        var done = settled.ToDictionary(p => Id(p.Key), p => p.Value);
        var actual = Demand.Needed(graph, done, optional.Select(Id).ToHashSet());
        var wanted = expected.Select(Id).ToHashSet();
        if (!actual.SetEquals(wanted))
            throw new InvalidDataException($"Demand {scenario}: missing [{string.Join(", ", wanted.Except(actual))}], " +
                $"unexpected [{string.Join(", ", actual.Except(wanted))}]");
    }

    private static void SharedChoices()
    {
        var graph = Graph(Read("a"), Read("b"), Read("shared"), Read("other"),
            Op("twice", "add", "shared", "shared"),
            Op("left", "select", "a", "twice", "other"),
            Op("right", "select", "b", "other", "twice"),
            Op("result", "add", "left", "right"));

        // Oracle: take the union of reads used by every compatible completion
        // of the two decisions, independently of the planner's graph traversal.
        int?[] states = [null, 0, -1];
        foreach (int? a in states)
        foreach (int? b in states)
        {
            Dictionary<string, Outcome> done = [];
            HashSet<string> needed = ["left", "right", "result"];
            if (a.HasValue) done["a"] = new("ok", a);
            else needed.Add("a");
            if (b.HasValue) done["b"] = new("ok", b);
            else needed.Add("b");

            foreach (int x in new[] { 0, -1 })
            foreach (int y in new[] { 0, -1 })
            {
                if ((a.HasValue && a != x) || (b.HasValue && b != y)) continue;
                if (x != 0 || y == 0) needed.UnionWith(["shared", "twice"]);
                if (x == 0 || y != 0) needed.Add("other");
            }
            Expect($"shared choices a={a?.ToString() ?? "?"}, b={b?.ToString() ?? "?"}",
                graph, done, ["a", "b", "shared", "other"], needed.ToArray());
        }

        // Left has already consumed "other". Right can still need the delayed
        // read until b settles, even though the same value would satisfy it too.
        Dictionary<string, Outcome> partial = new()
        {
            ["a"] = new("ok", 0), ["other"] = new("ok", 5), ["left"] = new("ok", 5)
        };
        Expect("remaining consumer undecided", graph, partial, ["a", "b", "shared", "other"],
            "b", "shared", "twice", "right", "result");
        partial["b"] = new("ok", 1);
        Expect("last consumer released", graph, partial, ["a", "b", "shared", "other"], "right", "result");

        var alias = Graph(Read("flag"), Read("value"), Op("result", "select", "flag", "value", "value"));
        Expect("same read in both arms", alias, new() { ["flag"] = new("ok", 0) },
            ["value"], "value", "result");
    }

    private static void FailureAndSelection()
    {
        var graph = Graph(Read("flag"), Read("bad"), Read("fallback"),
            Op("result", "select", "flag", "bad", "fallback"));
        Dictionary<string, Outcome> done = new() { ["bad"] = new("failed", Error: "unavailable") };
        string[] optional = ["flag", "bad", "fallback"];
        Expect("one arm failed before selection", graph, done, optional, "flag", "fallback", "result");
        done["flag"] = new("failed", Error: "no decision");
        Expect("failed decision releases both arms", graph, done, optional, "result");
        done["flag"] = new("ok", 0);
        Expect("failure in inactive arm", graph, done, optional, "fallback", "result");
        done["flag"] = new("ok", 1);
        Expect("active failure cannot fall back", graph, done, optional, "result");
        done["result"] = new("blocked");
        Expect("blocked output", graph, done, optional);
        done["fallback"] = new("canceled");
        Expect("no resurrection after cancellation", graph, done, optional);
    }

    private static void IndependentRoots()
    {
        var guarded = Graph(Read("result"), Read("flag"), Read("candidate"),
            Op("test", "check", "candidate") with { Guards = [new(Id("flag"), true)] });
        Dictionary<string, Outcome> done = new() { ["result"] = new("ok", 42) };
        string[] optional = ["flag", "candidate"];
        Expect("unresolved check after publication", guarded, done, optional, "flag", "candidate", "test");
        done["flag"] = new("ok", -1);
        Expect("unused active check", guarded, done, optional, "candidate", "test");
        done["flag"] = new("ok", 0);
        Expect("dormant check before skip", guarded, done, optional);
        done["test"] = new("skipped");
        Expect("after skip", guarded, done, optional);

        foreach (string op in new[] { "add", "sub", "mul", "less", "div", "mod" })
        {
            var graph = Graph(Read("result"), Read("x"), Read("y"), Op("unused", op, "x", "y"));
            Expect($"unused {op}", graph, [], ["result", "x", "y"],
                op is "div" or "mod" ? ["result", "x", "y", "unused"] : ["result"]);
        }
        var effects = Graph(Read("result"), Read("ordinary"), Read("delayed"), Read("data"),
            Op("send", "write", "data") with { Resource = "log" }, Op("stop", "fail"));
        Expect("observable roots outlive output", effects, new() { ["result"] = new("ok", 3) },
            ["delayed", "data"], "ordinary", "data", "send", "stop");
    }

    private static void Permissions()
    {
        var pick = Op("result", "select", "flag", "prior", "value");
        Dictionary<string, Outcome> done = new() { ["flag"] = new("ok", 0), ["value"] = new("ok", 7) };
        var free = Graph(Read("flag"), Read("prior"), Read("value"), pick);
        Expect("unselected input", free, done, ["prior"], "result");
        var serial = Graph(Read("flag"), Read("prior"), Read("value"),
            pick with { Success = [Id("prior")] });
        Expect("same input required for serial permission", serial, done, ["prior"], "prior", "result");

        var gate = Graph(Read("flag"), Read("prior") with { Guards = [new(Id("flag"), true)] },
            Read("payload"), Op("result", "add", "payload", "payload") with { Success = [Id("prior")] });
        Expect("skipped predecessor permits consumption", gate,
            new() { ["flag"] = new("ok", 0), ["prior"] = new("skipped") }, ["payload"], "payload", "result");
        Expect("failed predecessor releases payload", gate,
            new() { ["flag"] = new("ok", 1), ["prior"] = new("failed", Error: "io") }, ["payload"], "result");

        var ordered = Graph(Read("prior"),
            Read("result") with { Resource = "prior", Order = [Id("prior")] });
        Expect("ordered read attempts", ordered, [], ["prior"], "prior", "result");
        Expect("order waits for settlement only", ordered, new() { ["prior"] = new("failed", Error: "io") },
            ["prior"], "result");
        var opaque = Graph(Read("result"), Read("prior"), Read("data"), Op("fence", "opaque", "data") with
            { Resource = "*", Order = [Id("result"), Id("prior"), Id("data")] });
        Expect("opaque requires prior attempts after publication", opaque, new() { ["result"] = new("ok", 1) },
            ["prior", "data"], "prior", "data", "fence");
    }
}
