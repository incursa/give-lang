// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Verify;

internal static class ResourceChecks
{
    // These are reader limits for the wire representation, independent
    // of source nesting, host stack size or the number of loop visits.
    public static void Layouts()
    {
        static RecordLayout Depth(int n)
        {
            string shape = "Leaf.value.int";
            for (int i = 1; i < n; i++) shape = $"Layer{i}.child.({shape})";
            return RecordLayout.Parse("record." + shape);
        }
        static RecordLayout Width(int n) =>
            RecordLayout.Parse("record.Row" + string.Concat(Enumerable.Range(0, n).Select(i => $".f{i}.int")));

        foreach (int n in new[] { 1, 16, 17, 31, 32 })
        {
            var shape = Depth(n);
            That(shape.Depth == n && shape.Extended == (n > 16) && shape.Leaves.Length == 1 &&
                shape.LeafPath(0) == string.Concat(Enumerable.Repeat("child.", n - 1)) + "value", $"Depth {n}");
        }
        foreach (int n in new[] { 1, 64, 65, 255, 256, 257, 8192 })
        {
            var shape = Width(n);
            That(shape.Depth == 1 && shape.Extended == (n > 64) && shape.Leaves.Length == n &&
                shape.LeafPath(n - 1) == $"f{n - 1}", $"Width {n}");
        }
        for (int i = 0; i < 3; i++)
        {
            var depth = Throws<InvalidDataException>(() => Depth(33), "record depth");
            var duplicate = Throws<InvalidDataException>(() => RecordLayout.Parse(Width(8192).Descriptor + ".f0.int"),
                "duplicate field after a wide prefix");
            That(depth.Message.Contains("32 levels") && duplicate.Message.Contains("distinct typed record fields"),
                "Wrong layout limit");
            That(Depth(32).Depth == 32 && Width(257).Leaves.Length == 257, "A refusal affected the next read");
        }
    }

    public static void Memory()
    {
        // The two-slot entry scans seven UTF-8 bytes, produces seven and
        // publishes seven. Logical data charges are independent of CLR size.
        var body = Plan.Create([
            new(1, Form.Argument, "Parameter", "text", [], [], [], Literal: 0),
            new(2, Form.Apply, "Utf8", "bytes", [1], [], [])
        ], 2);
        var entry = Entry(new EntryPackage([new("Trial.main", body)], ["Trial.main"]));
        const string text = "A\u03a9\U0001F30D";
        byte[] expected = [65, 0xce, 0xa9, 0xf0, 0x9f, 0x8c, 0x8d];
        byte[] Run(CheckedWorkMeter meter) => (byte[])entry.RunChecked([text], default, null, meter);
        void Reject(CheckedWorkMeter meter, string resource, long limit, CheckedWork used)
        {
            var failure = Throws<CheckedWorkLimitException>(() => Run(meter), resource);
            That(failure.Resource == resource && failure.Limit == limit && meter.Used == used &&
                meter.OutputUsed == 0, $"Wrong debit or partial output on {resource} refusal: {meter.Used}");
        }

        for (int i = 0; i < 3; i++)
        {
            Reject(new(new(1, 0, 14)), "slot", 1, default);
            Reject(new(new(2, 0, 6)), "data byte", 6, new(2, 0, 0));
            Reject(new(new(2, 0, 13)), "data byte", 13, new(2, 0, 7));
            Reject(new(new(2, 0, 14), 6), "output byte", 6, new(2, 0, 14));
            Reject(new(new(2, 0, 14), 7, 6), "result payload byte", 6, new(2, 0, 14));
            var exact = new CheckedWorkMeter(new(2, 0, 14), 7, 7);
            That(Run(exact).SequenceEqual(expected) && exact.Used == exact.Limit &&
                exact.DataPeak == 14 && exact.OutputUsed == 7, "Incorrect exact UTF-8 budget");
        }

        var full = new CheckedWorkMeter(new(long.MaxValue, long.MaxValue, long.MaxValue));
        full.Charge(full.Limit);
        Throws<CheckedWorkLimitException>(() => full.Charge(new(1, 0, 0)), "overflowing slot debit");
        Throws<CheckedWorkLimitException>(() => full.Charge(new(0, 1, 0)), "overflowing visit debit");
        Throws<CheckedWorkLimitException>(() => full.Charge(new(0, 0, 1)), "overflowing byte debit");
        That(full.Used == full.Limit, "Quota arithmetic wrapped");
    }

