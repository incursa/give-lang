// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text;
using Monad.Compiler;
using Monad.Data;

namespace Monad.DataLifetime;

internal static class Program
{
    // Only a stall watchdog. All ordering is established by provider or event gates.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource<T> Gate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static DataNode Node(int id, string op, TextKind kind, params int[] inputs) =>
        new(id, op, kind, [.. inputs], new TextSpan(id, 1));
    private static DataNode Read(int id, string resource) => Node(id, "ReadText", TextKind.Text) with { Resource = resource };

    private static DataGraph Compile(string file, string? source = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", file);
        var analysis = DataCompiler.Analyze(SyntaxTree.ParseText(source ?? File.ReadAllText(path), path));
        return analysis.Graph ?? throw new InvalidDataException($"{file}: {string.Join(", ", analysis.Diagnostics)}");
    }

    private sealed class Session
    {
        private readonly DataGraph graph;
        private readonly ConcurrentDictionary<(string, int), TaskCompletionSource<DataEvent>> seen = new();
        public Task<DataReport> Run { get; }

        public Session(DataGraph graph, string source, Func<string, CancellationToken, Task<string>>? read = null)
        {
            this.graph = graph;
            DataVerifier.Verify(graph);
            Run = DataRuntime.RunAsync(graph, source, read, e => Event(e.Kind, e.Id).TrySetResult(e), DemandMode.Prefetch);
        }

        private TaskCompletionSource<DataEvent> Event(string kind, int id) =>
            seen.GetOrAdd((kind, id), _ => Gate<DataEvent>());

        public async Task<DataEvent> Until(string kind, int id)
        {
            var signal = Event(kind, id).Task;
            await Task.WhenAny(signal, Run).WaitAsync(Limit);
            if (!signal.IsCompleted)
                throw new InvalidDataException($"Missing {kind}({id}): {string.Join(", ", (await Run).Events.AsEnumerable())}");
            return await signal;
        }

        public async Task<DataEvent[]> Finish(string? result, bool success)
        {
            var report = await Run.WaitAsync(Limit);
            var events = report.Events;
            Require(report.Result == result && report.Success == success,
                $"Expected {result ?? "<blocked>"} success={success}, received {report.Result} success={report.Success}");
            Require(events[0] is { Kind: "input", Id: 0, Live: 1 } &&
                events[^1] is { Kind: "drain", Live: 0 } && events[^1].Id == graph.Result,
                "Input or drain has wrong lifetime");
            Require(report.PeakLive == events.Max(e => e.Live), "Incorrect peak retention");
            Require(events.Length == seen.Count, "Observer and report event counts differ");
            var utf8 = new UTF8Encoding(false, true);
            for (int i = 0; i < events.Length; i++)
            {
                var e = events[i];
                Require(e.Index == i && e.Live >= 0 && e.Live <= graph.Nodes.Length + 1 &&
                    seen.TryGetValue((e.Kind, e.Id), out var observed) &&
                    observed.Task.IsCompletedSuccessfully && observed.Task.Result == e,
                    $"Incorrect event sequence or observer mismatch at {e}");
                if (e.Preview != null)
                {
                    Require(e.Preview.Length <= 100, $"Unbounded preview at {i}");
                    _ = utf8.GetByteCount(e.Preview); // Never split a surrogate pair.
                }
            }
            var publications = events.Where(e => e.Kind == "publish").ToArray();
            Require(result == null ? publications.Length == 0 :
                publications is [{ Live: 1 }] && publications[0].Id == graph.Result, "Wrong publication lifetime");
            foreach (var node in graph.Nodes)
            {
                var trace = events.Where(e => e.Id == node.Id).Select(e => e.Kind).ToArray();
                Require(trace.Count(k => k is "ok" or "failed" or "skipped" or "blocked" or "canceled") == 1,
                    $"Wrong terminal count at {node.Id}: {string.Join(", ", trace)}");
                Require(trace.Count(k => k == "start") <= 1 && trace.Count(k => k == "cancel-request") <= 1,
                    $"Repeated attempt or stop at {node.Id}");
                if (trace.Contains("cancel-request"))
                    Require(node.Op == "ReadText" && Array.IndexOf(trace, "start") >= 0 &&
                        Array.IndexOf(trace, "start") < Array.IndexOf(trace, "cancel-request"),
                        $"Stop before admission at {node.Id}");
            }
            return events;
        }
    }

