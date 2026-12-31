using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Optimization;

internal static class Checks
{
    private static Activity Op(int id, int[] inputs, int[]? after = null, int[]? guards = null) =>
        new(id, Form.Apply, "Compute", "int", [.. inputs], [.. guards ?? []], [.. after ?? []]);

    private static Activity Ordered(int id, int[] guards, ImmutableArray<string> groups = default) =>
        Op(id, [], guards: guards) with { Effect = Effect.Ordered, Resource = "log", Groups = groups };

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var cost = new CostProfile { DefaultApplyNs = 10, ForkNs = 3 };
        var pair = Plan.Create([Op(1, []), Op(2, []), Op(3, [1, 2])], 3);
        var together = Optimizer.Analyze(pair, cost).Alternatives.Single();
        Check(together.WorkNs == 30 && together.SpanNs == 20 &&
            together.CriticalPath.SequenceEqual([2, 3]) && together.Decisions[1].Action == "fork" &&
            together.Decisions[1].Peer == 1 && together.Decisions[2].Reason == "no-peer", "pair");
        foreach (var (profile, reason) in new[]
        {
            (new CostProfile(), "unprofiled"), (cost with { Workers = 1 }, "single-worker"),
            (cost with { ForkNs = 10 }, "below-cutoff")
        })
            Check(Optimizer.Analyze(pair, profile).Alternatives.Single().Decisions[1].Reason == reason, reason);

        var gated = Plan.Create([Op(1, []), Op(2, []), Op(3, [2, 2], [1])], 3);
        var serial = Optimizer.Analyze(gated, cost).Alternatives.Single();
        Check(serial.WorkNs == 30 && serial.SpanNs == 30 && serial.CriticalPath.SequenceEqual([1, 2, 3]) &&
            serial.Decisions.All(d => d.Action == "inline"), "After releases repeated inputs only once");
        var reuse = Plan.Create([Op(1, []), Op(2, [1]), Op(3, [1]), Op(4, [2, 3])], 4);
        var shared = Optimizer.Analyze(reuse, cost with { ForkNs = 10 }).Alternatives.Single();
        Check(shared.WorkNs == 40 && shared.SpanNs == 30 && shared.Decisions[0].FuseInto == null, "fanout");

        var select = Op(4, [1, 2, 3]) with { Form = Form.Select, Name = "Select" };
        var choice = Plan.Create([Op(1, []), Op(2, [], guards: [1]), Op(3, []), select], 4);
        var choices = Optimizer.Analyze(choice, cost with { SlotNs = new() { [2] = 25 } });
        Check(choices.Complete && choices.Alternatives.Length == 2, "branch count");
        foreach (var trace in choices.Alternatives)
        {
            bool yes = trace.Predicates.Single() == 1;
            Check(trace.WorkNs == (yes ? 35 : 20) && trace.WorkNs == trace.SpanNs &&
                trace.Decisions[yes ? 2 : 1].Action == "unused" &&
                trace.Decisions[yes ? 1 : 2].StartNs == 10, "chosen arm only, including unguarded inputs");
        }
        var nested = Plan.Create([Op(1, []), Op(2, [], guards: [1]),
            Ordered(3, [1, -2]), Ordered(4, [1, 2])], 1);
        var paths = Optimizer.Analyze(nested, cost).Alternatives;
        Check(paths.Length == 3 && paths[0].Predicates.SequenceEqual([-1]) &&
            paths[0].Decisions[1].Action == "unused" &&
            paths[1].Predicates.SequenceEqual([1, -2]) && paths[2].Predicates.SequenceEqual([1, 2]),
            "short-circuit outer guard and correlate repeated tests");

        var zero = Op(1, []) with { Form = Form.Constant, Literal = 0 };
        var constant = Plan.Create([zero, Op(2, []), Op(3, []), select], 4);
        Check(Optimizer.Analyze(constant, cost).Alternatives.Single().Decisions[1].Action == "unused",
            "constant predicate");

