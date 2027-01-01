// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Monad.Compiler;
using Monad.Data;

namespace Monad.DemandChecks;

internal static class Program
{
    // Only a deadlock watchdog. Providers advance when released by the test.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource<T> Gate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private sealed class Provider
    {
        private readonly TaskCompletionSource<CancellationToken> started = Gate<CancellationToken>();
        private readonly TaskCompletionSource<string> reply = Gate<string>();
        public Task<CancellationToken> Started => started.Task;
        public Task<string> Read(CancellationToken token)
        {
            Check(started.TrySetResult(token), "Provider started twice");
            return reply.Task;
        }

        public void Send(string value) => reply.SetResult(value);
        public void Fail() => reply.SetException(new IOException("supplier offline"));
        public async Task WaitForStop()
        {
            var token = await Started;
            var stopped = Gate<bool>();
            using var registration = token.Register(() => stopped.TrySetResult(true));
            await stopped.Task;
        }

        public void AcknowledgeStop() => reply.SetCanceled(Started.Result);
    }

    private sealed class Scenario
    {
        private readonly DataGraph graph;
        private readonly Dictionary<string, Provider> providers;
        private readonly ConcurrentDictionary<(string, int), TaskCompletionSource<DataEvent>> events = new();
        private readonly Task<DataReport> run;
        public Provider this[string resource] => providers[resource];
        public int Id(string resource) => graph.Nodes.Single(n => n.Resource == resource).Id;
        public int Op(string name) => graph.Nodes.Single(n => n.Op == name).Id;
        public int SourceParse => graph.Nodes.Single(n => n.Op == "ParseInt" && n.Inputs is [0]).Id;
        public int Result => graph.Result;

        public Scenario(string code, DemandMode? mode)
        {
            var analysis = DataCompiler.Analyze(SyntaxTree.ParseText(code, "case.msf"));
            graph = analysis.Graph ?? throw new InvalidDataException(string.Join(", ", analysis.Diagnostics));
            providers = graph.Nodes.Where(n => n.Op == "ReadText").ToDictionary(n => n.Resource!, _ => new Provider());
            Task<string> Read(string resource, CancellationToken token) => this[resource].Read(token);
            void Observe(DataEvent e) => Signal(e.Kind, e.Id).SetResult(e);
            run = mode is { } policy
                ? DataRuntime.RunAsync(graph, "invalid", Read, Observe, policy)
                : DataRuntime.RunAsync(graph, "invalid", Read, Observe);
        }

        private TaskCompletionSource<DataEvent> Signal(string kind, int id) =>
            events.GetOrAdd((kind, id), _ => Gate<DataEvent>());

        public async Task Until(string kind, int id)
        {
            var signal = Signal(kind, id).Task;
            await Task.WhenAny(signal, run);
            if (!signal.IsCompleted)
                throw new InvalidDataException($"Missing {kind}({id}) in {string.Join(", ", (await run).Events.AsEnumerable())}");
        }

        public async Task NeverStart(string resource)
        {
            var provider = this[resource];
            await Task.WhenAny(run, provider.Started);
            Check(!provider.Started.IsCompleted, $"Unexpected read of {resource}");
        }

        public void Pending() => Check(!run.IsCompleted, "Scope drained before provider settled");

        public int At(string kind, int id)
        {
            var signal = Signal(kind, id).Task;
            Check(signal.IsCompletedSuccessfully, $"Missing {kind}({id})");
            return signal.Result.Index;
        }

        public async Task Finish(string? expected, bool success, int? failed = null, int? canceled = null)
        {
            var report = await run;
            Check(report.Result == expected && report.Success == success,
                $"Expected {expected ?? "<blocked>"} success={success}, got {report.Result} success={report.Success}");
            var trace = report.Events;
            Check(trace.Length == events.Count && trace.Select((e, index) => e.Index == index &&
                events.TryGetValue((e.Kind, e.Id), out var observed) && observed.Task.IsCompletedSuccessfully &&
                observed.Task.Result == e).All(matches => matches), "Observer and report differ");
            Check(trace[^1] is { Kind: "drain", Live: 0 } && trace[^1].Id == Result, "Missing final drain");
            Check(trace.Count(e => e.Kind == "publish") == (expected == null ? 0 : 1), "Incorrect publication count");
            Check(trace.Where(e => e.Kind == "failed").Select(e => e.Id).SequenceEqual(failed is int f ? [f] : []),
                "Wrong failure attribution");
            foreach (var kind in new[] { "cancel-request", "canceled" })
                Check(trace.Where(e => e.Kind == kind).Select(e => e.Id).SequenceEqual(canceled is int c ? [c] : []),
                    $"Wrong {kind} events");
            foreach (var (name, provider) in providers)
            {
                int id = Id(name);
                Check(provider.Started.IsCompleted == trace.Any(e => e.Id == id && e.Kind == "start"),
                    $"Trace disagrees with provider admission for {name}");
                if (provider.Started.IsCompleted)
                    Check(provider.Started.Result.IsCancellationRequested == (id == canceled), $"Wrong stop for {name}");
            }
        }
    }

