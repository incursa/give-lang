// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

/// <summary>Compare a repeated invoice calculation with fresh, widened arithmetic.
/// Slot 4 is the subtotal, 5 tax, 6 subtotal plus tax and 7 the amount including shipping.</summary>
internal static class InvoiceChecks
{
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);

    private static void Check(bool ok, string claim)
    {
        if (!ok) throw new InvalidOperationException(claim);
    }

    private static void Reject(Action invoke)
    {
        try { invoke(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid request accepted");
    }

    public static object Test()
    {
        var plan = Plan.Create([Arg(1), Arg(2), Arg(3), Op(4, "Product", 1, 2), Op(5, "Tax", 4),
            Op(6, "Add", 4, 5), Op(7, "Add", 6, 3)], 7);
        var runner = new IncrementalRunner<int>(plan, "int");
        List<object> history = [];
        string computation = "invoice/1", revision = "ten-percent/1";
        int units = 10, price = 20, shipping = 5, divisor = 10;
        bool unavailable = false;
        List<int> calls = [];

        IncrementalOperation<int> Bind(string name, string version, int arity, Func<ImmutableArray<int>, int> op) =>
            new(name, version, arity, (id, args) => { calls.Add(id); return op(args); });

        ImmutableArray<IncrementalOperation<int>> Operations() => [
            Bind("Product", "checked/1", 2, a => checked(a[0] * a[1])),
            Bind("Tax", revision, 1, a => unavailable ? throw new InvalidDataException("injected") : a[0] / divisor),
            Bind("Add", "checked/1", 2, a => checked(a[0] + a[1]))
        ];

        void Run(string name, int[] targets, int[] starts, int[] failed, int[] blocked, int? invalidate = null)
        {
            calls.Clear();
            if (invalidate.HasValue) runner.Invalidate(invalidate.Value);
            var build = runner.Run(computation, [units, price, shipping], [.. targets], Operations());
            int[] Slots(string state) => [.. build.Trace.Where(v => v.State == state).Select(v => v.Id)];
            Check(calls.SequenceEqual(starts) && Slots("start").SequenceEqual(starts), $"{name} callbacks");
            Check(Slots("failed").SequenceEqual(failed) && Slots("blocked").SequenceEqual(blocked), $"{name} failures");
            Check(build.Success == (failed.Length == 0), $"{name} success");

            // Independent oracle ignores cache state, revision tags, traversal order and stored publications.
            long subtotal = (long)units * price;
            long tax = subtotal / divisor;
            long[] fresh = [0, units, price, shipping, subtotal, tax, subtotal + tax, subtotal + tax + shipping];
            foreach (int id in targets.Distinct())
            {
                bool valid = subtotal <= int.MaxValue && fresh[id] <= int.MaxValue && !(unavailable && id >= 5);
                bool present = build.Targets.TryGetValue(id, out int actual);
                Check(present == valid && (!present || actual == fresh[id]), $"{name} target {id}");
            }
            Check(build.Targets.Keys.All(targets.Contains), $"{name} unrequested result");
            history.Add(new { name, computation, revision, divisor, unavailable, invalidate, units, price, shipping,
                targets, starts = calls.ToArray(),
                failed = Slots("failed"), blocked = Slots("blocked"), skipped = Slots("skipped"),
                unchanged = Slots("unchanged"), results = build.Targets.OrderBy(kv => kv.Key).ToDictionary() });
        }

        Run("subtotal only", [4], [4], [], []);
        Run("coalesced requests", [5, 7, 5, 6], [5, 6, 7], [], []);
        shipping = 9;
        Run("dormant edit", [5], [], [], []);
        Run("shipping requested", [7], [7], [], []);
        revision = "ten-percent/2";
        Run("same tax, new implementation", [7], [5], [], []);
        revision = "five-percent/1";
        divisor = 20;
        Run("rate change", [7, 5], [5, 6, 7], [], []);
        Run("revalidate subtotal", [7], [4], [], [], invalidate: 4);
        unavailable = true;
        Run("tax failure", [7, 4, 5], [5], [5], [6, 7], invalidate: 5);
        unavailable = false;
        Run("retry", [4, 7], [5], [], []);
        shipping = int.MaxValue;
        Run("shipping overflow", [7, 5], [7], [7], []);
        shipping = 9;
        Run("restore last successful tuple", [7], [], [], []);
        computation = "invoice/2";
        Run("new computation", [7], [4, 5, 6, 7], [], []);
        units = int.MaxValue;
        Run("product overflow", [5, 7], [4], [4], [5, 6, 7]);
        units = 10;

        // A rejected request must not evict the current computation, even if its revision differs.
        var ops = Operations();
        Reject(() => runner.Run("bad", [1, 2, 3], [4], ops.RemoveAt(2)));
        Reject(() => runner.Run("bad", [1, 2, 3], [7], ops.Add(ops[0])));
        Reject(() => runner.Run("bad", [1, 2, 3], [7], ops.SetItem(1, ops[1] with { Revision = "" })));
        Reject(() => runner.Run("", [1, 2, 3], [7], ops));
        Reject(() => runner.Run("bad", [1, 2, 3], [7, 8], ops));
        Reject(() => runner.Run("bad", [1, 2, 3], [], ops));
        Reject(() => runner.Invalidate(1));
        Run("preflight preserves cache", [7], [], [], []);
        var pending = Plan.Create([new(1, Form.Argument, "Parameter", "future", [], [], [], Literal: 0)], 1);
        Reject(() => new IncrementalRunner<Task<int>>(pending, "future"));
        Reject(() => new IncrementalRunner<ValueTask<int>>(pending, "future"));
        TestChoice();
        return new { history };
    }

    private static void TestChoice()
    {
        var plan = Plan.Create([Arg(1), new(2, Form.Constant, "Const", "int", [], [], [], Literal: 9),
            Op(3, "Fail"), new(4, Form.Select, "Select", "int", [1, 2, 3], [], []),
            Op(5, "Copy", 4) with { After = [3] }], 4);
        var runner = new IncrementalRunner<int>(plan, "int");
        ImmutableArray<IncrementalOperation<int>> ops = [
            new("Fail", "1", 0, (_, _) => throw new InvalidDataException("fault")),
            new("Copy", "1", 1, (_, args) => args[0])
        ];
        var selected = runner.Run("1", [-1], [4], ops);
        Check(selected.Trace.IsEmpty && selected.Targets[4] == 9, "Dormant failure ran");
        var forced = runner.Run("1", [-1], [4, 5], ops);
        Check(!forced.Success && forced.Targets[4] == 9 && !forced.Targets.ContainsKey(5) &&
              forced.Trace[^1].State == "blocked", "After lost its prerequisite");
        Check(runner.Run("1", [0], [4], ops).Targets.IsEmpty, "Selected failure produced a result");
    }
}
