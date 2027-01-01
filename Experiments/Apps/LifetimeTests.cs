// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Apps;

public static class LifetimeTests
{
    // Gates determine every interleaving. This bound only catches a stalled run.
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    public static async Task Test()
    {
        await CompletionRaces();
        await ThrowingCallbacks();
        await SharedDemand();
        await SlotHandoff(callbackFails: false);
        await SlotHandoff(callbackFails: true);
        await UnstartedRead();
        await ObserverFailure();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException($"Lifetime: {message}");
    }

    private static TaskCompletionSource<T> Gate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Node Op(string id, string op, params string[] inputs) =>
        new($"main/{id}", "main", "/functions/0/body/0", op, inputs.Select(s => $"main/{s}").ToArray(),
            op == "const" ? 42 : null, op == "read" ? id : null, [], [], []);

    private static Node Read(string name) => Op(name, "read");

    private static Task<Report> Start(Node[] nodes, Runtime.Provider provider,
        Action<Transition>? observe = null, int maxReads = 256)
    {
        var graph = new Flow(1, nodes.Select((node, i) => node with { Location = $"/functions/0/body/{i}" }).ToArray(),
            new() { ["result"] = nodes[^1].Id });
        var inputs = nodes.Where(n => n.Op == "read").Select(n => n.Resource!)
            .Select(name => new Input(name, name, 0, name == "flag" ? 0 : 1, name is "slow" or "peer")).ToArray();
        var manifest = new Manifest("Lifetime", "Controlled reads", inputs, []);
        int Eval(int i, int a, int b) => nodes[i].Op switch
        {
            "const" => nodes[i].Value!.Value,
            "read" or "select" => a,
            "add" => unchecked(a + b),
            _ => throw new InvalidDataException(nodes[i].Op)
        };
        return Runtime.Run(graph, manifest, Eval, inputs.ToDictionary(i => i.Name, i => i.Value),
            new(MaxReads: maxReads), observe, provider);
    }

    private static void Finished(Report report, int result, bool success)
    {
        Require(report.Result == result && report.Success == success, $"expected result {result}, success {success}");
        Require(report.Events.Where(e => e.Kind == "publish").Select(e => e.Value).SequenceEqual([result]),
            "expected exactly one publication");
        Require(report.Events.Count(e => e.Kind == "drain") == 1 && report.Events[^1].Kind == "drain"
            && report.Events[^1].Value == result, "missing, duplicate or premature drain");
    }

    private static Transition Terminal(Report report, string name, string state, int requests, int starts = 1)
    {
        var events = report.Events.Where(e => e.Resource == name).ToArray();
        Require(events.Count(e => e.Kind == "start") == starts &&
            events.Count(e => e.Kind == "cancel-request") == requests, $"{name} start/request count");
        var terminals = events.Where(e => e.Kind is "failed" or "ok" or "canceled" or "blocked" or "skipped").ToArray();
        Require(terminals.Length == 1 && terminals[0].Kind == state && events[^1] == terminals[0],
            $"{name} expected one final {state}, saw {string.Join(", ", events.Select(e => e.Kind))}");
        return terminals[0];
    }

    private enum Arrival { Before, During, After }

    private static async Task CompletionRaces()
    {
        foreach (var arrival in Enum.GetValues<Arrival>())
        foreach (var outcome in new[] { "value", "fault", "foreign", "own" })
        {
            var pending = Gate<int>();
            var signaled = Gate<bool>();
            CancellationToken token = default;
            void Complete()
            {
                switch (outcome)
                {
                    case "value": pending.SetResult(17); break;
                    case "fault": pending.SetException(new IOException("provider failed")); break;
                    case "foreign": pending.SetCanceled(new CancellationToken(true)); break;
                    case "own": pending.SetCanceled(token); break;
                }
            }

            // At the request event the scheduler may still be about to signal the
            // token. Avoid classifying a same-token cancellation at that boundary.
            if (arrival == Arrival.During && outcome == "own") continue;
            var run = Start([Read("slow"), Read("flag"), Op("fast", "const"),
                Op("answer", "select", "flag", "slow", "fast")], (input, value, stop) =>
            {
                if (input.Name != "slow") return Task.FromResult(value);
                token = stop;
                stop.Register(() => signaled.TrySetResult(true));
                if (arrival == Arrival.Before) Complete();
                return pending.Task;
            }, e =>
            {
                if (arrival == Arrival.During && e.Kind == "cancel-request") Complete();
            });

            if (arrival == Arrival.After)
            {
                await signaled.Task.WaitAsync(Watchdog);
                Require(!run.IsCompleted, "request counted as acknowledgement");
                Complete();
            }
            var report = await run.WaitAsync(Watchdog);
            var state = outcome == "value" ? "ok" : outcome == "own" && arrival == Arrival.After ? "canceled" : "failed";
            Finished(report, 42, state != "failed");
            var final = Terminal(report, "slow", state, arrival == Arrival.Before ? 0 : 1);
            if (outcome == "value") Require(final.Value == 17, "lost successful provider completion");
            if (outcome == "fault") Require(final.Error?.Contains("provider failed") == true, "lost provider fault");
            if (arrival == Arrival.Before) Require(!token.IsCancellationRequested, "signaled a completed provider");
        }
    }

