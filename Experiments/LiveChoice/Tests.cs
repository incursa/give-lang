// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.LiveChoice;

internal static class Tests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static Node N(string id, string op, string[]? inputs = null, int? value = null,
        Guard[]? guards = null, string[]? success = null) =>
        new(id, "main", "/functions/0/body/0", op, inputs ?? [], value,
            op == "read" ? "remote" : null, guards ?? [], success ?? [], []);

    private static Flow Graph(string result, params Node[] nodes) => new(1, nodes, new() { ["result"] = result });

    private static Flow Choice() => Graph("main/answer",
        N("main/number", "const", value: 1),
        N("main/second", "read"),
        N("ten", "const", value: 10),
        N("pick", "less", ["main/number", "ten"]),
        N("one", "const", value: 1, guards: [new("pick", true)]),
        N("main/answer/validated", "check", ["main/second"], guards: [new("pick", false)]),
        N("main/answer", "select", ["pick", "one", "main/answer/validated"]));

    public static async Task Run(Flow? compiled, Flow? consumer)
    {
        await Paths(Choice());
        await PendingCondition();
        await Permissions();
        await Forwarding();
        RejectUnsupported();
        Console.WriteLine("PASS held reads, signed choice, independent publication, faults, guards and serial gates");
        if (compiled != null)
        {
            await Paths(compiled);
            if (consumer != null) await Consumer(consumer);
            Console.WriteLine("PASS compiler-produced branch-return graph");
        }
    }

    private static async Task Paths(Flow original)
    {
        Require(original.Nodes.Any(n => n.Op == "select") && original.Nodes.Any(n => n.Op == "less"),
            "Expected the branch-return sample.");
        foreach (int number in new[] { 1, int.MinValue, 10, int.MaxValue })
        foreach (int? answer in new int?[] { 23, 0, null })
        {
            var graph = original with { Nodes = original.Nodes.Select(n =>
                n.Id == "main/number" ? n with { Value = number } : n).ToArray() };
            var remote = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            int starts = 0;
            var run = Execution.StartVerified(graph, n =>
            {
                if (n.Id != "main/second") throw new InvalidOperationException("Unexpected read.");
                starts++;
                return remote.Task;
            });
            bool fast = number < 10;
            Require(starts == 1 && !remote.Task.IsCompleted && !run.Drained.IsCompleted, "Read should be held.");
            Require(run.Result.IsCompletedSuccessfully == fast, "Wrong publication boundary.");
            if (fast) Require((await run.Result).Value == 1, "Fast answer unavailable while read pending.");
            if (answer.HasValue) remote.SetResult(answer.Value);
            else remote.SetException(new IOException("late fault"));
            var result = await run.Result;
            var drain = await run.Drained;
            var check = drain.Nodes["main/answer/validated"];
            Require(result == (fast ? new Outcome(State.Ok, 1) : answer is 0 or null
                ? new Outcome(State.Blocked) : new Outcome(State.Ok, answer)), "Wrong selected value.");
            Require(check.State == (fast ? State.Skipped : answer switch
                { null => State.Blocked, 0 => State.Failed, _ => State.Ok }), "Wrong arm state.");
            Failure[] failures = answer == null ? [new("main/second", "late fault")] :
                !fast && answer == 0 ? [new("main/answer/validated", "validation")] : [];
            Require(drain.Failures.SequenceEqual(failures) && drain.Success == (failures.Length == 0),
                "Missing or duplicate failure after drain.");
        }
    }

    // The caller continues through add while the second read remains unresolved.
    // Vary both arrival orders without timers, including a fault before selection.
    private static async Task Consumer(Flow graph)
    {
        foreach (int number in new[] { 1, 9, 10, 11 })
        foreach (int? payload in new int?[] { null, 0, 7 })
        foreach (bool localFirst in new[] { true, false })
        {
            var local = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var remote = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            int starts = 0;
            var run = Execution.StartVerified(graph, n =>
            {
                starts++;
                return n.Resource == "local" ? local.Task : remote.Task;
            });
            Require(starts == 2 && !run.Result.IsCompleted, "Both reads must start before the condition settles.");
            void ReleaseRemote()
            {
                if (payload.HasValue) remote.SetResult(payload.Value);
                else remote.SetException(new IOException("unavailable"));
            }
            if (localFirst)
            {
                local.SetResult(number);
                if (number < 10) Require((await run.Result).Value == 42, "Downstream addition waited.");
                else Require(!run.Result.IsCompleted, "Missing selected input.");
                Require(!run.Drained.IsCompleted, "Forgot pending work.");
                ReleaseRemote();
            }
            else
            {
                ReleaseRemote();
                Require(!run.Result.IsCompleted, "Guessed the branch before the condition arrived.");
                local.SetResult(number);
            }
            var result = await run.Result;
            var drain = await run.Drained;
            int? expected = number < 10 ? 42 : payload == 7 ? 48 : null;
            Require(result == (expected.HasValue ? new Outcome(State.Ok, expected) : new Outcome(State.Blocked)),
                "Wrong downstream result.");
            Require(drain.Failures.Length == (payload == null || (number >= 10 && payload == 0) ? 1 : 0),
                "Incorrect downstream fault accounting.");
        }
        Console.WriteLine("PASS downstream addition with two asynchronous reads, 24 arrival and outcome cases");
    }

    private static async Task PendingCondition()
    {
        var graph = Graph("answer", N("flag", "read") with { Resource = "decision" },
            N("unused", "read"), N("inner", "read", guards: [new("flag", true)]) with { Resource = "local" },
            N("answer", "select", ["flag", "inner", "unused"]));
        var flag = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unused = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> Read(Node node)
        {
            if (node.Id == "flag") return flag.Task;
            if (node.Id == "unused") return unused.Task;
            entered.SetResult();
            return inner.Task;
        }

        var run = Execution.StartVerified(graph, Read);
        Require(!run.Result.IsCompleted && !entered.Task.IsCompleted, "Guarded read started before the decision.");
        flag.SetResult(-2);
        await entered.Task;
        Require(!run.Result.IsCompleted, "Selected read was still pending.");
        inner.SetResult(37);
        Require((await run.Result).Value == 37 && !run.Drained.IsCompleted, "Waited on the wrong operand.");
        unused.SetException(new IOException("late"));
        Require((await run.Drained).Failures is [{ Id: "unused" }], "Independent read failed to drain.");
    }

    private static async Task Permissions()
    {
        var flow = Graph("out", N("prior", "read"), N("flag", "const", value: -1),
            N("one", "const", value: 1), N("skip", "fail", guards: [new("flag", false)]),
            N("out", "select", ["flag", "one", "prior"], success: ["prior", "skip"]));
        foreach (bool fail in new[] { false, true })
        {
            var prior = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = Execution.StartVerified(flow, _ => prior.Task);
            Require(!run.Result.IsCompleted, "Serial permission bypassed.");
            if (fail) prior.SetException(new IOException("denied"));
            else prior.SetResult(7);
            Require((await run.Result).State == (fail ? State.Blocked : State.Ok), "Serial outcome.");
            Require((await run.Drained).Success != fail, "Skipped predecessor must be neutral.");
        }

        var suppressed = Graph("out", N("stop", "fail"), N("flag", "const", value: 0),
            N("skip", "read", guards: [new("flag", true)]), N("out", "read", success: ["stop"]) with { Resource = "other" });
        int starts = 0;
        var disabled = Execution.StartVerified(suppressed, _ => Task.FromResult(++starts));
        var settled = await disabled.Drained;
        Require(starts == 0 && settled.Nodes["skip"].State == State.Skipped &&
            (await disabled.Result).State == State.Blocked && settled.Failures is [{ Id: "stop" }],
            "Disabled host work was started.");

        var blocked = Graph("choice", N("no", "fail"), N("arg", "read"),
            N("choice", "select", ["arg", "arg", "arg"], success: ["no"]));
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var denied = Execution.StartVerified(blocked, _ => held.Task);
        Require(denied.Result.IsCompletedSuccessfully && (await denied.Result).State == State.Blocked &&
            !denied.Drained.IsCompleted, "A failed permission must suppress even a pending choice.");
        held.SetResult(1);
        Require(!(await denied.Drained).Success, "Permission failure disappeared from drain.");

        // The selected body can fail independently of the value it forwards. A
        // serial successor still owes completion of that body and the choice.
        var selected = Graph("choice", N("yes", "const", value: 1),
            N("failed", "fail", guards: [new("yes", true)]),
            N("choice", "select", ["yes", "yes", "yes"]),
            N("later", "copy", ["choice"], success: ["failed", "choice"]));
        var partial = Execution.StartVerified(selected, _ => throw new InvalidOperationException());
        var drain = await partial.Drained;
        Require((await partial.Result).Value == 1 && !drain.Success && drain.Nodes["later"].State == State.Blocked,
            "Publishing a value incorrectly granted serial permission.");
    }

    private static async Task Forwarding()
    {
        var graph = Graph("out", N("flag", "const", value: 0), N("unused", "read"),
            N("limit", "const", value: int.MaxValue), N("one", "const", value: 1),
            N("sum", "add", ["limit", "one"]), N("forward", "copy", ["sum"]),
            N("out", "select", ["flag", "unused", "forward"]));
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Execution.StartVerified(graph, _ => gate.Task);
        Require(run.Result.IsCompletedSuccessfully && (await run.Result).Value == int.MinValue,
            "Outer value waited for the unselected producer.");
        gate.SetException(new IOException("unused"));
        Require((await run.Drained).Failures is [{ Id: "unused" }], "Dropped unused producer failure.");

        var failed = Execution.StartVerified(graph, _ => Task.FromException<int>(new IOException("early")));
        Require((await failed.Result).Value == int.MinValue && !(await failed.Drained).Success,
            "Known nonselected failure suppressed the result.");
    }

    private static void RejectUnsupported()
    {
        foreach (Node invalid in new[] { N("x", "write", ["first"]), N("x", "opaque", ["first"]),
            N("x", "read") with { Order = ["first"] }, N("x", "copy", ["later"]) })
        {
            int starts = 0;
            try { Execution.StartVerified(Graph("x", N("first", "read"), invalid), _ => Task.FromResult(++starts)); }
            catch (InvalidDataException) when (starts == 0) { continue; }
            throw new InvalidOperationException("Unsupported graph accepted or host started during validation.");
        }
    }
}
