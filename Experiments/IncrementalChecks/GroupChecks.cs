// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

internal static class GroupChecks
{
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Twice(int id, int input) => new(id, Form.Apply, "Twice", "int", [input], [], []);
    private static Activity Add(int id, int x, int y) => new(id, Form.Apply, "Add", "int", [x, y], [], []);

    private static void Check(bool ok, string claim)
    {
        if (!ok) throw new InvalidOperationException(claim);
    }

    public static object Test()
    {
        // Group (4,5) contains an internal dependency. Slot 6 consumes 4 alone,
        // while 10 only waits for its success. Group (7,8) and slot 9 are unrelated.
        var plan = Plan.Create([
            Arg(1), Arg(2), Arg(3), Twice(4, 1), Add(5, 4, 2), Twice(6, 4),
            Twice(7, 3), Add(8, 7, 3), Add(9, 3, 3), Twice(10, 1) with { After = [4] },
            new(11, Form.Select, "Select", "int", [1, 4, 9], [], [])
        ], 6);
        ImmutableArray<ImmutableArray<int>> groups = [[5, 4], [7, 8]];
        var runner = new IncrementalRunner<int>(plan, "int", groups);
        var history = new List<object>();
        var calls = new List<int>();
        int fault = 0;
        string revision = "1";

        void Record(int id)
        {
            calls.Add(id);
            if (id == fault) throw new InvalidDataException("injected");
        }

        ImmutableArray<IncrementalOperation<int>> Ops() => [
            new("Twice", revision, 1, (id, v) => { Record(id); return checked(2 * v[0]); }),
            new("Add", "1", 2, (id, v) => { Record(id); return checked(v[0] + v[1]); })
        ];
        ImmutableArray<int> all = [6, 4, 5, 4, 7, 9, 10];
        IncrementalResult<int> Run(string name, ImmutableArray<int> args, ImmutableArray<int> targets,
            int[] starts, int[] visible, int[] snapshot, string computation = "A")
        {
            calls.Clear();
            var r = runner.Run(computation, args, targets, Ops());
            int[] Events(string state) => [.. r.Trace.Where(e => e.State == state).Select(e => e.Id)];
            Check(calls.SequenceEqual(starts) && Events("start").SequenceEqual(starts), name + " callbacks");
            Check(r.Targets.Keys.Order().SequenceEqual(visible), name + " current targets");
            Check(r.Success == targets.All(r.Targets.ContainsKey), name + " validity");
            int[] pair = [.. new[] { 4, 5 }.Where(r.Published.ContainsKey).Select(id => r.Published[id])];
            Check(pair.SequenceEqual(snapshot), name + " torn publication");
            if (!r.Success)
                Check(!Events("published").Concat(Events("unchanged")).Any(i => i is 4 or 5), name + " false commit");
            history.Add(new { name, args, targets, computation, revision, fault, starts = calls.ToArray(),
                failed = Events("failed"), withheld = Events("withheld"), blocked = Events("blocked"),
                current = r.Targets.OrderBy(p => p.Key).ToDictionary(),
                published = r.Published.OrderBy(p => p.Key).ToDictionary() });
            return r;
        }

        fault = 5;
        var cold = Run("cold fault", [5, 1, 3], all, [4, 5, 7, 8, 9], [7, 9], []);
        Check(cold.Published[8] == 9 && cold.Targets[9] == 6, "Independent cold publication");
        fault = 0;
        var first = Run("cold recovery", [5, 1, 3], all, [4, 5, 6, 10], [4, 5, 6, 7, 9, 10], [10, 11]);
        fault = 5;
        var warm = Run("warm fault", [7, 2, 4], all, [4, 5, 7, 8, 9], [7, 9], [10, 11]);
        Check(warm.Published[6] == 20 && warm.Published[8] == 12 && warm.Targets[9] == 8, "Independent warm progress");
        fault = 0;
        Run("one requested member", [7, 2, 4], [4], [4, 5], [4], [14, 16]);
        var stable = Run("consumers recover", [7, 2, 4], all, [6, 10], [4, 5, 6, 7, 9, 10], [14, 16]);
        Check(first.Published[4] == 10 && stable.Targets[6] == 28, "Old snapshot changed");

        runner.Invalidate(5);
        fault = 5;
        var withheld = Run("cached peer withheld", [7, 2, 4], [4, 6], [5], [], [14, 16]);
        Check(withheld.Trace.Any(e => e is { Id: 4, State: "withheld" }), "Missing withheld hit");
        fault = 0;
        Run("retry invalidation", [7, 2, 4], [6], [5], [6], [14, 16]);
        revision = "2";
        Run("overflow", [7, int.MaxValue, 4], [5], [4, 5], [], [14, 16]);
        Run("revision retry", [7, 1, 4], [5], [4, 5], [5], [14, 15]);
        fault = 4;
        Run("fresh computation", [8, 1, 4], [5, 9], [4, 9], [9], [], "B");
        Run("untaken group", [0, 1, 4], [11], [], [11], [], "B");
        fault = 0;
        Run("selected recovery", [8, 1, 4], [11], [4, 5], [11], [16, 17], "B");

        void Reject(ImmutableArray<ImmutableArray<int>> bad)
        {
            try { _ = new IncrementalRunner<int>(plan, "int", bad); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid publication group accepted");
        }
        Reject(default);
        Reject([default]);
        Reject([[4]]);
        Reject([[4, 4]]);
        Reject([[4, 5], [5, 6]]);
        Reject([[4, 12]]);
        Reject([[1, 4]]);
        Reject([[4, 11]]);
        Reject([[4, 8], [5, 7]]); // Each group needs a value from the other.
        Reject([[4, 8], [7, 10]]); // The cycle crosses an After edge.

        // A failure in an earlier sibling must not let a later sibling publish.
        var siblings = new IncrementalRunner<int>(plan, "int", [[4, 7]]);
        fault = 4;
        var failed = siblings.Run("siblings", [1, 2, 3], [7, 4, 9], Ops());
        Check(failed.Published.Count == 1 && failed.Targets[9] == 6 &&
            failed.Trace.Any(e => e is { Id: 7, State: "withheld" }), "Later sibling leaked");
        // Group (6,10) depends on (4,5). Once the producer group commits,
        // a consumer fault only retries consumer work.
        var chain = new IncrementalRunner<int>(plan, "int", [[4, 5], [6, 10]]);
        fault = 10;
        var upstream = chain.Run("chain", [3, 2, 1], [6, 5], Ops());
        Check(upstream.Published.Count == 2 && upstream.Targets.Count == 1 && upstream.Targets[5] == 8,
            "Consumer failure affected committed upstream group");
        fault = 0;
        calls.Clear();
        var retry = chain.Run("chain", [3, 2, 1], [10, 6], Ops());
        Check(retry.Success && retry.Targets[6] == 12 && retry.Targets[10] == 6 && calls.SequenceEqual([6, 10]),
            "Consumer retry repeated producer work");
        return new { groups, history };
    }
}