    private const string Hoisted = """
        text main(text source) {
            var rate = ReadText(input.rate);
            var choice = ReadText(input.choice);
            var n = ParseInt(choice);
            var value = Pick(n, source, rate);
            return value;
        }
        text Pick(int n, text fallback, text remote) {
            if (n < 10) { return fallback; }
            else { return remote; }
        }
        """;

    private const string Nested = """
        text main(text source) {
            var choice = ReadText(input.choice);
            var n = ParseInt(choice);
            if (n < 10) { return source; }
            else { var rate = ReadText(input.rate); return rate; }
        }
        """;

    private static async Task ReadChoice(DemandMode? mode, bool nested, bool selected)
    {
        var test = new Scenario(nested ? Nested : Hoisted, mode);
        var rate = test["rate"];
        int id = test.Id("rate");
        bool early = !nested && mode is DemandMode.Prefetch or DemandMode.Eager;
        await test["choice"].Started;
        if (early) await rate.Started;
        test["choice"].Send(selected ? "10" : "4");

        if (selected)
        {
            await rate.Started;
            rate.Send("13");
            await test.Finish("13", true);
            test.At("ok", id);
        }
        else if (early)
        {
            await test.Until("publish", test.Result);
            test.Pending();
            if (mode == DemandMode.Prefetch)
            {
                await rate.WaitForStop();
                test.Pending();
                rate.AcknowledgeStop();
                await test.Finish("invalid", true, canceled: id);
                Check(test.At("publish", test.Result) < test.At("cancel-request", id) &&
                    test.At("cancel-request", id) < test.At("canceled", id), "Incorrect stop sequence");
            }
            else
            {
                rate.Fail();
                await test.Finish("invalid", false, failed: id);
                Check(test.At("publish", test.Result) < test.At("failed", id), "Lost late failure");
            }
        }
        else
        {
            await test.NeverStart("rate");
            await test.Finish("invalid", true);
            test.At("skipped", id);
        }

        if (early || selected)
            Check((test.At("start", id) < test.At("ok", test.Op("Less"))) == early, "Wrong read admission");
    }

    private static async Task ParseChoice(DemandMode mode, bool nested, bool selected)
    {
        // The input is invalid and available from the outset. Prefetch must
        // not turn an unchosen conversion into an observable failure.
        var test = new Scenario(nested ? """
            text main(text source) {
                var choice = ReadText(input.choice);
                var n = ParseInt(choice);
                if (n < 10) { return source; }
                else { var x = ParseInt(source); var value = FormatInt(x); return value; }
            }
            """ : """
            text main(text source) {
                var x = ParseInt(source);
                var choice = ReadText(input.choice);
                var n = ParseInt(choice);
                var value = Pick(n, source, x);
                return value;
            }
            text Pick(int n, text fallback, int x) {
                if (n < 10) { return fallback; }
                else { var value = FormatInt(x); return value; }
            }
            """, mode);
        int parse = test.SourceParse;
        bool early = !nested && mode == DemandMode.Eager;
        await test["choice"].Started;
        if (early) await test.Until("failed", parse);
        test["choice"].Send(selected ? "10" : "4");
        bool fails = early || selected;
        await test.Finish(selected ? null : "invalid", !fails, fails ? parse : null);
        if (fails)
            Check((test.At("start", parse) < test.At("ok", test.Op("Less"))) == early,
                "Wrong conversion admission");
        else test.At("skipped", parse);
        if (selected) test.At("blocked", test.Result);
    }

    private static async Task Shared(DemandMode mode, bool rateFirst, bool selected)
    {
        // Rate has both a conditional and a definite consumer. The same read
        // must stay live if the first drops it or if its value arrives early.
        var test = new Scenario(Hoisted.Replace("return value;",
            "var pair = Concat(value, rate); return pair;"), mode);
        var rate = test["rate"];
        var choice = test["choice"];
        await Task.WhenAll(rate.Started, choice.Started);
        if (rateFirst)
        {
            rate.Send("13");
            await test.Until("ok", test.Id("rate"));
            choice.Send(selected ? "10" : "4");
        }
        else
        {
            choice.Send(selected ? "10" : "4");
            await test.Until("ok", test.Op(selected ? "Less" : "Select"));
            test.Pending();
            rate.Send("13");
        }
        await test.Finish(selected ? "1313" : "invalid13", true);
        Check(test.At("start", test.Id("rate")) < test.At("ok", test.Id("choice")) &&
            test.At("start", test.Id("choice")) < test.At("ok", test.Id("rate")), "Serialized required reads");
    }

