// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static class Adversarial
{
    // At most six primitives per fixture. Even 6! schedules fit below the cap.
    private const int Limit = 721;

    public static void Test()
    {
        Extraction();
        Sharing();
        NestedGuards();
        SerialCompletion();
        SerialAliases();
        ResourceOrdering();
        OpaqueFence();
        MissingPermissions();
    }

    private static Source ProgramOf(Step[] body, Dictionary<string, string> returns, params Function[] helpers) =>
        new([new("main", [], body, returns), .. helpers]);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException($"Adversarial validation: {message}");
    }

    private static void Reject(string name, Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException($"Adversarial validation: accepted {name}");
    }

    private static Flow Change(Flow graph, string id, Func<Node, Node> transform)
    {
        Require(graph.Nodes.Count(n => n.Id == id) == 1, $"missing or duplicated mutation target {id}");
        return graph with { Nodes = graph.Nodes.Select(n => n.Id == id ? transform(n) : n).ToArray() };
    }

    private static void Match(string name, Observation expected, Observation actual)
    {
        // Handwritten examples also check the shared comparator and canonicalization.
        static bool Same(Dictionary<string, int> x, Dictionary<string, int> y) =>
            x.Count == y.Count && x.All(p => y.TryGetValue(p.Key, out var v) && v == p.Value);

        if (!Same(expected.Values, actual.Values) || !Same(expected.World, actual.World)
            || !expected.Effects.SequenceEqual(actual.Effects) || !expected.Failures.SequenceEqual(actual.Failures)
            || !Compare.Equal(expected, actual))
            throw new InvalidDataException($"{name}: expected {Format.Json(expected)}, observed {Format.Json(actual)}");
    }

    private static (Flow Graph, Run[] Runs) Check(string name, Source source, Observation expected,
        params string[] faults)
    {
        var context = $"{name} faults=[{string.Join(",", faults)}]";
        var oracle = Reference.Evaluate(source, faults);
        Match($"{context} reference", expected, oracle);
        var graph = Frontend.Lower(source);
        Verifier.Verify(graph);
        Require(graph.Nodes.Length <= 6, $"{context} exceeded fixture bound");
        var exploration = Simulator.Explore(graph, faults, Limit);
        Require(exploration.Complete && exploration.Runs.Length is > 0 and < Limit, $"{context} incomplete search");

        // A complete search must take every reported choice at each common prefix.
        var choices = new Dictionary<string, HashSet<string>>();
        var schedules = new HashSet<string>();
        foreach (var run in exploration.Runs)
        {
            var prefix = "";
            var remaining = graph.Nodes.Select(n => n.Id).ToHashSet();
            foreach (var frame in run.Trace)
            {
                Require(remaining.Remove(frame.Id) && frame.Eligible.Contains(frame.Id),
                    $"{context} invalid transition {prefix} {frame.Id}");
                if (!choices.TryGetValue(prefix, out var next)) choices[prefix] = next = [];
                next.Add(frame.Id);
                prefix += " " + frame.Id;
            }
            Require(remaining.Count == 0 && schedules.Add(prefix), $"{context} partial or repeated trace{prefix}");
            Match($"{context} schedule{prefix}", oracle, run.Observation);
        }
        foreach (var run in exploration.Runs)
        {
            var prefix = "";
            foreach (var frame in run.Trace)
            {
                var next = choices[prefix];
                Require(frame.Eligible.SequenceEqual(graph.Nodes.Select(n => n.Id).Where(next.Contains)),
                    $"{context} eligible set disagrees with search after [{prefix}]");
                prefix += " " + frame.Id;
            }
        }
        return (graph, exploration.Runs);
    }

    private static void Extraction()
    {
        Step max = new("max", "const", Value: int.MaxValue);
        Step load = new("load", "read", Resource: "z");
        Step left = new("left", "add", ["max", "max"]);
        Step right = new("right", "add", ["load", "load"]);
        Step save = new("save", "write", ["left"], Resource: "a");
        Step use = new("use", "add", ["right", "right"]);
        Dictionary<string, string> outputs = new() { ["early"] = "save", ["late"] = "use" };
        var inline = ProgramOf([max, load, left, right, save, use], outputs);
        var extracted = ProgramOf([
            max, load, new("pair", "call", ["max", "load"], Function: "split"),
            save with { Args = ["pair.first"] }, use with { Args = ["pair.second", "pair.second"] }
        ], outputs, new Function("split", ["x", "y"], [
            left with { Args = ["x", "x"] }, right with { Args = ["y", "y"] }
        ], new() { ["first"] = "left", ["second"] = "right" }));

        static string Schedule(Run r) => string.Join(" ", r.Trace.Select(f =>
            f.Id.Replace("main/pair/", "main/", StringComparison.Ordinal)));
        // Independently generate the shuffles by choosing the three slots of
        // the left chain. This includes consuming either port before the other input.
        var shuffles = new HashSet<string>();
        for (int i = 0; i < 4; i++)
        for (int j = i + 1; j < 5; j++)
        for (int k = j + 1; k < 6; k++)
        {
            var order = new List<string> { "main/load", "main/right", "main/use" };
            order.Insert(i, "main/max");
            order.Insert(j, "main/left");
            order.Insert(k, "main/save");
            shuffles.Add(string.Join(" ", order));
        }

        foreach (var badLoad in new[] { false, true })
        foreach (var badSave in new[] { false, true })
        {
            List<Failure> failures = [];
            Dictionary<string, int> values = [], world = [];
            if (badLoad) failures.Add(new("main/load", "injected"));
            else values["late"] = 0;
            if (badSave) failures.Add(new("main/save", "injected"));
            else values["early"] = world["a"] = -2; // unchecked overflow
            Observation expected = new(values, [
                new("main/save", "a", "write", badSave ? null : -2, badSave ? "injected" : null),
                new("main/load", "z", "read", badLoad ? null : 0, badLoad ? "injected" : null)
            ], failures.ToArray(), world);
            var faults = failures.Select(f => f.Id).ToArray();
            var (_, flat) = Check("inline", inline, expected, faults);
            var (graph, calls) = Check("extracted", extracted, expected, faults);
            var orders = calls.Select(Schedule).ToHashSet();
            Require(orders.SetEquals(shuffles) && orders.SetEquals(flat.Select(Schedule)),
                $"extraction changed readiness for [{string.Join(",", faults)}]");

            if (badLoad || badSave) continue;
            var barrier = Change(graph, "main/pair/left", n => n with { Success = ["main/load"] });
            Verifier.Verify(barrier);
            var restricted = Simulator.Explore(barrier, [], Limit);
            Require(restricted.Complete && restricted.Runs.Length == 16
                && orders.IsProperSupersetOf(restricted.Runs.Select(Schedule)), "missed artificial input barrier");
            foreach (var run in restricted.Runs) Match("barrier preserves values", expected, run.Observation);
        }
    }

    private static void Sharing()
    {
        var source = ProgramOf([
            new("first", "call", [], Function: "sample"),
            new("sum", "add", ["first.x", "first.y"]),
            new("second", "call", [], Function: "sample")
        ], new() { ["sum"] = "sum", ["again"] = "second.x" },
        new Function("sample", [], [new("r", "read", Resource: "db")], new() { ["x"] = "r", ["y"] = "r" }));
        const string first = "main/first/r", second = "main/second/r";
        Event again = new(second, "db", "read", 0, null);
        var (graph, _) = Check("shared aliases", source, new(new() { ["sum"] = 0, ["again"] = 0 },
            [new(first, "db", "read", 0, null), again], [], []));
        Check("failed shared read", source, new(new() { ["again"] = 0 },
            [new(first, "db", "read", null, "injected"), again], [new(first, "injected")], []), first);
        var unordered = Change(graph, second, n => n with { Order = [] });
        Reject("deleted read/read order", () => Verifier.Verify(unordered));
    }

    private static void NestedGuards()
    {
        const string hidden = "main/s/outer/inner/hidden", other = "main/s/outer/other", tail = "main/s/tail";
        foreach (int? flag in new int?[] { 0, -1, null })
        {
            var source = ProgramOf([
                new("flag", flag.HasValue ? "const" : "fail", Value: flag),
                new("bad", "fail"),
                new("s", "serial", Body: [
                    new("outer", "if", ["flag"], Body: [
                        new("inner", "if", ["bad"], Body: [new("hidden", "read", Resource: "db")])
                    ], Else: [new("other", "read", Resource: "db")]),
                    new("tail", "read", Resource: "audit")
                ])
            ], new() { ["result"] = "tail" });
            Failure bad = new("main/bad", "explicit");
            Observation expected = flag == 0
                ? new(new() { ["result"] = 0 }, [new(tail, "audit", "read", 0, null),
                    new(other, "db", "read", 0, null)], [bad], [])
                : new([], [], flag.HasValue ? [bad] : [bad, new("main/flag", "explicit")], []);
            var (_, runs) = Check($"nested flag {flag}", source, expected, hidden);
            foreach (var run in runs)
            {
                Require(run.Trace.Single(f => f.Id == hidden).State == (flag == 0 ? "skipped" : "blocked"),
                    $"outer guard precedence with flag {flag}");
                Require(run.Trace.Single(f => f.Id == other).State == (flag switch
                    { null => "blocked", 0 => "ok", _ => "skipped" }), $"else selection with flag {flag}");
            }
        }
    }

    private static void SerialCompletion()
    {
        // A successful returned port does not discharge the whole call's obligations.
        var source = Frontend.Parse(File.ReadAllText("examples/adversarial-serial.json"));
        const string load = "main/s/work/load", publish = "main/s/publish";
        var (graph, runs) = Check("unreturned obligation", source, new(new() { ["available"] = 7 },
            [new(load, "db", "read", null, "injected")], [new(load, "injected")], []), load);
        Require(runs.All(r => r.Trace.Single(f => f.Id == publish).State == "blocked"), "serial failure escaped");
        var missing = Change(graph, publish, n => n with { Success = n.Success.Where(id => id != load).ToArray() });
        Verifier.Verify(missing);
        var leak = Simulator.Execute(missing, [load]);
        Require(!Compare.Equal(runs[0].Observation, leak.Observation)
            && leak.Observation.World.GetValueOrDefault("audit") == 7, "missed deleted call success edge");
    }

    private static void SerialAliases()
    {
        // Zero-body calls and conditionals used to vanish during expansion.
        // Both evaluators agreed on the resulting unauthorized effects.
        Function pass = new("pass", ["x"], [], new() { ["out"] = "x" });
        Step one = new("v", "const", Value: 1);
        Step call = new("c", "call", ["v"], Function: "pass");
        Step publish = new("publish", "write", ["c.out"], Resource: "log");
        var disabled = ProgramOf([
            one, new("s", "serial", Body: [new("stop", "fail"), call]), publish
        ], new() { ["port"] = "c.out" }, pass);
        var (blocked, _) = Check("disabled passthrough", disabled,
            new([], [], [new("main/s/stop", "explicit")], []));
        const string port = "main/s/c/$port/out";
        Require(blocked.Outputs["port"] == port && blocked.Nodes.Any(n =>
            n.Id == port && n.Op == "copy" && n.Success.SequenceEqual(["main/s/stop"])),
            "disabled call bypassed its serial predecessor");

        Step bad = new("bad", "fail");
        Step next = new("next", "read", Resource: "log");
        foreach (var gate in new Step[] {
            call with { Args = ["bad"] },
            new("choose", "if", ["bad"], Body: [], Else: [])
        })
        {
            var source = ProgramOf([bad, new("s", "serial", Body: [gate, next])],
                new() { ["result"] = "next" }, pass);
            var (graph, _) = Check($"failed serial {gate.Op}", source,
                new([], [], [new("main/bad", "explicit")], []));
            var id = gate.Op == "call" ? port : "main/s/choose";
            Require(graph.Nodes.Any(n => n.Id == id && n.Op == "copy" && n.Inputs.SequenceEqual(["main/bad"]))
                && graph.Nodes.Any(n => n.Id == "main/s/next" && n.Success.Contains(id)),
                $"lost completion of serial {gate.Op}");
        }

        // In a parallel context an alias needs no new scheduling point.
        var parallel = ProgramOf([one, call, publish], new() { ["port"] = "c.out" }, pass);
        var (flat, _) = Check("parallel passthrough", parallel, new(new() { ["port"] = 1 },
            [new("main/publish", "log", "write", 1, null)], [], new() { ["log"] = 1 }));
        Require(flat.Nodes.Length == 2 && flat.Outputs["port"] == "main/v", "unnecessary parallel copy");

        // Inside serial, copy each forwarded port independently, even under par.
        var split = ProgramOf([
            one, new("load", "read", Resource: "db"),
            new("s", "serial", Body: [new("p", "par", Body: [
                new("c", "call", ["v", "load"], Function: "pair")
            ])]), publish
        ], new() { ["early"] = "c.out", ["late"] = "c.other" },
        new Function("pair", ["x", "y"], [], new() { ["out"] = "x", ["other"] = "y" }));
        var (_, runs) = Check("independent forwarded ports", split, new(new() { ["early"] = 1 },
            [new("main/load", "db", "read", null, "injected"), new("main/publish", "log", "write", 1, null)],
            [new("main/load", "injected")], new() { ["log"] = 1 }), "main/load");
        Require(runs.Any(r => r.Trace.Take(3).Select(f => f.Id).SequenceEqual(
            ["main/v", "main/s/p/c/$port/out", "main/publish"])), "forwarded port waited for unrelated input");
    }

    private static void ResourceOrdering()
    {
        var source = ProgramOf([
            new("v", "const", Value: 9), new("zero", "const", Value: 0),
            new("init", "write", ["v"], Resource: "db"),
            new("overwrite", "write", ["zero"], Resource: "db"),
            new("readback", "read", Resource: "db")
        ], new() { ["result"] = "readback" });
        const string init = "main/init", overwrite = "main/overwrite", read = "main/readback";
        Observation expected = new(new() { ["result"] = 9 }, [
            new(init, "db", "write", 9, null), new(overwrite, "db", "write", null, "injected"),
            new(read, "db", "read", 9, null)
        ], [new(overwrite, "injected")], new() { ["db"] = 9 });
        var (graph, runs) = Check("failed overwrite", source, expected, overwrite);
        Require(runs.Length == 3, "expected three placements of zero before overwrite");
        var missing = Change(graph, read, n => n with { Order = [init] });
        Reject("deleted write/read order", () => Verifier.Verify(missing));

        var recorded = runs.First(r => r.Trace[0].Id == "main/zero");
        var schedule = recorded.Trace.Select(f => f.Id).ToArray();
        var replay = Simulator.Execute(graph, [overwrite], schedule);
        Match("replay failed overwrite", expected, replay.Observation);
        Require(Format.Json(recorded.Trace) == Format.Json(replay.Trace), "nondefault replay changed frames");
        Reject("partial replay", () => Simulator.Execute(graph, [overwrite], schedule[..^1]));
        Reject("premature read", () => Simulator.Execute(graph, [overwrite],
            ["main/v", "main/zero", init, read, overwrite]));
    }

    private static void OpaqueFence()
    {
        var source = ProgramOf([
            new("v", "const", Value: 4),
            new("z", "read", Resource: "z"), new("y", "read", Resource: "y"),
            new("f", "opaque", ["v"]),
            new("b", "read", Resource: "b"), new("a", "read", Resource: "a")
        ], new() { ["v"] = "v" });
        const string fence = "main/f";
        static Event Read(string key) => new($"main/{key}", key, "read", 0, null);
        foreach (var fail in new[] { false, true })
        {
            var (graph, runs) = Check("opaque", source, new(new() { ["v"] = 4 }, [
                Read("y"), Read("z"), new(fence, "*", "opaque", fail ? null : 4, fail ? "injected" : null),
                Read("a"), Read("b")
            ], fail ? [new(fence, "injected")] : [], []), fail ? [fence] : []);
            Require(runs.Length == 12 && runs.All(r => r.Trace[3].Id == fence), "opaque must fence both sides");
            var before = Change(graph, fence, n => n with { Order = ["main/y"] });
            var after = Change(graph, "main/a", n => n with { Order = [] });
            Reject("missing incoming opaque order", () => Verifier.Verify(before));
            Reject("missing outgoing opaque order", () => Verifier.Verify(after));
        }
    }

    private static void MissingPermissions()
    {
        // These edits leave structurally legal graphs. Keep returned values and
        // world unchanged so the differential check must notice the extra event.
        var guarded = ProgramOf([
            new("zero", "const", Value: 0),
            new("branch", "if", ["zero"], Body: [new("read", "read", Resource: "db")])
        ], new() { ["v"] = "zero" });
        var serial = ProgramOf([
            new("zero", "const", Value: 0),
            new("s", "serial", Body: [new("validate", "check", ["zero"]), new("read", "read", Resource: "db")])
        ], new() { ["v"] = "zero" });

        void Challenge(string name, Source source, string id, Failure[] failures, Func<Node, Node> remove)
        {
            Observation expected = new(new() { ["v"] = 0 }, [], failures, []);
            var (graph, _) = Check(name, source, expected);
            var mutant = Change(graph, id, remove);
            Verifier.Verify(mutant);
            var run = Simulator.Execute(mutant, []);
            Match(name + " unauthorized read", expected with { Effects = [new(id, "db", "read", 0, null)] },
                run.Observation);
            Require(!Compare.Equal(expected, run.Observation), $"missed {name} deletion");
        }

        Challenge("guard", guarded, "main/branch/read", [], n => n with { Guards = [] });
        Challenge("success", serial, "main/s/read", [new("main/s/validate", "validation")],
            n => n with { Success = [] });
    }
}
