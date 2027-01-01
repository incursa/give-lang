// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Data;

internal static class GraphTests
{
    public static async Task Test()
    {
        await Postage(false);
        await Postage(true);
        await SerialControl();
        await ReleasedPredicate();
        foreach (bool rateFirst in new[] { true, false })
            foreach (bool selected in new[] { true, false })
                await Choice(rateFirst, selected);
    }

    private static async Task ReleasedPredicate()
    {
        var tree = SyntaxTree.ParseText("""
            text main(text source) {
                var n = ParseInt(source);
                var local = Choose(n, source);
                var remote = ReadText(input.rate);
                var joined = Concat(local, remote);
                return joined;
            }
            text Choose(int n, text raw) {
                if (n) { return raw; }
                else { var unused = Trim(raw); return unused; }
            }
            """);
        var graph = DataCompiler.Analyze(tree).Graph!;
        int trim = graph.Nodes.Single(n => n.Op == "Trim").Id;
        foreach (var mode in Enum.GetValues<DemandMode>())
        {
            var explanations = new List<DataExplanation>();
            var report = await DataRuntime.RunCore(graph, "1", (_, _) => Task.FromResult("2"),
                null, mode, explanations);
            var skipped = report.Events.Single(e => e.Id == trim && e.Kind == "skipped");
            Require(report is { Success: true, Result: "12" } && report.Events.Last().Live == 0 &&
                explanations.Count == report.Events.Length &&
                explanations[skipped.Index].Reason == "A branch condition excluded this operation.",
                "A released predicate lost its explanation.");
        }
    }

    private static DataGraph Compile(string example, string directory = "examples")
    {
        var path = Path.Combine(AppContext.BaseDirectory, directory, example + ".msf");
        var analysis = DataCompiler.Analyze(SyntaxTree.ParseText(File.ReadAllText(path), path));
        return analysis.Graph ?? throw new InvalidOperationException(string.Join(", ", analysis.Diagnostics));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Both reads succeed, including a provider that finishes despite cancellation.
    // The first successful read releases the second, forcing each order without timers.
    private static async Task Choice(bool rateFirst, bool selected)
    {
        var graph = Compile("choice", "fixtures");
        string first = rateFirst ? "rate" : "test";
        int firstId = graph.Nodes.Single(n => n.Resource == first).Id;
        int parse = graph.Nodes.First(n => n.Op == "ParseInt").Id;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> Read(string key, CancellationToken _)
        {
            if (key != first) await release.Task;
            return key == "rate" ? "bad" : selected ? "10" : "1";
        }
        var report = await DataRuntime.RunAsync(graph, "raw", Read, e =>
        {
            if (e.Id == firstId && e.Kind == "ok") release.SetResult();
        }, DemandMode.Prefetch).WaitAsync(TimeSpan.FromSeconds(5));
        Require(report.Events.Count(e => e.Kind == "ok" && graph.Nodes[e.Id-1].Op == "ReadText") == 2,
            "Both suppliers must succeed.");
        Require(report.Success == !selected && report.Result == (selected ? null : "raw"),
            "A losing conversion changed the result.");
        Require(report.Events.Any(e => e.Id == parse && e.Kind == (selected ? "failed" : "skipped")),
            "Conversion attempted without a selected use, or omitted when required.");
    }

    private static async Task Postage(bool bulk)
    {
        var graph = Compile("postage");
        var requests = new Dictionary<string, (CancellationToken Stop, TaskCompletionSource<string> Gate)>();
        Task<string> Read(string key, CancellationToken stop)
        {
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            requests.Add(key, (stop, gate));
            return gate.Task.WaitAsync(stop);
        }

        string addresses = " Oslo\nLima\r\nOslo\n \n" + (bulk ? "東京" : "");
        var pending = DataRuntime.RunAsync(graph, addresses, Read, mode: DemandMode.Prefetch);
        var fee = requests["baseFee"];
        var rate = requests["bulkRate"];
        Require(!pending.IsCompleted && !fee.Stop.IsCancellationRequested &&
            rate.Stop.IsCancellationRequested == !bulk, "Incorrect demand while both reads are held.");
        if (bulk) rate.Gate.SetResult("9");
        fee.Gate.SetResult("20");
        var report = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Require(report.Success && report.Result == (bulk ? "47" : "50"), "Incorrect computed postage.");
        Require(report.Events.Last() is { Kind: "drain", Live: 0 }, "Slots survived drain.");
        int[] started = [.. report.Events.Where(e => e.Kind == "start").Take(2).Select(e => e.Id)];
        Require(started.SequenceEqual(graph.Nodes.Where(n => n.Op == "ReadText").Select(n => n.Id)),
            "Both reads should start before synchronous calculations.");
    }

    // A verifier can validate a graph's shape without knowing its source. Remove
    // permission edges and compare observable demand even though the values agree.
    private static async Task SerialControl()
    {
        var original = Compile("serial");
        var changed = original with { Nodes = [.. original.Nodes.Select(n => n with { After = [] })] };
        DataVerifier.Verify(changed);
        var normal = await Probe(original);
        var mutant = await Probe(changed);
        Require(normal.Result == "48" && mutant.Result == normal.Result &&
            normal.Success && mutant.Success, "Expected equal retail results.");
        Require(!normal.Events.Any(e => e.Kind == "cancel-request") &&
            mutant.Events.Any(e => e.Kind == "cancel-request"), "Failed to detect missing serial permission.");

        static async Task<DataReport> Probe(DataGraph graph)
        {
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = DataRuntime.RunAsync(graph, "4", (_, stop) => gate.Task.WaitAsync(stop), mode: DemandMode.Prefetch);
            gate.TrySetResult("13");
            return await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