    public static async Task Main()
    {
        await CompiledQuotes();
        await IgnoredCall();
        await Shared();
        await LateCompletion();
        await CallbackFailure();
        await ObserverFailure();
        await Permissions();
        await Release();
        Console.WriteLine("PASS mixed data demand, cancellation, cleanup, permissions and slot release");
    }

    private static async Task CompiledQuotes()
    {
        var graph = Compile("quote.msf");
        var serial = Compile("serial.msf");
        int remote = graph.Nodes.Single(n => n.Op == "ReadText").Id;
        var bulkRate = Gate<string>();
        var retained = Gate<string>();
        var cleanup = Gate<bool>();
        var release = Gate<bool>();
        var bulk = new Session(graph, "10", (_, token) => bulkRate.Task.WaitAsync(token));
        var strict = new Session(serial, "4", (_, token) => retained.Task.WaitAsync(token));
        var retail = new Session(graph, "4", async (_, token) =>
        {
            try { return await Gate<string>().Task.WaitAsync(token); }
            finally
            {
                cleanup.TrySetResult(true);
                await release.Task.WaitAsync(Limit);
            }
        });
        try
        {
            await cleanup.Task.WaitAsync(Limit);
            var publication = await retail.Until("publish", graph.Result);
            var stop = await retail.Until("cancel-request", remote);
            Require(publication.Index < stop.Index && !retail.Run.IsCompleted, "Lost result or detached cleanup");
            Require(!bulk.Run.IsCompleted && !strict.Run.IsCompleted, "Cancellation crossed invocation boundaries");
            bulkRate.SetResult("13");
            retained.SetResult("13");
            var bulkEvents = await bulk.Finish("140", true);
            var strictEvents = await strict.Finish("48", true);
            void Retained(DataGraph plan, DataEvent[] trace)
            {
                int read = plan.Nodes.Single(n => n.Op == "ReadText").Id;
                Require(!trace.Any(e => e.Kind == "cancel-request") &&
                    trace.Single(e => e.Id == read && e.Kind == "ok").Index < trace.Single(e => e.Kind == "publish").Index,
                    "Canceled or bypassed a required operand or serial obligation");
            }
            Retained(graph, bulkEvents);
            Retained(serial, strictEvents);
        }
        finally { release.TrySetResult(true); }
        var events = await retail.Finish("48", true);
        Require(events.Single(e => e.Id == remote && e.Kind == "canceled").Index >
            events.Single(e => e.Kind == "cancel-request").Index, "Canceled without acknowledgement");
    }

    private static async Task IgnoredCall()
    {
        // A nonserial wrapper must preserve an ignored serial helper's completion.
        const string source = """
            text main(text source) { var unused = Wrap(source); return source; }
            text Wrap(text value) { var ignored = Fetch(value); return value; }
            serial text Fetch(text value) { var supplier = ReadText(input.rate); return value; }
            """;
        foreach (bool strict in new[] { false, true })
        {
            var graph = Compile("ignored.msf", strict ? source : source.Replace("serial text", "text"));
            int attempts = 0;
            var call = new Session(graph, "kept", (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                throw new IOException("required failure");
            });
            var events = await call.Finish(strict ? null : "kept", !strict);
            Require(attempts == (strict ? 1 : 0) && !events.Any(e => e.Kind == "cancel-request"),
                "Ignored helper lost its serial policy");
        }
    }

    private static async Task Shared()
    {
        DataGraph graph = new([
            Read(1, "shared"), Read(2, "first"), Read(3, "second"),
            Node(4, "ParseInt", TextKind.Int, 2), Node(5, "ParseInt", TextKind.Int, 3),
            Node(6, "Select", TextKind.Text, 4, 1, 0), Node(7, "Select", TextKind.Text, 5, 1, 0),
            Node(8, "Concat", TextKind.Text, 6, 7)
        ], 8);
        foreach (var (a, b, result) in new[] { ("0", "0", "xx"), ("0", "-1", "xy"), ("1", "-1", "yy") })
        {
            var value = Gate<string>();
            var first = Gate<string>();
            var last = Gate<string>();
            var token = Gate<CancellationToken>();
            var session = new Session(graph, "x", (name, stop) =>
            {
                if (name == "first") return first.Task;
                if (name == "second") return last.Task;
                Require(name == "shared" && token.TrySetResult(stop), "Shared read started twice");
                return value.Task.WaitAsync(stop);
            });
            await session.Until("start", 3);
            if (a != "0")
            {
                value.SetResult("y");
                await session.Until("ok", 1);
            }
            first.SetResult(a);
            await session.Until("ok", 6);
            Require(!(await token.Task.WaitAsync(Limit)).IsCancellationRequested, "Guessed the second decision");
            last.SetResult(b);
            await session.Until("ok", 5);
            if (a == "0" && b != "0") value.SetResult("y");
            var events = await session.Finish(result, true);
            Require(events.Skip(1).Take(3).Where(e => e.Kind == "start").Select(e => e.Id).SequenceEqual([1, 2, 3]),
                "Ready reads did not start concurrently in graph order");
            Require(events.Count(e => e.Kind == "cancel-request" && e.Id == 1) == (result == "xx" ? 1 : 0),
                "Incorrect final-consumer accounting");
        }
    }