    private static async Task ThrowingCallbacks()
    {
        var slow = Gate<int>();
        var peer = Gate<int>();
        var signaled = Gate<bool>();
        var run = Start([Read("slow"), Read("peer"), Op("answer", "const")], (input, _, token) =>
        {
            if (input.Name == "peer")
            {
                token.Register(() => peer.TrySetCanceled(token));
                return peer.Task;
            }
            token.Register(() => throw new IOException("first callback"));
            token.Register(() =>
            {
                signaled.TrySetResult(true);
                throw new InvalidOperationException("second callback");
            });
            return slow.Task;
        });
        try
        {
            await signaled.Task.WaitAsync(Watchdog);
            Require(!run.IsCompleted, "callback fault discarded the outstanding provider");
            slow.SetException(new IOException("late provider"));
            var report = await run.WaitAsync(Watchdog);
            Finished(report, 42, false);
            Terminal(report, "peer", "canceled", 1);
            var failure = Terminal(report, "slow", "failed", 1);
            foreach (var message in new[] { "first callback", "second callback", "late provider" })
                Require(failure.Error?.Contains(message) == true, $"lost {message}");
        }
        finally
        {
            slow.TrySetResult(0);
            peer.TrySetResult(0);
        }
    }

    private static async Task SharedDemand()
    {
        foreach (bool use in new[] { false, true })
        {
            var slow = Gate<int>();
            var decision = Gate<int>();
            var recorded = Gate<bool>();
            CancellationToken token = default;
            var run = Start([Read("slow"), Read("flag"), Read("decision"), Op("fast", "const"),
                Op("twice", "add", "slow", "slow"), Op("left", "select", "flag", "twice", "fast"),
                Op("right", "select", "decision", "twice", "fast"), Op("answer", "add", "left", "right")],
                (input, value, stop) =>
                {
                    if (input.Name == "decision") return decision.Task;
                    if (input.Name != "slow") return Task.FromResult(value);
                    token = stop;
                    stop.Register(() => slow.TrySetCanceled(stop));
                    return slow.Task;
                }, e =>
                {
                    if (e.Resource == "decision" && e.Kind == "ok") recorded.TrySetResult(true);
                });
            Require(token.CanBeCanceled && !token.IsCancellationRequested && !run.IsCompleted,
                "lost shared read before final decision");
            decision.SetResult(use ? -1 : 0);
            await recorded.Task.WaitAsync(Watchdog);
            if (use) slow.SetResult(5);
            var report = await run.WaitAsync(Watchdog);
            Finished(report, use ? 52 : 84, true);
            Terminal(report, "slow", use ? "ok" : "canceled", use ? 0 : 1);
        }
    }

    private static async Task SlotHandoff(bool callbackFails)
    {
        // The provider has finished, but its callback needs the next provider
        // to start. Holding the read slot until callbacks finish would deadlock.
        var slow = Gate<int>();
        var started = Gate<bool>();
        var published = Gate<bool>();
        var release = Gate<bool>();
        var run = Start([Read("slow"), Read("flag"), Read("next"),
            Op("answer", "select", "flag", "slow", "next")], (input, value, token) =>
        {
            if (input.Name == "flag") return Task.FromResult(value);
            if (input.Name == "next")
            {
                Require(slow.Task.IsCanceled, "slot reused before provider settled");
                started.TrySetResult(true);
                return Task.FromResult(31);
            }
            token.Register(() =>
            {
                slow.TrySetCanceled(token);
                started.Task.WaitAsync(Watchdog).GetAwaiter().GetResult();
                release.Task.WaitAsync(Watchdog).GetAwaiter().GetResult();
                if (callbackFails) throw new IOException("cleanup fault");
            });
            return slow.Task;
        }, e =>
        {
            if (e.Kind == "publish") published.TrySetResult(true);
        }, maxReads: 1);
        try
        {
            await published.Task.WaitAsync(Watchdog);
            Require(!run.IsCompleted, "drained before callback returned");
        }
        finally { release.TrySetResult(true); }
        var report = await run.WaitAsync(Watchdog);
        Finished(report, 31, !callbackFails);
        var terminal = Terminal(report, "slow", callbackFails ? "failed" : "canceled", 1);
        if (callbackFails) Require(terminal.Error?.Contains("cleanup fault") == true, "lost callback-only failure");
        Terminal(report, "next", "ok", 0);
    }

    private static async Task UnstartedRead()
    {
        var blocker = Gate<int>();
        var run = Start([Read("required"), Read("slow"), Read("flag"),
            Op("answer", "select", "flag", "slow", "required")], (input, value, _) => input.Name switch
        {
            "required" => blocker.Task,
            "flag" => Task.FromResult(value),
            _ => throw new InvalidOperationException("unused provider was invoked")
        }, maxReads: 1);
        blocker.SetResult(23);
        var report = await run.WaitAsync(Watchdog);
        Finished(report, 23, true);
        Require(Terminal(report, "slow", "canceled", 0, starts: 0).Error == "unused before start",
            "queued abandonment confused with provider acknowledgement");
    }

    private static async Task ObserverFailure()
    {
        var slow = Gate<int>();
        var peer = Gate<int>();
        var failure = new IOException("event sink closed");
        var run = Start([Read("slow"), Read("peer"), Op("answer", "const")], (input, _, token) =>
        {
            var pending = input.Name == "slow" ? slow : peer;
            token.Register(() => pending.TrySetCanceled(token));
            return pending.Task;
        }, e =>
        {
            if (e.Kind == "publish") throw failure;
        });
        try
        {
            await run.WaitAsync(Watchdog);
            throw new InvalidDataException("Lost observer failure");
        }
        catch (IOException ex) when (ReferenceEquals(ex, failure))
        {
            Require(slow.Task.IsCanceled && peer.Task.IsCanceled, "observer failure stranded a provider");
        }
        finally
        {
            slow.TrySetResult(0);
            peer.TrySetResult(0);
        }
    }
}
