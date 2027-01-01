// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void SharedDay(string file, string text, ScalarPlan source, ScalarPlan plan,
        Func<string, ScalarPlan> link, int? fixedCap = byte.MaxValue)
    {
        byte[] am = [0, 3, 0, 3, 8, 7], pm = [0, 2, 3, 9, 8, 7];
        PublishedRecord Request(int limit, byte[] first, byte[] second, int cost = 30, int rides = 3, int cap = 5)
        {
            var day = Limited(limit, first, second, cost, rides);
            return fixedCap.HasValue ? day : WithCap(day, cap);
        }
        var mixed = Request(50, am, pm);
        bool named = plan.Body.Steps.Any(s => s.Activity.Name == "Div");
        var sites = plan.Body.Steps.Select(s => s.Activity)
            .Where(a => a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal)).ToArray();
        Check(sites.Length == 2 && sites[1].Inputs[1] == sites[0].Id && !sites[1].Guards.IsEmpty,
            "expected guarded second cursor seeded by the first");
        // Read the settled state of the first loop in the full program.
        // The third evening item is visited to test exhaustion, never priced.
        var trace = ScalarRunner.TraceChecked(plan, mixed);
        string[] Values(string operation) => trace.Events.Where(e => e.Phase == "value" && e.Operation == operation)
            .Select(e => e.Value).ToArray();
        Check(!trace.Truncated && trace.Failure == null && Values("Mul") is ["30", "30", "20"] &&
            Values("Add") is ["30", "50"] && Values(sites[0].Name) is ["30"] &&
            Values(sites[1].Name) is ["50"], "shared price and acceptance order");
        int morning = int.Parse(Values(sites[0].Name).Single(), System.Globalization.CultureInfo.InvariantCulture);
        SpendingObserver(plan, mixed, 50, [4, 3]);
        SharedCancellation(plan, mixed);

        int pairs = 0;
        void Compare(ScalarPlan program, int limit, byte[] first, byte[] second, int cost, int rides,
            bool show = false, int cap = 5)
        {
            int maxItem = fixedCap ?? cap;
            BudgetWork[] work = [new(), new()];
            object expected = Outcome(() =>
            {
                int spent = work[0].Sum(first, cost, rides, limit, maxItem: maxItem);
                return spent >= limit ? spent : work[1].Sum(second, cost, rides, limit, spent, maxItem);
            });
            string context = $"{file} {cost}/{rides} limit {limit} cap {maxItem} lengths {first.Length}/{second.Length}";
            var input = Request(limit, first, second, cost, rides, cap);
            var ordinary = new LoopMeasurement(false) { Parent = new(program.Body.Steps.Length + 1) };
            var session = new IterationSession(default, null) { Loops = ordinary };
            var baseline = Outcome(() => ScalarRunner.RunWithProof(program, input, null, session));
            Check(expected.Equals(baseline) && expected.Equals(Outcome(() => ScalarRunner.RunChecked(program, input))),
                context + " independent reference");
            int demands = work.Sum(w => w.Demands);
            int attempts = Math.Min(1, demands);
            int ordinaryDivs = named ? attempts : work.Count(w => w.Demands > 0);
            Check(Rates(program, ordinary).Runs == ordinaryDivs, context + " ordinary division count");
            // Negative ceilings exclude every item. The proof conservatively
            // keeps the byte range when the comparison would be impossible.
            int upper = maxItem is >= 0 and <= 255 ? maxItem : 255;
            long max = upper * Math.Abs((long)cost) * (first.Length + second.Length);
            // Independent oracle for the two fixture shapes. Round the
            // overall magnitude up, never round the rate down first.
            long divisor = Math.Abs((long)rides);
            long ceiling = divisor == 0 ? long.MaxValue : (max + divisor - 1) / divisor;
            foreach (int workers in new[] { 1, 2 })
            {
                bool split = workers == 2 && first.Length > 0 && second.Length > 0 &&
                    !(cost == int.MinValue && rides == -1) && ceiling < limit && ceiling + limit <= int.MaxValue;
                int owner = Environment.CurrentManagedThreadId;
                int opened = 0, closed = 0;
                var evidence = new PairEvidence((lane, e) =>
                {
                    if (split)
                    {
                        Check(e.Step == Iteration.StepName(sites[lane].Name), context + " wrong independent cursor");
                        if (e.Phase == IterationPhase.Open) Interlocked.Increment(ref opened);
                        if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closed);
                        return;
                    }
                    Check(lane == 0 && owner == Environment.CurrentManagedThreadId &&
                        closed < 2 && e.Step == Iteration.StepName(sites[closed].Name), context + " cursor order");
                    if (e.Phase == IterationPhase.Open) Check(opened++ == closed, context + " overlapping spends");
                    if (e.Phase == IterationPhase.Close)
                        Check(e.Visits == work[closed++].Visits, context + " stopping visit");
                });
                var actual = Outcome(() => ScalarRunner.RunPairChecked(program, input, workers, evidence));
                Check(actual.Equals(expected) && evidence.StateEdge == (sites[0].Id, sites[1].Id) &&
                    (evidence.InlineReason == null) == split && opened == closed && closed == work.Count(w => w.Opened) &&
                    evidence.DeltaBound == (split ? new DeltaLimit(max, divisor) : null) && evidence.Lanes[1].ByCaller.Count == (split ? 1 : 0),
                    $"{context} got {actual}, {evidence.InlineReason}");
                int priced = 0, accepted = 0;
                for (int i = 0; i < 2; i++)
                {
                    var lane = evidence.Lanes[split ? i : 0];
                    int id = sites[i].Id;
                    var w = work[i];
                    Check(lane.ByCaller.TryGetValue(id, out var counts) == w.Opened &&
                        ordinary.ByCaller.ContainsKey(id) == w.Opened, context + " unexpected cursor");
                    if (counts == null) continue;
                    CompareCounts(id, ordinary.ByCaller[id], counts);
                    var step = Step(program, id);
                    int Runs(string op) => counts.Executions[step.Steps.Single(s => s.Activity.Name == op).Activity.Id];
                    Check(counts.Visits == w.Visits && Runs("Mul") == w.Prices &&
                        Runs("Sub") == w.Differences && Runs("Add") == w.Additions, context + " pricing");
                    priced += Runs("Mul");
                    accepted += Runs("Add");
                }
                var rates = PairRates(program, evidence);
                int cross = split ? work.Count(w => w.Demands > 0) - attempts : ordinaryDivs - attempts;
                Check(rates == (attempts, demands - attempts, cross), context + " division accounting");
                if (split) pairs++;
                if (show)
                {
                    int visits = evidence.Lanes.SelectMany(l => l.ByCaller.Values).Sum(c => c.Visits);
                    Console.WriteLine($"  {file}, ceiling {workers}, {evidence.InlineReason}, one lane, " +
                        $"morning {morning}, evening {(int)actual - morning}, total {actual}");
                    Console.WriteLine($"    {visits} visits, {priced} priced, {accepted} accepted, " +
                        $"{priced - accepted} rejected, {visits - priced} unpriced, {first.Length + second.Length - visits} unvisited, " +
                        $"divisions {ordinaryDivs} ordinary -> {rates.Runs}, {rates.Hits} hits ({rates.Cross} across steps)");
                }
            }
        }

        Compare(source, 50, am, pm, 30, 3, show: true);
        Compare(plan, 50, am, pm, 30, 3);
        // Same final value, different purchases. Reversing the order can
        // also change the value even with the same tariff and two lists.
        Compare(plan, 50, pm, am, 30, 3);
        Check((int)ScalarRunner.RunChecked(plan, Request(50, [3, 3, 1], [4, 2])) == 30 &&
            (int)ScalarRunner.RunChecked(plan, Request(50, [4, 2], [3, 3, 1])) == 40, "morning priority");
        Compare(plan, 2_100_000_000, [254, 1], [20, 1], 8_000_000, 1);
        Compare(plan, 10_000_000, [1], [254], 10_000_000, 1);
        Compare(plan, 10_000_001, [1], [254], 10_000_000, 1);
        Compare(plan, int.MaxValue, [1], [1], -1, 1);

        (byte[] Am, byte[] Pm)[] lists =
        [
            ([], []), ([0, 255, 9], [0]), ([], [2, 3]), ([3, 3, 1], [4, 2]), ([4, 2], [3, 3, 1]),
            (am, pm), ([5, 254], [254]), ([1, 254], [1, 1]), ([1], [1, 254])
        ];
        if (fixedCap == null)
        {
            RuntimeBudget(text, source, plan, link, am, pm, named);
            pairs = 0;
            int comparisons = 0;
            byte[] six = [6, 6, 6, 6, 6, 6];
            foreach (var (a, b) in lists.Append((six, six)))
            foreach (int cap in new[] { int.MinValue, -5, 0, 1, 5, 6, 254, 255, int.MaxValue })
            foreach (int limit in new[] { 601, 721, int.MaxValue - 600 })
            foreach (var (cost, rides) in new[] { (30, 3), (30, -3), (-31, -7), (30, 0),
                (int.MinValue, -1), (int.MaxValue, int.MinValue), (10_000_000, 1) })
            {
                Compare(plan, limit, a, b, cost, rides, cap: cap);
                comparisons += 2;
            }
            Console.WriteLine($"    {comparisons} runtime comparisons on reopened pin, {pairs} admitted pairs");
            return;
        }
        if (fixedCap != byte.MaxValue)
        {
            FilteredBudget(text, source, plan, link, am, pm, named);
            pairs = 0;
            int comparisons = 0;
            foreach (var (a, b) in lists.Concat(new (byte[], byte[])[]
                { ([0, 255, 2], [6, 7, 0]), ([6, 5, 1], [5, 6, 255, 3]), ([255, 1], [0, 5, 4, 6]) }))
            foreach (int limit in new[] { -1, 0, 50, 600, 601, 30_601, int.MaxValue - 600, int.MaxValue - 599, int.MaxValue })
            foreach (var (cost, rides) in new[] { (30, 3), (-30, 3), (30, -3), (-31, -7), (30, 0), (0, 3),
                (int.MinValue, -1), (int.MaxValue, 1), (int.MaxValue, int.MinValue), (10_000_000, 1) })
            {
                Compare(plan, limit, a, b, cost, rides);
                comparisons += 2;
            }
            Console.WriteLine($"    {comparisons} filtered comparisons on reopened pin, {pairs} admitted pairs");
            return;
        }
        RoomyBudget(text, source, plan, link, am, pm, named);
        foreach (int cost in new[] { 30, -30 })
        foreach (int limit in new[] { 91_800, 91_801, int.MaxValue - 91_800, int.MaxValue - 91_799 })
            Compare(plan, limit, am, pm, cost, 3);
        foreach (int cost in new[] { -30, 30 })
        foreach (int rides in new[] { -3, 3 })
        foreach (int limit in new[] { 30_600, 30_601, int.MaxValue - 30_600, int.MaxValue - 30_599 })
            Compare(plan, limit, am, pm, cost, rides);
        // 510 * 31 / 7 is strictly between 2258 and 2259.
        foreach (int rides in new[] { -7, 7 })
        foreach (int limit in new[] { 2259, 2260, int.MaxValue - 2259, int.MaxValue - 2258 })
            Compare(plan, limit, [1], [2], 31, rides);
        foreach (var (cost, rides) in new[] { (int.MinValue, int.MinValue), (int.MaxValue, int.MinValue),
            (int.MaxValue, int.MaxValue), (int.MinValue, 1), (int.MinValue, -1), (0, 3), (30, 0) })
        {
            Compare(plan, 30_601, am, pm, cost, rides);
            Compare(plan, 30_601, [0, 255, 4], [255, 2], cost, rides);
        }
        Compare(plan, 100_000, [0, 255, 99], [255, 254], 30, 0);
        Compare(plan, 100_000, [0, 255], [1], 30, 0);
        Compare(plan, 100_000, [0, 255], [1], 0, 3);
        // Every potential price fits, but the bound for the full
        // lengths exceeds UInt32 even with both lists stopped at once.
        Compare(plan, 100_000, [255, 1, 1], [255, 2, 2], 8_000_000, 1);
        Compare(plan, 100_000, [0, 255], [0, 255], int.MaxValue, 1);
        Compare(plan, 100_000, [0, 255], [2], int.MaxValue, 1);
        Compare(plan, 100_000, [1], [254], int.MinValue, -1);
        Compare(plan, int.MaxValue, [1], [1], -1, 1);
        int cases = 0;
        pairs = 0;
        foreach (var (a, b) in lists)
        foreach (int limit in new[] { -1, 0, 30, 50, 30_600, 30_601, 100_000, 10_000_001, int.MaxValue })
        foreach (var (cost, rides) in new[] { (30, 3), (30, 2), (30, 0), (-1, 1), (int.MinValue, -1),
            (10_000_000, 1), (int.MaxValue, 1), (30, -3), (-31, -7), (1, 7) })
        {
            Compare(plan, limit, a, b, cost, rides);
            cases += 2;
        }
        Console.WriteLine($"    {cases} shared budget comparisons on reopened pin, {pairs} admitted pairs");
        // Resetting the state leaves a control dependency alone. A guard
        // is insufficient evidence for either a state handoff or overlap.
        var reset = link(text.Replace("foreach (var quantity in day.evening)",
            "spent = 0; foreach (var quantity in day.evening)"));
        var control = new PairEvidence();
        Check((int)ScalarRunner.RunPairChecked(reset, mixed, 2, control) == 50 &&
            control.StateEdge == null && control.InlineReason != null &&
            control.Lanes[0].ByCaller.Count == 2 && Rates(reset, control.Lanes[0]).Cross == 0,
            "guard-only dependency");
        if (!named) SharedFields(text, link);
    }

    private static (int Runs, int Hits, int Cross) Rates(ScalarPlan plan, LoopMeasurement lane)
    {
        int runs = 0, hits = 0, cross = 0;
        void Count(Plan body, PrimitiveCounts counts)
        {
            foreach (var row in body.Steps)
                if (row.Activity is { Name: "Div", Id: var i })
                {
                    runs += counts.Executions[i];
                    hits += counts.Hits[i];
                    cross += counts.PairHits[i];
                }
        }
        Count(plan.Body, lane.Parent!);
        foreach (var (site, counts) in lane.ByCaller) Count(Step(plan, site), counts);
        return (runs, hits, cross);
    }

    private static void SharedCancellation(ScalarPlan plan, PublishedRecord mixed)
    {
        foreach (int visit in new[] { 1, 3, 6, 7 })
        {
            using var stop = new CancellationTokenSource();
            int seen = 0, opened = 0, closed = 0;
            var probe = new PairEvidence((_, e) =>
            {
                if (e.Phase == IterationPhase.Open) opened++;
                if (e.Phase == IterationPhase.Close) closed++;
                if (e.Phase == IterationPhase.Visit && ++seen == visit) stop.Cancel();
            });
            try
            {
                ScalarRunner.RunPairChecked(plan, mixed, 2, probe, stop.Token);
                throw new Exception("missed shared budget cancellation");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
            Check(seen == visit && opened == closed && opened == (visit <= 4 ? 1 : 2) &&
                Rates(plan, probe.Lanes[0]).Runs == (visit == 1 ? 0 : 1), "shared stop and drain");
        }
    }

    private static void SharedFields(string text, Func<string, ScalarPlan> link)
    {
        int start = text.IndexOf("foreach (var quantity in day.evening)", StringComparison.Ordinal);
        var plan = link(text[..start].Replace("int rides;", "int rides; int other;") +
            text[start..].Replace("day.rides", "day.other"));
        void Verify(PublishedRecord input, int other, object expected, int opened)
        {
            input = input with { Fields = new Dictionary<string, object>(input.Fields) { ["other"] = other } };
            var probe = new PairEvidence();
            Check(Outcome(() => ScalarRunner.RunChecked(plan, input)).Equals(expected) &&
                Outcome(() => ScalarRunner.RunPairChecked(plan, input, 2, probe)).Equals(expected) &&
                probe.StateEdge != null && probe.Lanes[0].ByCaller.Count == opened &&
                Rates(plan, probe.Lanes[0]) == (opened, 0, 0), "distinct guarded denominator");
        }
        var mixed = Limited(50, [1], [2]);
        Verify(mixed, 3, 30, 2);
        Verify(mixed, 2, 40, 2);
        Verify(mixed, 0, DivisionByZero, 2);
        Verify(Limited(50, [5], [2]), 0, 50, 1);
        Verify(Limited(50, [2], [1], int.MaxValue, 1), 0, Overflow, 1);
        Verify(Limited(50, [1], [2], int.MaxValue, 0), 1, DivisionByZero, 1);

        // Each shift has one item, hence one distinct division. Equal
        // numeric scales can simplify the proof but cannot merge the sites.
        void Split(int cost, int rides, int other, int limit, int total, DeltaLimit bound)
        {
            var day = Limited(limit, [1], [2], cost, rides);
            day = day with { Fields = new Dictionary<string, object>(day.Fields) { ["other"] = other } };
            var seen = Gated("distinct divisors", plan, day, 2, total, rates: false, meet: 1);
            Check(seen.DeltaBound == bound && PairRates(plan, seen) == (2, 0, 0), "distinct rate identity");
        }
        Split(30, 3, 3, 5101, 30, new(15_300, 3));
        Verify(Limited(6375, [1], [2]), 2, 40, 2);
        Split(30, 3, 2, 6376, 40, new(38_250, 6));
        // The weighted numerator and the scaled capacity exceed Int64.
        const long high = 1L << 31;
        Split(int.MaxValue, int.MaxValue, int.MinValue, 511, 1,
            new((Int128)255 * int.MaxValue * (high + int.MaxValue), high * int.MaxValue));
    }
}