    // The synchronous zero predicate will discard the input after eager admission.
    private static DataGraph Discard() => new([
        Read(1, "rate"), Node(2, "ParseInt", TextKind.Int, 0), Node(3, "Select", TextKind.Text, 2, 1, 0)
    ], 3);

    private static async Task LateCompletion()
    {
        foreach (bool fault in new[] { false, true })
        {
            var response = Gate<string>();
            var stopped = Gate<bool>();
            var call = new Session(Discard(), "0", (_, token) =>
            {
                token.Register(() => stopped.TrySetResult(true));
                return response.Task;
            });
            await stopped.Task.WaitAsync(Limit);
            Require(!call.Run.IsCompleted, "Stop request substituted for provider completion");
            if (fault) response.SetException(new IOException("late failure"));
            else response.SetResult("unused");
            var events = await call.Finish("0", !fault);
            var last = events.Last(e => e.Id == 1);
            Require(fault ? last is { Kind: "failed", Error: "late failure" } :
                last is { Kind: "ok", Preview: "unused" }, "Discarded the actual late outcome");
        }

        // The host may request cancellation at the same time as an unrelated
        // subsystem. Only the token handed to this provider acknowledges our stop.
        var unrelated = Gate<string>();
        var signaled = Gate<bool>();
        var race = new Session(Discard(), "0", (_, token) =>
        {
            token.Register(() => signaled.TrySetResult(true));
            return unrelated.Task;
        });
        await signaled.Task.WaitAsync(Limit);
        unrelated.SetCanceled(new CancellationToken(true));
        var raced = await race.Finish("0", false);
        Require(raced.Any(e => e is { Id: 1, Kind: "failed" }), "Foreign cancellation hid a failure");

        var immediate = new Session(Discard(), "0", (_, _) => Task.FromResult("already done"));
        var completed = await immediate.Finish("0", true);
        Require(!completed.Any(e => e.Kind == "cancel-request") && completed.Any(e => e is { Id: 1, Kind: "ok" }),
            "Signaled a completed provider");
        var foreign = new Session(Discard(), "0", (_, _) => Task.FromCanceled<string>(new CancellationToken(true)));
        var failed = await foreign.Finish("0", false);
        Require(failed.Any(e => e is { Id: 1, Kind: "failed" }), "Unrequested cancellation was hidden");
    }

    private static async Task CallbackFailure()
    {
        var response = Gate<string>();
        var entered = Gate<bool>();
        var release = Gate<bool>();
        var call = new Session(Discard(), "0", (_, token) =>
        {
            token.Register(() =>
            {
                response.TrySetException(new IOException("provider fault"));
                entered.TrySetResult(true);
                release.Task.WaitAsync(Limit).GetAwaiter().GetResult();
                throw new IOException("callback fault");
            });
            return response.Task;
        });
        try
        {
            await entered.Task.WaitAsync(Limit);
            Require(!call.Run.IsCompleted, "Detached callback cleanup");
        }
        finally { release.TrySetResult(true); }
        var events = await call.Finish("0", false);
        var error = events.Single(e => e.Kind == "failed").Error;
        Require(error != null && error.Contains("provider fault") && error.Contains("callback fault"),
            "Lost one of the two faults");
    }

