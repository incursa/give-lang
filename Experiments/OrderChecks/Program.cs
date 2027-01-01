// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Probe;

namespace OrderChecks;

internal static class Program
{
    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    // Each expected occurrence has a separate admission gate and reply. The
    // admission check runs inside the provider, including on racing continuations.
    private sealed class Step(string call, Step[] predecessors, Task<Exception> violation)
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<int> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<int> Enter()
        {
            foreach (var earlier in predecessors)
                Expect(earlier.Reply.Task.IsCompletedSuccessfully, $"{call} entered before prerequisite success");
            started.SetResult();
            return Reply.Task;
        }

        public async Task Wait(Task<int> result)
        {
            await Task.WhenAny(started.Task, result, violation);
            if (violation.IsCompleted) throw new InvalidDataException($"While awaiting {call}", await violation);
            if (!started.Task.IsCompleted)
            {
                await result;
                throw new InvalidDataException($"Missing call {call}");
            }
            Expect(!result.IsCompleted, $"Export settled before {call} replied");
        }
    }

    private sealed class Script(CancellationToken token = default)
    {
        private readonly Dictionary<string, Queue<Step>> expected = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource<Exception> violation = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Step Plan(string call, params Step[] predecessors)
        {
            if (!expected.TryGetValue(call, out var queue)) expected[call] = queue = new();
            var step = new Step(call, predecessors, violation.Task);
            queue.Enqueue(step);
            return step;
        }

        private Task<int> Enter(string call, CancellationToken received)
        {
            lock (expected)
            {
                try
                {
                    Expect(received == token, $"{call} received the wrong token");
                    if (!expected.TryGetValue(call, out var queue) || !queue.TryDequeue(out var step))
                        throw new InvalidDataException($"Unplanned admission {call}");
                    return step.Enter();
                }
                catch (Exception error)
                {
                    violation.TrySetResult(error);
                    throw;
                }
            }
        }

        public Task<int> Ask(int key, CancellationToken ct) => Enter($"Ask({key})", ct);
        public Task<int> Give(int key, CancellationToken ct) => Enter($"Give({key})", ct);
        public Task<int> Merge(int x, int y, CancellationToken ct) => Enter($"Merge({x},{y})", ct);
        public Task<int> Audit(int key, CancellationToken ct) => Enter($"Audit({key})", ct);
        public Task<int> Fetch(int key, CancellationToken ct) => Enter($"Fetch({key})", ct);

        public void Done()
        {
            lock (expected)
            {
                if (violation.Task.IsCompleted) throw new InvalidDataException("Unexpected callback", violation.Task.Result);
                foreach (var (name, queue) in expected) Expect(queue.Count == 0, $"Missing {name}");
            }
        }
    }

    private static async Task Fails(Task<int> result, Exception expected)
    {
        try { await result; }
        catch (Exception actual) when (ReferenceEquals(actual, expected) && result.IsFaulted) { return; }
        throw new InvalidDataException("Expected original failure");
    }

    private static async Task Canceled(Task<int> result, CancellationToken token)
    {
        try { await result; }
        catch (OperationCanceledException error) when (result.IsCanceled && error.CancellationToken == token) { return; }
        throw new InvalidDataException("Expected caller cancellation");
    }

    private static async Task Branch(int flag, int failure)
    {
        var script = new Script();
        var steps = new List<Step> { script.Plan("Give(1)") };
        if (flag != 0 && failure != 1) steps.Add(script.Plan("Ask(2)", steps[^1]));
        if (failure is 0 or 3) steps.Add(script.Plan("Give(3)", steps[^1]));
        var result = Cases.Branch(flag, 1, 2, 3, script.Ask, script.Give, default);
        var error = new IOException("terminal");
        foreach (var step in steps)
        {
            await step.Wait(result);
            if (failure != 0 && step == steps[^1]) step.Reply.SetException(error);
            else step.Reply.SetResult(100);
        }
        if (failure == 0) Expect(await result == 1, "Wrong independent return");
        else await Fails(result, error);
        script.Done();
    }

    private static async Task SkippedTail(bool fail)
    {
        var script = new Script();
        var first = script.Plan("Give(5)");
        var result = Cases.Tail(0, 5, script.Ask, script.Give, default);
        await first.Wait(result);
        if (fail)
        {
            var error = new IOException("before disabled tail");
            first.Reply.SetException(error);
            await Fails(result, error);
        }
        else
        {
            first.Reply.SetResult(13);
            Expect(await result == 5, "Skipped tail hid its predecessor");
        }
        script.Done();
    }

    private static async Task Trigger(int? flag)
    {
        var script = new Script();
        var predicate = script.Plan("Fetch(4)");
        var read = flag == 1 ? script.Plan("Ask(4)", predicate) : null;
        var tail = flag != null ? script.Plan("Give(4)", read ?? predicate) : null;
        var result = Cases.Trigger(4, script.Ask, script.Give, script.Fetch, default);
        await predicate.Wait(result);
        if (flag == null)
        {
            var error = new IOException("predicate");
            predicate.Reply.SetException(error);
            await Fails(result, error);
        }
        else
        {
            predicate.Reply.SetResult(flag.Value);
            if (read != null)
            {
                await read.Wait(result);
                read.Reply.SetResult(9);
            }
            await tail!.Wait(result);
            tail.Reply.SetResult(11);
            Expect(await result == 4, "Wrong trigger return");
        }
        script.Done();
    }

    private static async Task Split(bool fail)
    {
        var script = new Script();
        var terminal = script.Plan("Give(7)");
        var ledger = script.Plan("Audit(7)");
        var fetch = script.Plan("Fetch(7)");
        var end = fail ? null : script.Plan("Ask(7)", terminal);
        var result = Cases.Split(7, script.Ask, script.Give, script.Audit, script.Fetch, default);

        // None of the three can observe a reply until all have entered.
        await Task.WhenAll(terminal.Wait(result), ledger.Wait(result), fetch.Wait(result));
        var error = new IOException("first terminal operation");
        if (fail) terminal.Reply.SetException(error);
        else
        {
            terminal.Reply.SetResult(1);
            await end!.Wait(result);
            end.Reply.SetResult(2);
        }
        fetch.Reply.SetResult(17);
        Expect(!result.IsCompleted, "Independent audit still pending");
        ledger.Reply.SetResult(8);
        if (fail) await Fails(result, error);
        else Expect(await result == 17, "Ordered effect displaced return value");
        script.Done();
    }

    private static async Task ResultFault()
    {
        var script = new Script();
        var first = script.Plan("Give(7)");
        var audit = script.Plan("Audit(7)");
        var end = script.Plan("Ask(7)", first);
        var error = new IOException("synchronous result failure");
        // The result faults before its callback can return a task. The other
        // required roots must still start, drain and surface the same failure.
        var result = Cases.Split(7, script.Ask, script.Give, script.Audit, (_, _) => throw error, default);
        await Task.WhenAll(first.Wait(result), audit.Wait(result));
        first.Reply.SetResult(7);
        await end.Wait(result);
        end.Reply.SetResult(11);
        audit.Reply.SetResult(3);
        await Fails(result, error);
        script.Done();
    }

    private static async Task Serial(bool fail)
    {
        var script = new Script();
        var first = script.Plan("Give(7)");
        var second = script.Plan("Audit(7)", first);
        var third = fail ? null : script.Plan("Ask(7)", second);
        var last = fail ? null : script.Plan("Fetch(7)", third!);
        var result = Cases.Serial(7, script.Ask, script.Give, script.Audit, script.Fetch, default);
        await first.Wait(result);
        first.Reply.SetResult(1);
        await second.Wait(result);
        if (fail)
        {
            var error = new IOException("serial");
            second.Reply.SetException(error);
            await Fails(result, error);
        }
        else
        {
            second.Reply.SetResult(2);
            await third!.Wait(result);
            third.Reply.SetResult(3);
            await last!.Wait(result);
            last.Reply.SetResult(4);
            Expect(await result == 4, "Wrong serial result");
        }
        script.Done();
    }

    private static async Task Shared(bool fail)
    {
        var script = new Script();
        var read = script.Plan("Ask(7)");
        var merge = fail ? null : script.Plan("Merge(42,42)", read);
        var result = Cases.Shared(7, script.Ask, script.Merge, default);
        await read.Wait(result);
        if (fail)
        {
            var error = new IOException("one root fault");
            read.Reply.SetException(error);
            await Fails(result, error);
        }
        else
        {
            read.Reply.SetResult(42);
            await merge!.Wait(result);
            merge.Reply.SetResult(-1);
            Expect(await result == 84, "Lost the shared result");
        }
        script.Done();
    }

    private static async Task Arguments(bool fail)
    {
        var script = new Script();
        var left = script.Plan("Fetch(8)");
        var right = script.Plan("Fetch(9)");
        var merge = fail ? null : script.Plan("Merge(18,19)", left, right);
        var tail = fail ? null : script.Plan("Ask(9)", merge!);
        var result = Cases.Arguments(8, 9, script.Ask, script.Merge, script.Fetch, default);
        await Task.WhenAll(left.Wait(result), right.Wait(result));
        var error = new IOException("argument");
        if (fail) right.Reply.SetException(error);
        else right.Reply.SetResult(19);
        Expect(!result.IsCompleted, "Undrained argument");
        left.Reply.SetResult(18);
        if (fail) await Fails(result, error);
        else
        {
            await merge!.Wait(result);
            merge.Reply.SetResult(7);
            await tail!.Wait(result);
            tail.Reply.SetResult(9);
            Expect(await result == 8, "Wrong arguments result");
        }
        script.Done();
    }

    private static async Task Isolation()
    {
        using var owner = new CancellationTokenSource();
        var first = new Script(owner.Token);
        var second = new Script();
        var held = first.Plan("Give(1)");
        var independent = second.Plan("Give(1)");
        var last = second.Plan("Give(3)", independent);
        var a = Cases.Branch(1, 1, 2, 3, first.Ask, first.Give, owner.Token);
        var b = Cases.Branch(0, 1, 2, 3, second.Ask, second.Give, default);
        await Task.WhenAll(held.Wait(a), independent.Wait(b));
        owner.Cancel();
        independent.Reply.SetResult(5);
        await last.Wait(b);
        last.Reply.SetResult(6);
        Expect(await b == 1 && !a.IsCompleted, "Crossed invocation or skipped provider cleanup");
        held.Reply.SetCanceled(owner.Token);
        await Canceled(a, owner.Token);
        first.Done();
        second.Done();
    }

    private static async Task Discard(bool preCanceled)
    {
        using var owner = new CancellationTokenSource();
        var script = new Script(owner.Token);
        var write = preCanceled ? null : script.Plan("Give(1)");
        if (preCanceled) owner.Cancel();
        var result = Cases.Discard(1, script.Give, script.Fetch, owner.Token);
        if (preCanceled) await Canceled(result, owner.Token);
        else
        {
            await write!.Wait(result);
            write.Reply.SetResult(17);
            Expect(await result == 1, "Lost constant result");
        }
        script.Done();
    }

    private static async Task Forward(bool selected)
    {
        var script = new Script();
        var deferred = selected ? script.Plan("Fetch(1)") : null;
        var effect = selected ? script.Plan("Give(81)", deferred!) : null;
        var result = Cases.Forward(selected ? 1 : 0, 1, script.Give, script.Fetch, default);
        if (selected)
        {
            await deferred!.Wait(result);
            deferred.Reply.SetResult(81);
            await effect!.Wait(result);
            effect.Reply.SetResult(82);
        }
        Expect(await result == (selected ? 82 : 1), "Wrong guarded result");
        script.Done();
    }

    private static async Task Sole()
    {
        var script = new Script();
        var given = script.Plan("Give(3)");
        var result = Cases.Sole(3, script.Give, default);
        await given.Wait(result);
        given.Reply.SetResult(44);
        Expect(await result == 44, "Ordered root failed to supply the result");
        script.Done();
    }

    private static async Task Burst()
    {
        var script = new Script();
        var steps = new List<Step>();
        for (int i = 0; i < 64; ++i)
            steps.Add(script.Plan("Give(3)", i == 0 ? [] : [steps[^1]]));
        var result = Cases.Burst(3, script.Give, default);
        foreach (var step in steps)
        {
            await step.Wait(result);
            step.Reply.SetResult(0);
        }
        Expect(await result == 3, "Dropped repeated effect");
        script.Done();
    }

    private static string? Resource(string name) => name switch
    {
        "Ask" or "Give" or "Merge" => "terminal",
        "Audit" => "ledger",
        "Fetch" => null,
        _ => throw new InvalidDataException($"Unexpected callback {name}")
    };

    // Derive each chain from the separate compiler graph and the fixture
    // contract. No reference to the planner, compiler or runtime model.
    private static void Metadata(string apiPath, string planPath)
    {
        static string Text(JsonElement item, string key) => item.GetProperty(key).GetString()!;
        static int[] Ids(JsonElement item, string key) =>
            [.. item.GetProperty(key).EnumerateArray().Select(e => e.GetInt32())];

        using var api = JsonDocument.Parse(File.ReadAllBytes(apiPath));
        using var plans = JsonDocument.Parse(File.ReadAllBytes(planPath));
        Expect(Text(plans.RootElement, "schema") == "monad.computation.v1", "Unexpected plan schema");
        var entries = plans.RootElement.GetProperty("exports").EnumerateArray()
            .ToDictionary(e => Text(e, "name"), e => e.GetProperty("plan"));
        Expect(entries.Count == 11, "Missing export");
        foreach (var item in api.RootElement.GetProperty("exports").EnumerateArray())
        {
            var name = Text(item, "name");
            var plan = entries[name];
            entries.Remove(name);
            Expect(item.GetProperty("isAsync").GetBoolean(), $"Synchronous ABI for {name}");
            var imports = new HashSet<string>(StringComparer.Ordinal);
            foreach (var callback in item.GetProperty("clrImports").EnumerateArray())
            {
                var resource = Resource(Text(callback, "name"));
                Expect(imports.Add(Text(callback, "name")), $"Repeated import on {name}");
                Expect(Text(callback, "effect") == (resource == null ? "read" : "ordered"), "Wrong import effect");
                if (resource != null) Expect(Text(callback, "resource") == resource, "Wrong resource binding");
            }

            var graph = item.GetProperty("graph");
            int result = graph.GetProperty("result").GetInt32();
            Expect(plan.GetProperty("result").GetInt32() == result, $"Wrong result for {name}");
            var steps = plan.GetProperty("steps").EnumerateArray().ToArray();
            Expect(steps.Length == graph.GetProperty("nodes").GetArrayLength(), $"Wrong plan size for {name}");
            var last = new Dictionary<string, int>();
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in graph.GetProperty("nodes").EnumerateArray())
            {
                int id = node.GetProperty("id").GetInt32();
                var step = steps[id - 1];
                var activity = step.GetProperty("activity");
                var op = Text(node, "op");
                var callback = op == "ClrCall" ? Text(node, "resource") : null;
                if (callback != null) referenced.Add(callback);
                string? key = callback == null ? null : Resource(callback);
                string form = op switch
                {
                    "Parameter" => "argument", "Const" => "constant", "Select" => "select", _ => "apply"
                };
                string effect = callback == null ? "pure" : key == null ? "read" : "ordered";
                int? previous = key != null && last.TryGetValue(key, out int old) ? old : null;
                if (key != null) last[key] = id;
                Expect(activity.GetProperty("id").GetInt32() == id &&
                    Text(activity, "name") == (callback == null ? op : "host." + callback) &&
                    Text(activity, "effect") == effect && Text(activity, "form") == form &&
                    activity.GetProperty("literal").Deserialize<int?>() == node.GetProperty("literal").Deserialize<int?>() &&
                    Text(activity, "type") == Text(node, "kind") &&
                    activity.GetProperty("resource").GetString() == key &&
                    step.GetProperty("previous").Deserialize<int?>() == previous,
                    $"Wrong operation or ordering for {name} slot {id}");
                foreach (var field in new[] { "inputs", "guards", "after" })
                    Expect(Ids(node, field).SequenceEqual(Ids(activity, field)), $"{name} slot {id} lost {field}");
            }
            Expect(imports.SetEquals(referenced), $"Inconsistent ABI for {name}");
            int[] roots = [result, .. last.Values.Where(id => id != result).Order()];
            Expect(Ids(plan, "roots").SequenceEqual(roots), $"Wrong completion roots for {name}");
        }
        Expect(entries.Count == 0, "Missing API exports");
    }

    private static async Task Main(string[] args)
    {
        Metadata(args[0], args[1]);
        int count = 0;
        async Task Run(string name, Func<Task> test)
        {
            try
            {
                await Task.Run(test).WaitAsync(TimeSpan.FromSeconds(10));
                count++;
            }
            catch (Exception error) { throw new InvalidDataException($"Failed {name}", error); }
        }
        foreach (int flag in new[] { 0, 1 })
        foreach (int failure in new[] { 0, 1, 2, 3 })
            if (flag != 0 || failure != 2)
                await Run($"branch flag={flag} fail={failure}", () => Branch(flag, failure));
        foreach (int? flag in new int?[] { 0, 1, null })
            await Run($"trigger flag={flag}", () => Trigger(flag));
        foreach (bool selected in new[] { false, true })
            await Run($"forward selected={selected}", () => Forward(selected));
        foreach (bool fail in new[] { false, true })
        {
            await Run($"skipped tail fail={fail}", () => SkippedTail(fail));
            await Run($"split fail={fail}", () => Split(fail));
            await Run($"serial fail={fail}", () => Serial(fail));
            await Run($"shared fail={fail}", () => Shared(fail));
            await Run($"arguments fail={fail}", () => Arguments(fail));
            await Run($"pre-canceled={fail}", () => Discard(fail));
        }
        await Run("single root", Sole);
        await Run("synchronous result failure", ResultFault);
        await Run("isolation and cancellation", Isolation);
        await Run("expanded effects", Burst);
        Console.WriteLine($"PASS {count} gated ordered-effect cases and 11 export plans");
    }
}