    public static void Calls()
    {
        var id = new NamedPlan("Trial.Id", Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)
        ], 1));
        var body = Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Apply, "call.Trial.Id", "int", [1], [], []),
            new(3, Form.Apply, "call.Trial.Id", "int", [2], [], []),
            new(4, Form.Apply, "call.Trial.Id", "int", [3], [], []),
            new(5, Form.Apply, "Add", "int", [4, 4], [], []),
            new(6, Form.Apply, "Recover", "int", [5, 1], [], []),
            new(7, Form.Select, "Select", "int", [1, 6, 1], [], [])
        ], 7);
        var model = new EntryPackage([new("Trial.main", body), id], ["Trial.main"]);
        var linked = EntryPackage.Read(model.Write()).Link(["Trial.main"], [])["Trial.main"];
        foreach (int limit in new[] { 0, 2, 3, 4 })
        {
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"), null, 0, limit);
            foreach (bool prepared in new[] { false, true })
            for (int i = 0; i < 3; i++)
            {
                object Run(int n) => prepared ? runner.Run([n]) : runner.RunChecked([n]);
                That(Run(0) is 0, "A dormant call spent the quota");
                if (limit < 3)
                {
                    var error = Throws<EntryCallLimitException>(() => Run(7), $"call limit {limit}");
                    That(error.Message.Contains($"attempted call {limit + 1},"), "Wrong call frontier");
                }
                else That(Run(7) is 14 && Run(int.MaxValue) is int.MaxValue, "Shared call or recovery changed");
            }
        }
    }

    private delegate object Execute(int n, CancellationToken token, IterationOptions options);

    public static void Visits()
    {
        const string source = """
            int main(int n) {
                var sum = 0;
                for (var i = 0; i < n; i++) { sum = sum + i + 1; }
                for (var j = 0; j < 2; j++) { sum = sum + 1; }
                return Recover(sum, -1);
            }
            """;
        var scalar = Scalar(source);
        var entry = Entry("public " + source);
        Execute[] runs = [
            (n, t, q) => ScalarRunner.RunChecked(scalar, n, t, q),
            (n, t, q) => ScalarRunner.Run(scalar, n, t, q),
            (n, t, q) => entry.RunChecked([n], t, q),
            (n, t, q) => entry.Run([n], t, q)
        ];
        foreach (var run in runs)
        {
            foreach (bool trace in new[] { false, true })
            foreach (int budget in new[] { 0, 2, 3, 4, 5, 6, 4, 5 })
            {
                var events = new List<IterationEvent>();
                var options = new IterationOptions(budget, trace ? events.Add : null);
                if (budget < 5)
                {
                    var failure = Throws<IterationLimitException>(() => run(3, default, options), $"visit {budget}");
                    That(failure.Limit == budget, "Recovery masked the host limit");
                }
                else That(run(3, default, options) is 8, "Wrong total at the exact budget");
                if (trace)
                {
                    var closed = events.Where(e => e.Phase == IterationPhase.Close).Select(e => e.Visits);
                    int[] expected = budget < 3 ? [budget] : [3, Math.Min(2, budget - 3)];
                    That(closed.SequenceEqual(expected) &&
                        events.Count(e => e.Phase == IterationPhase.Visit) == Math.Min(5, budget),
                        $"Bad cleanup at limit {budget}: {string.Join(", ", events)}");
                }
            }

            using var stop = new CancellationTokenSource();
            var visits = new List<IterationEvent>();
            var canceled = Throws<OperationCanceledException>(() => run(3, stop.Token, new(5, e =>
            {
                visits.Add(e);
                if (e is { Phase: IterationPhase.Visit, Visits: 2 }) stop.Cancel();
            })), "mid-visit cancellation");
            That(canceled.CancellationToken == stop.Token && visits is [
                { Phase: IterationPhase.Open }, { Phase: IterationPhase.Visit, Visits: 1 },
                { Phase: IterationPhase.Visit, Visits: 2 }, { Phase: IterationPhase.Close, Visits: 2 }],
                "Cancellation identity or admitted prefix changed");
            var hostFault = new DivideByZeroException("observer");
            var observed = Throws<DivideByZeroException>(() => run(3, default, new(5, e =>
            {
                if (e.Phase == IterationPhase.Visit) throw hostFault;
            })), "observer fault swallowed by Recover");
            That(ReferenceEquals(hostFault, observed) && run(0, default, new(2)) is 2,
                "Host exception or subsequent request changed");
        }
    }
}