    private static async Task Unused(DemandMode mode)
    {
        var test = new Scenario("""
            text main(text source) {
                var extra = ReadText(input.extra);
                var ignored = ParseInt(extra);
                return source;
            }
            """, mode);
        int extra = test.Id("extra"), parse = test.Op("ParseInt");
        await test.Until("publish", test.Result);
        if (mode == DemandMode.Eager)
        {
            await test["extra"].Started;
            test.Pending();
            test["extra"].Send("bad");
            await test.Finish("invalid", false, failed: parse);
            Check(test.At("ok", extra) > test.At("publish", test.Result) &&
                test.At("start", parse) > test.At("ok", extra), "Lost work after publication");
        }
        else
        {
            await test.NeverStart("extra");
            await test.Finish("invalid", true);
            test.At("skipped", extra);
            test.At("skipped", parse);
        }
    }

    private static async Task Serial(DemandMode mode, bool fail)
    {
        var test = new Scenario("""
            text main(text source) {
                var ignored = CheckBoth(source);
                return source;
            }
            serial text CheckBoth(text value) {
                var first = ReadText(input.first);
                var n = ParseInt(first);
                var last = ReadText(input.last);
                return value;
            }
            """, mode);
        await test["first"].Started;
        test["first"].Send(fail ? "bad" : "1");
        int parse = test.Op("ParseInt"), last = test.Id("last");
        if (fail)
        {
            await test.NeverStart("last");
            await test.Finish(null, false, failed: parse);
            test.At("blocked", last);
        }
        else
        {
            await test["last"].Started;
            test.Pending();
            test["last"].Send("done");
            await test.Finish("invalid", true);
            Check(test.At("ok", parse) < test.At("start", last) &&
                test.At("ok", last) < test.At("publish", test.Result), "Bypassed serial completion");
        }
    }

    private static async Task SerialGuard(DemandMode mode, bool valid)
    {
        // A skipped branch satisfies the serial join. A failed predicate
        // suppresses both providers and must never authorize publication.
        var test = new Scenario("""
            serial text main(text source) {
                var choice = ReadText(input.choice);
                var n = ParseInt(choice);
                if (n < 10) { var a = ReadText(input.first); return a; }
                else { var b = ReadText(input.second); return b; }
            }
            """, mode);
        await test["choice"].Started;
        test["choice"].Send(valid ? "4" : "bad");
        if (valid)
        {
            await test["first"].Started;
            test["first"].Send("retail");
            await test.NeverStart("second");
            await test.Finish("retail", true);
            test.At("skipped", test.Id("second"));
            Check(test.At("ok", test.Op("Less")) < test.At("start", test.Id("first")), "Bypassed guard");
        }
        else
        {
            await Task.WhenAll(test.NeverStart("first"), test.NeverStart("second"));
            await test.Finish(null, false, failed: test.Op("ParseInt"));
            test.At("blocked", test.Result);
        }
    }

    private static async Task Main()
    {
        int count = 0;
        async Task Run(string name, Task task)
        {
            try { await task.WaitAsync(Limit); }
            catch (Exception e) { throw new InvalidDataException(name, e); }
            count++;
        }

        await Run("Default demand", ReadChoice(null, false, false));
        foreach (var mode in Enum.GetValues<DemandMode>())
        {
            foreach (bool nested in new[] { false, true })
            foreach (bool selected in new[] { false, true })
            {
                string label = $"{mode} nested={nested} selected={selected}";
                await Run($"Read {label}", ReadChoice(mode, nested, selected));
                await Run($"Parse {label}", ParseChoice(mode, nested, selected));
            }
            foreach (bool selected in new[] { false, true })
            {
                await Run($"{mode} rate first selected={selected}", Shared(mode, true, selected));
                await Run($"{mode} choice first selected={selected}", Shared(mode, false, selected));
            }
            await Run($"{mode} unused", Unused(mode));
            await Run($"{mode} serial success", Serial(mode, false));
            await Run($"{mode} serial failure", Serial(mode, true));
            await Run($"{mode} serial skip", SerialGuard(mode, true));
            await Run($"{mode} failed predicate", SerialGuard(mode, false));
        }
        Console.WriteLine($"Demand checks passed ({count} cases).");
    }
}
