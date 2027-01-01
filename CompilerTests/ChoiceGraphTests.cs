// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

/// <summary>Hand-authored v0 sources and graph mutations, independent of text binding.</summary>
public static class ChoiceGraphTests
{
    public static void Test()
    {
        var batch = new Batch();
        Threshold(batch);
        Forwarding(batch);
        HelperAliases(batch);
        SerialPermission(batch);
        Nested(batch);
        ResourceHistory(batch);
        InvalidScopes();
        Console.WriteLine($"PASS choice graphs, {batch.Programs} programs, {batch.Scripts} fault sets, " +
            $"{batch.Schedules} schedules");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string description)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Accepted {description}.");
    }

    private static Source ProgramOf(string result, params Step[] body) =>
        new([new("main", [], body, new() { ["result"] = result })]);

    private static Node At(Flow graph, string id) => graph.Nodes.Single(n => n.Id == id);
    private static Frame FrameAt(Run run, string id) => run.Trace.Single(f => f.Id == id);
    private static bool Before(Run run, string a, string b) =>
        Array.FindIndex(run.Trace, f => f.Id == a) < Array.FindIndex(run.Trace, f => f.Id == b);

    private static Flow Replace(Flow graph, Node replacement) =>
        graph with { Nodes = graph.Nodes.Select(n => n.Id == replacement.Id ? replacement : n).ToArray() };

    private static void Result(Run run, int? value)
    {
        var actual = run.Observation.Values;
        Require(value == null ? actual.Count == 0 : actual.Count == 1 && actual["result"] == value,
            $"Expected result {value?.ToString() ?? "unavailable"}.\n{Format.Json(run)}");
    }

    private sealed class Batch
    {
        public int Programs, Scripts, Schedules;

        public Flow Check(Source source, Action<string[], Run[]> assert)
        {
            source = Frontend.Parse(Format.Json(source));
            var graph = Validation.Compile(source);
            Require(graph.Nodes.Length <= 6, "Choice fixture exceeds six nodes.");
            Programs++;
            foreach (var faults in Validation.FaultSets(graph, graph.Nodes.Length))
            {
                var expected = Reference.Evaluate(source, faults);
                var result = Simulator.Explore(graph, faults, 721);
                Require(result.Complete && result.Runs.Length > 0, "Incomplete choice schedule coverage.");
                Scripts++;
                Schedules += result.Runs.Length;
                foreach (var run in result.Runs)
                    if (!Compare.Equal(expected, run.Observation))
                        throw new InvalidOperationException($"Choice mismatch.\n{Format.Json(new Witness(source, graph, faults, run))}");
                assert(faults, result.Runs);
            }
            return graph;
        }
    }

    private static void Threshold(Batch batch)
    {
        const string read = "main/second", test = "main/answer/small",
            select = "main/answer/pick", check = "main/answer/validated";
        foreach (int number in new[] { int.MinValue, -1, 1, 9, 10, 11, int.MaxValue })
        {
            // The true input aliases the predicate itself (which must be exactly 1).
            Source source = new([
                new("main", [], [
                    new("number", "const", Value: number), new("second", "read", Resource: "remote"),
                    new("answer", "call", ["number", "second"], Function: "Decide")
                ], new() { ["result"] = "answer.result" }),
                new("Decide", ["n", "other"], [
                    new("ten", "const", Value: 10), new("small", "less", ["n", "ten"]),
                    new("pick", "choose", ["small", "small", "validated"], Body: [],
                        Else: [new("validated", "check", ["other"])])
                ], new() { ["result"] = "pick" })
            ]);
            bool fast = number < 10;
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool injected = faults.Contains(read);
                Require(runs.Any(r => Before(r, select, read) && Before(r, select, check)) == fast,
                    $"Wrong readiness at {number}.");
                foreach (var run in runs)
                {
                    Result(run, fast ? 1 : null);
                    Require(FrameAt(run, test).Value == (fast ? 1 : 0) &&
                        FrameAt(run, check).State == (fast ? "skipped" : injected ? "blocked" : "failed") &&
                        FrameAt(run, select).State == (fast ? "ok" : "blocked"), "Wrong signed threshold or selected input.");
                    Failure[] expected = injected ? [new(read, "injected")] : fast ? [] : [new(check, "validation")];
                    Require(run.Observation.Failures.SequenceEqual(expected) &&
                        run.Observation.Effects is [{ Id: read }], "Lost the external read or reported a dormant failure.");
                }
            });
            Require(At(graph, select) is { Op: "select", Inputs: [test, test, check], Guards: [] } &&
                At(graph, check).Guards is [{ Id: test, Nonzero: false }], "Choice lost guard polarity.");
        }
    }

    private static void Forwarding(Batch batch)
    {
        const string flag = "main/flag", read = "main/remote", select = "main/pick";
        foreach (int condition in new[] { -7, 0 })
        {
            // No arm-local producers. An outer input may be pending or failed
            // while its sibling is selected, but never when it is selected itself.
            var source = ProgramOf("pick", new("flag", "const", Value: condition),
                new("remote", "read", Resource: "db"),
                new("pick", "choose", ["flag", "flag", "remote"], Body: [], Else: []));
            var graph = batch.Check(source, (faults, runs) =>
            {
                Require(runs.Any(r => Before(r, select, read)) == (condition != 0),
                    "Selection waited on the wrong producer.");
                foreach (var run in runs)
                {
                    Result(run, condition != 0 ? condition : faults.Length == 0 ? 0 : null);
                    Require(Before(run, flag, select) && run.Observation.Failures.Length == faults.Length,
                        "Condition or external failure was ignored.");
                }
            });
            var wrong = Replace(graph, At(graph, select) with { Inputs = [flag, read, flag] });
            Verifier.Verify(wrong); // Both inputs really are visible on either side.
            Reject(() => Validation.CheckTranslation(source, wrong), "swapped select operands");
            var witness = new Witness(source, wrong, [read], Simulator.Execute(wrong, [read]));
            Require(!Validation.Replay(Format.Parse<Witness>(Format.Json(witness))).Matches,
                "Operand swap escaped behavioral replay.");
        }
    }

    private static void HelperAliases(Batch batch)
    {
        // Both arms forward the same outer binding. The condition still matters.
        // In a serial scope each invocation has its own guarded permission copy.
        foreach (bool serial in new[] { false, true })
        {
            Step choice = new("pick", "choose", ["flag", "left.out", "right.out"],
                Body: [new("left", "call", ["x"], Function: "pass")],
                Else: [new("right", "call", ["x"], Function: "pass")]);
            Source source = new([
                new("main", [], [
                    new("x", "const", Value: 5), new("flag", "read", Resource: "condition"),
                    new("scope", serial ? "serial" : "par", Body: [
                        choice, new("send", "write", ["pick"], Resource: "mail")
                    ])
                ], new() { ["result"] = "pick" }),
                new("pass", ["arg"], [], new() { ["out"] = "arg" })
            ]);
            const string flag = "main/flag", pick = "main/scope/pick", send = "main/scope/send",
                left = "main/scope/left/$port/out", right = "main/scope/right/$port/out";
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool failed = faults.Contains(flag);
                foreach (var run in runs)
                {
                    Result(run, failed ? null : 5);
                    Require(Before(run, flag, pick) && run.Observation.Effects.Any(e => e.Id == send) == !failed,
                        "Identical aliases bypassed the condition.");
                    if (serial)
                        Require(FrameAt(run, left).State == (failed ? "blocked" : "skipped") &&
                            FrameAt(run, right).State == (failed ? "blocked" : "ok"),
                            "Forwarded call lost its branch permission.");
                }
            });
            Require(serial ? At(graph, pick).Inputs is [flag, left, right] :
                At(graph, pick).Inputs is [flag, "main/x", "main/x"], "Wrong helper aliases.");
        }
    }

    private static void SerialPermission(Batch batch)
    {
        const string pick = "main/s/pick", work = "main/s/work", send = "main/s/send";
        // The result can publish independently of unrelated selected work. A
        // serial successor needs both, even when it only consumes an outer value.
        var source = ProgramOf("pick", new("x", "const", Value: 7),
            new("s", "serial", Body: [
                new("pick", "choose", ["x", "x", "x"], Body: [new("work", "read", Resource: "db")], Else: []),
                new("send", "write", ["x"], Resource: "mail")
            ]));
        var graph = batch.Check(source, (faults, runs) =>
        {
            bool blocked = faults.Contains(work);
            Require(runs.Any(r => Before(r, pick, work)), "Ready choice output waited for unrelated arm work.");
            foreach (var run in runs)
            {
                Result(run, 7);
                Require((FrameAt(run, send).State == "blocked") == blocked &&
                    run.Observation.Effects.Any(e => e.Id == send) == !blocked &&
                    (blocked || (Before(run, work, send) && Before(run, pick, send))),
                    "Selected work did not govern the strict successor.");
            }
        });
        Require(At(graph, send).Success is [work, pick], "Incomplete serial choice obligations.");
        var broken = Validation.RemoveSuccess(graph, send, work);
        Verifier.Verify(broken);
        var leak = Simulator.Execute(broken, [work]);
        Require(leak.Observation.World.GetValueOrDefault("mail") == 7 &&
            !Validation.Replay(new(source, broken, [work], leak)).Matches, "Missed deleted choice success edge.");

        // A selected but missing forwarded value must block an independent successor.
        batch.Check(ProgramOf("pick", new("x", "const", Value: 7), new("bad", "fail"),
            new("s", "serial", Body: [
                new("pick", "choose", ["x", "bad", "x"], Body: [], Else: []),
                new("send", "write", ["x"], Resource: "mail")
            ])), (_, runs) =>
        {
            foreach (var run in runs)
            {
                Result(run, null);
                Require(run.Observation.Effects.Length == 0 && FrameAt(run, send).State == "blocked",
                    "Missing selected export discharged serial permission.");
            }
        });

        // A known operand cannot escape a choice disabled by a prior failure.
        batch.Check(ProgramOf("pick", new("x", "const", Value: 7),
            new("s", "serial", Body: [
                new("stop", "fail"),
                new("pick", "choose", ["x", "x", "x"], Body: [new("work", "read", Resource: "db")], Else: [])
            ])), (_, runs) =>
        {
            foreach (var run in runs)
            {
                Result(run, null);
                Require(FrameAt(run, pick).State == "blocked" && run.Observation.Effects.Length == 0,
                    "Disabled choice leaked an alias or effect.");
            }
        });
    }

    private static void Nested(Batch batch)
    {
        const string inner = "main/inner", local = "main/local", remote = "main/remote";
        foreach (int flag in new[] { 0, 1 })
        {
            var source = ProgramOf("outer", new("flag", "const", Value: flag),
                new("remote", "read", Resource: "db"),
                new("outer", "choose", ["flag", "inner", "flag"], Body: [
                    new("inner", "choose", ["remote", "remote", "local"], Body: [],
                        Else: [new("local", "const", Value: 42)])
                ], Else: []));
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool failed = faults.Contains(remote);
                foreach (var run in runs)
                {
                    Result(run, flag == 0 ? 0 : failed ? null : 42);
                    string state = flag == 0 ? "skipped" : failed ? "blocked" : "ok";
                    Require(FrameAt(run, inner).State == state && FrameAt(run, local).State == state,
                        "Outer deselection must win over a failed inner condition.");
                }
            });
            Require(At(graph, inner).Guards is [{ Id: "main/flag", Nonzero: true }] &&
                At(graph, local).Guards is [{ Id: "main/flag", Nonzero: true }, { Id: remote, Nonzero: false }],
                "Nested choice lost its outer guard prefix.");
            var outer = At(graph, "main/outer");
            Reject(() => Verifier.Verify(Replace(graph, outer with { Inputs = ["main/flag", local, "main/flag"] })),
                "deep guard escape");
            Reject(() => Verifier.Verify(Replace(graph, outer with { Inputs = ["main/flag", "main/flag", inner] })),
                "sibling guard escape");
            Reject(() => Verifier.Verify(Replace(graph, outer with { Inputs = ["main/flag", inner] })),
                "binary select");
            Reject(() => Verifier.Verify(graph with { Outputs = new() { ["result"] = inner } }),
                "branch-private graph output");
        }
    }

    private static void ResourceHistory(Batch batch)
    {
        const string yes = "main/yes", no = "main/no", after = "main/after";
        foreach (int flag in new[] { 0, -2 })
        {
            string chosen = flag != 0 ? yes : no;
            string dormant = flag != 0 ? no : yes;
            var source = ProgramOf("pick", new("flag", "const", Value: flag),
                new("pick", "choose", ["flag", "yes", "no"],
                    Body: [new("yes", "write", ["flag"], Resource: "cell")],
                    Else: [new("no", "write", ["flag"], Resource: "cell")]),
                new("after", "read", Resource: "cell"));
            var graph = batch.Check(source, (faults, runs) =>
            {
                bool wrote = !faults.Contains(chosen);
                int? read = faults.Contains(after) ? null : wrote ? flag : 0;
                foreach (var run in runs)
                {
                    Result(run, wrote ? flag : null);
                    Require(FrameAt(run, dormant).State == "skipped" &&
                        run.Observation.Effects.Select(e => e.Id).SequenceEqual([chosen, after]) &&
                        FrameAt(run, after).Value == read &&
                        run.Observation.World.ContainsKey("cell") == wrote &&
                        !run.Observation.Failures.Any(f => f.Id == dormant),
                        "Dormant attempt or incorrect settlement of a same-resource successor.");
                }
            });
            Require(At(graph, no).Order is [yes] && At(graph, after) is { Order: [yes, no], Success: [] },
                "Resource history must include both possible attempts.");
            Reject(() => Verifier.Verify(Replace(graph, At(graph, after) with { Order = [chosen] })),
                "incomplete effect history");

            // Removing only the dormant guard preserves equal values and final
            // world, but leaks a second write. Structural checks alone cannot see it.
            var broken = Replace(graph, At(graph, dormant) with { Guards = [] });
            Verifier.Verify(broken);
            var leak = Simulator.Execute(broken, []);
            Result(leak, flag);
            Require(leak.Observation.Effects.Length == 3 && leak.Observation.World["cell"] == flag &&
                !Validation.Replay(new(source, broken, [], leak)).Matches, "Missed extra dormant attempt.");
        }
    }

    private static void InvalidScopes()
    {
        Step flag = new("flag", "const", Value: 1);
        Step pick = new("pick", "choose", ["flag", "yes", "no"],
            Body: [new("yes", "const", Value: 1)], Else: [new("no", "const", Value: 0)]);
        Source[] invalid = [
            ProgramOf("pick", flag, pick with { Args = ["flag", "no", "no"] }),
            ProgramOf("pick", flag, pick with { Args = ["flag", "yes", "yes"] }),
            ProgramOf("pick", flag, pick with { Args = ["flag", "yes", "missing"] }),
            ProgramOf("pick", flag, pick with { Args = ["flag", "yes", "flag"], Else = null }),
            ProgramOf("pick", flag, pick with { Args = ["flag", "yes"] }),
            ProgramOf("yes", flag, pick),
            ProgramOf("escaped", flag, pick, new("escaped", "copy", ["no"])),
            ProgramOf("pick", flag, pick with { Else = [new("no", "copy", ["pick"])] })
        ];
        foreach (var source in invalid)
        {
            Reject(() => Frontend.Parse(Format.Json(source)), "invalid choice source");
            Reject(() => Reference.Evaluate(source, []), "invalid choice in source evaluator");
        }
    }
}