    private static async Task ObserverFailure()
    {
        var response = Gate<string>();
        var signaled = Gate<CancellationToken>();
        var error = new IOException("observer stopped");
        var run = DataRuntime.RunAsync(Discard(), "0", (_, token) =>
        {
            token.Register(() => signaled.TrySetResult(token));
            return response.Task;
        }, e =>
        {
            if (e.Kind == "publish") throw error;
        }, DemandMode.Prefetch);
        var stop = await signaled.Task.WaitAsync(Limit);
        Require(!run.IsCompleted, "Observer failure detached a provider");
        response.SetCanceled(stop);
        try
        {
            await run.WaitAsync(Limit);
            throw new InvalidDataException("Lost observer error");
        }
        catch (IOException caught) when (ReferenceEquals(error, caught)) { }
    }

    private static async Task Permissions()
    {
        // A status-only predecessor must complete but its value need not stay live.
        DataGraph after = new([Read(1, "prior"), Read(2, "next") with { After = [1] }], 2);
        foreach (bool fail in new[] { false, true })
        {
            var prior = Gate<string>();
            var call = new Session(after, "ignored", (name, _) =>
                name == "prior" ? prior.Task : Task.FromResult("next"));
            await call.Until("start", 1);
            if (fail) prior.SetException(new IOException("denied"));
            else prior.SetResult("prerequisite");
            var events = await call.Finish(fail ? null : "next", !fail);
            Require(!events.Any(e => e.Kind == "cancel-request"), "Abandoned a serial obligation");
            var next = events.First(e => e.Id == 2);
            Require(next.Kind == (fail ? "blocked" : "start") && next.Live == 0 &&
                next.Index > events.Last(e => e.Id == 1).Index, "Incorrect serial admission or retention");
        }

        // A known blocker can settle Concat before the other operand arrives.
        DataGraph broken = new([
            Read(1, "unneeded"), Node(2, "ParseInt", TextKind.Int, 0),
            Node(3, "FormatInt", TextKind.Text, 2), Node(4, "Concat", TextKind.Text, 1, 3)
        ], 4);
        var failure = await new Session(broken, "bad", (_, token) =>
            Gate<string>().Task.WaitAsync(token)).Finish(null, false);
        Require(failure.Any(e => e is { Id: 1, Kind: "canceled" }) &&
            failure.Any(e => e is { Id: 4, Kind: "blocked" }), "Blocked output kept a read alive");

        DataGraph guarded = new([
            Node(1, "ParseInt", TextKind.Int, 0),
            Read(2, "unused") with { Guards = [-1] },
            Node(3, "Copy", TextKind.Text, 0) with { After = [2] }
        ], 3);
        int attempts = 0;
        Task<string> Unexpected(string _, CancellationToken token)
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult("unexpected");
        }
        var skipped = await new Session(guarded, "-1", Unexpected).Finish("-1", true);
        var blocked = await new Session(guarded, "bad", Unexpected).Finish(null, false);
        var unused = await new Session(new DataGraph([Read(1, "unused")], 0), "", Unexpected).Finish("", true);
        Require(attempts == 0 && skipped.Single(e => e.Id == 2).Kind == "skipped" &&
            blocked.Single(e => e.Id == 2).Kind == "blocked" && unused.Single(e => e.Id == 1).Kind == "skipped",
            "Attempted or signaled an inactive provider");
    }

    private static async Task Release()
    {
        // No previous slot is used again after the next value materializes.
        DataGraph chain = new([.. Enumerable.Range(1, 256).Select(id => Node(id, "Copy", TextKind.Text, id - 1))], 256);
        string large = new string('a', 98) + "🚲" + new string('b', 200);
        var events = await new Session(chain, large).Finish(large, true);
        Require(events.Where(e => e.Kind == "start").All(e => e.Live == 1) &&
            events.Where(e => e.Kind == "ok").All(e => e.Live == 2) &&
            events[0].Preview == large[..98] + "…", "Dead slots retained or preview split a surrogate");

        DataGraph mixed = new([
            Node(1, "Utf8", TextKind.Bytes, 0), Node(2, "ByteCount", TextKind.Int, 1),
            Node(3, "SplitLines", TextKind.Lines, 0), Node(4, "Count", TextKind.Int, 3),
            Node(5, "Add", TextKind.Int, 2, 4), Node(6, "FormatInt", TextKind.Text, 5)
        ], 6);
        var different = await new Session(mixed, "é\nz").Finish("6", true);
        var stored = different.Where(e => e.Kind == "ok").ToArray();
        Require(stored[0].Preview == "4 bytes" && stored[2].Preview == "2 lines" &&
            stored.Select(e => e.Live).SequenceEqual([2, 3, 3, 3, 3, 2]), "Mixed slot lifetime or preview mismatch");
    }
}