        var resource = Plan.Create([zero, Ordered(2, []), Op(3, []),
            Ordered(4, [1]) with { After = [3] }, Ordered(5, [])], 1);
        var skipped = Optimizer.Analyze(resource, cost).Alternatives.Single();
        Check(skipped.SpanNs == 2 && skipped.WorkNs == 2 && skipped.Decisions[2].Action == "unused" &&
            skipped.Decisions[3].Action == "skip" && skipped.Decisions[4].StartNs == 1 &&
            skipped.Decisions[4].Action == "host", "skipped middle forwards order and suppresses After");
        var grouped = Plan.Create([Ordered(1, [], ["a"]), Ordered(2, [], ["b"]),
            Ordered(3, [], ["a", "b"])], 3);
        var join = Optimizer.Analyze(grouped, cost).Alternatives.Single();
        Check(join.SpanNs == 2 && join.WorkNs == 3 && join.Decisions.All(d => d.Action == "host"), "group join");

        var chain = Plan.Create([.. Enumerable.Range(1, 256).Select(i => Op(i, i == 1 ? [] : [i - 1]))], 256);
        var linear = Optimizer.Analyze(chain, cost with { ForkNs = 10 }).Alternatives.Single();
        Check(linear.CriticalPath.Length == 256 && linear.SpanNs == 2560 &&
            linear.Decisions.Count(d => d.FuseInto != null) == 255, "deep chain and single-use fusion");
        var many = Plan.Create([.. Enumerable.Range(1, 5).Select(i => Op(i, [])),
            .. Enumerable.Range(1, 5).Select(i => Ordered(i + 5, [i]))], 1);
        var bounded = Optimizer.Analyze(many, cost);
        Check(!bounded.Complete && bounded.Alternatives.Length == Optimizer.AlternativeLimit, "bounded paths");

        CheckDataDags();
        foreach (var invalid in new[] { cost with { Workers = 0 }, cost with { ForkNs = -1 },
            cost with { SlotNs = new() { [4] = 1 } }, cost with { DefaultApplyNs = long.MaxValue } })
        {
            try { Optimizer.Analyze(pair, invalid); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Accepted an invalid cost profile.");
        }
    }

    // Compare event-based demand to a separate forward longest-path recurrence.
    private static void CheckDataDags()
    {
        var rng = new Random(1701);
        for (int trial = 0; trial < 100; trial++)
        {
            int size = rng.Next(2, 128);
            var ops = new List<Activity>();
            var costs = new Dictionary<int, long>();
            var ends = new long[size + 1];
            for (int i = 1; i <= size; i++)
            {
                var inputs = Enumerable.Range(0, i == 1 ? 0 : rng.Next(5)).Select(_ => rng.Next(1, i)).ToArray();
                ops.Add(Op(i, inputs));
                costs[i] = rng.Next(20);
                ends[i] = costs[i] + inputs.Select(x => ends[x]).DefaultIfEmpty().Max();
            }
            ops.Add(Op(size + 1, [], [.. costs.Keys]) with { Form = Form.Constant, Literal = 0 });
            var plan = Plan.Create([.. ops], size + 1);
            var report = Optimizer.Analyze(plan, new() { SlotNs = costs, ForkNs = 5 }).Alternatives.Single();
            Check(report.SpanNs == ends.Max() && report.WorkNs == costs.Values.Sum() &&
                report.CriticalPath.Sum(id => costs.GetValueOrDefault(id)) == report.SpanNs, "DAG path mismatch");
            foreach (var d in report.Decisions.Take(size))
            {
                Check(d.FinishNs == ends[d.Id], "DAG finish mismatch");
                if (d.Action == "fork")
                    Check(d.Peer is int peer && report.Decisions[peer - 1].StartNs == d.StartNs &&
                        d.CostNs > 5 && costs[peer] > 5, "fork without concurrent anchor");
            }
        }
    }
}
