// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static class LoopChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static PublishedRecord Day(int cost, int rides, params byte[] quantities) =>
        new("Day", new Dictionary<string, object> { ["cost"] = cost, ["rides"] = rides, ["quantities"] = quantities });

    internal static void Run()
    {
        string Load(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fares", name));
        var source = GiveModule.Create("Transit", [new SourceText(Load("Tariff.gv"), "Tariff.gv")]);
        var bytes = source.Write();
        string pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var pinned = GiveModule.Read(bytes, pin);
        var day = Load("Day.gv");

        ScalarPlan Link(string text, GiveModule library)
        {
            var syntax = SyntaxTree.ParseGiveText(new SourceText(text, "Day.gv"));
            var model = library.Link(syntax).Plan();
            return model.Scalar ?? throw new Exception(string.Join(", ", model.Diagnostics));
        }

        var plan = Link(day, source);
        var saved = Link(day, pinned);
        Check(plan.Write() == saved.Write(), "source and pin");
        var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(saved.Write()));
        Console.WriteLine($"Transit {pin}");
        Console.WriteLine("case                  result           visits    baseline    executed    hits   skipped   eligible   operation");
        Fares(plan, "editable");
        Fares(reopened, "pinned");

        const string fare = "Fare(day.cost, day.rides, quantity)";
        ScalarPlan Variant(string expr) => Link(day.Replace(fare, expr), pinned);
        Compare("varying divisor", Variant("Fare(day.cost, quantity, quantity)"), Day(30, 3, 2, 2, 5),
            90, 3, "Div", false, 3, 0);
        Compare("changing state", Variant("Fare(day.cost, day.rides + total, quantity)"), Day(30, 3, 2, 4),
            24, 2, "Div", false, 2, 0);
        var composed = Variant("Fare(day.cost + 6, day.rides, quantity)");
        Compare("adjusted cost", composed, Day(30, 3, 0, 2, 4), 72, 3, "Add", true, 1, 1);
        Compare("adjusted rate", composed, Day(30, 3, 0, 2, 4), 72, 3, "Div", true, 1, 1);
        // The last state has two lazy fields. Selecting the count can leave
        // every charge dormant even though positive quantities were visited.
        var split = Link(day.Replace("var total = 0;", "var total = 0; var count = 0;")
            .Replace("total = total +", "count = count + 1; total = total +")
            .Replace("return total;", "return if (day.rides == 0) { count } else { total };"), pinned);
        Check(split.UsesBlocks, "expected projected state");
        Compare("count alone", split, Day(30, 0, 2, 0, 4), 2, 3, "Div", true, 0, 0);
        Compare("projected total", split, Day(30, 3, 2, 0, 4), 60, 3, "Div", true, 1, 1);
        var gate = Link(day.Replace("if (quantity == 0)", "if (day.rides == 0) { continue; } if (quantity == 0)"), source);
        Compare("invariant test", gate, Day(30, 0, 1, 2, 3), 0, 3, "Same", true, 1, 2);
        var catchFare = Variant($"Recover({fare}, 7)");
        Compare("retry after fault", catchFare, Day(30, 0, 2, 0, 4), 14, 3, "Div", true, 2, 0);
        Compare("late fault", catchFare, Day(int.MaxValue, 1, 2, 3), 14, 2, "Div", true, 1, 1);
        Compare("contract", Variant($"Require(quantity < 5, {fare})"), Day(30, 3, 2, 6), Contract,
            2, "Div", true, 1, 0);
        var serial = day.Replace("        total = total + " + fare + ";", """
                    serial beforeCharge {
                        var due = 1 / (quantity - 4);
                        total = total + Fare(day.cost, day.rides, quantity);
                    }
            """);
        var ordered = Link(serial, source);
        Check(ordered.UsesBlocks && ordered.Functions.Values.Single().Steps.Any(s =>
            s.Activity.Name == "Div" && !s.Activity.After.IsEmpty), "serial control lost its prerequisite");
        Compare("serial warm", ordered, Day(30, 3, 2, 3, 4), DivisionByZero, 3, "Div", true, 1, 1);
        Compare("serial precedence", ordered, Day(int.MinValue, -1, 4), DivisionByZero, 1, "Div", true, 0, 0);
        Compare("opposite order", Variant(fare + " + 1 / (quantity - 4)"), Day(int.MinValue, -1, 4),
            Overflow, 1, "Div", true, 1, 0);
        // A failure caught inside the loop can change the successful value
        // even when the outer numeric input has never changed.
        Compare("recovered value", Variant("Recover(Require(quantity < 3, day.cost), 6) / day.rides"),
            Day(30, 3, 2, 3, 2), 22, 3, "Div", false, 3, 0);
        Matrix(reopened);
        CheckLifetimes(plan);
        Other();
    }

    private static void Fares(ScalarPlan p, string route)
    {
        Compare(route, p, Day(30, 3, 0, 2, 4), 60, 3, "Div", true, 1, 1);
        Compare("empty", p, Day(30, 0), 0, 0, "Div", true, 0, 0);
        Compare("all skipped", p, Day(30, 0, 0, 0), 0, 2, "Div", true, 0, 0);
        Compare("early stop", p, Day(30, 0, 0, 255, 4), 0, 2, "Div", true, 0, 0);
        Compare("skip after hit", p, Day(30, 3, 2, 4, 0, 255, 9), 60, 4, "Div", true, 1, 1);
        Compare("zero on demand", p, Day(30, 0, 0, 2, 4), DivisionByZero, 2, "Div", true, 1, 0);
        Compare("changed", p, Day(30, 2, 2, 4), 90, 2, "Div", true, 1, 1);
        Compare("fresh again", p, Day(30, 3, 2), 20, 1, "Div", true, 1, 0);
        Compare("varying quantity", p, Day(30, 3, 0, 2, 4), 60, 3, "Mul", false, 2, 0);
    }

    private static object Outcome(Func<object> run)
    {
        try { return run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { return kind; }
    }

    private static void Compare(string name, ScalarPlan plan, object input, object expected, int visits,
        string operation, bool eligible, int executions, int hits)
    {
        var call = plan.Body.Steps.Select(s => s.Activity).Single(a => Iteration.StepName(a.Name) != null);
        var step = plan.Functions[Iteration.StepName(call.Name)!];
        var result = Outcome(() => ScalarRunner.RunChecked(plan, input));
        Check(result.Equals(expected), name + " checked");
        Check(Outcome(() => ScalarRunner.Run(plan, input)).Equals(expected), name + " prepared");
        foreach (bool checkAll in new[] { true, false })
        {
            var original = new LoopMeasurement(baseline: true);
            var automatic = new LoopMeasurement(baseline: false);
            var a = ScalarRunner.MeasureLoops(plan, input, original, checkAll);
            var b = ScalarRunner.MeasureLoops(plan, input, automatic, checkAll);
            Check(!a.Truncated && !b.Truncated && a.Failure == b.Failure && JsonSerializer.Serialize(a.Events) == JsonSerializer.Serialize(b.Events)
                && (expected is ScalarFailure fault ? a.Failure == fault : a.Failure == null &&
                    a.Events.Single(e => e.Function == "main" && e.Slot == plan.Body.Result).Value == expected.ToString()),
                name + " logical trace or result");
            var fresh = original.ByCaller[call.Id];
            var actual = automatic.ByCaller[call.Id];
            Check(fresh.Visits == visits && actual.Visits == visits, name + " visit count");
            foreach (var s in step.Steps)
            {
                int k = s.Activity.Id;
                Check(fresh.Hits[k] == 0 && fresh.Executions[k] == actual.Executions[k] + actual.Hits[k] &&
                    fresh.Executions[k] <= visits && (actual.Hits[k] == 0 || actual.Eligible(k)), name + " accounting");
            }
            int id = step.Steps.Single(s => s.Activity.Name == operation && actual.Eligible(s.Activity.Id) == eligible).Activity.Id;
            Check(actual.Executions[id] == executions && actual.Hits[id] == hits,
                $"{name} {operation} actual {actual.Executions[id]} hit {actual.Hits[id]}");
            if (checkAll)
            {
                int skipped = actual.Visits - actual.Executions[id] - actual.Hits[id];
                Console.WriteLine($"{name,-21} {result,-16} {actual.Visits,4} {fresh.Executions[id],10} " +
                    $"{actual.Executions[id],11} {actual.Hits[id],7} {skipped,8}   {(actual.Eligible(id) ? "yes" : "no"),-8}   #{id} {operation}");
            }
        }
    }

    // The reference repeats division at every charge. The eager mutant is
    // deliberately wrong, even though the rate itself never varies.
    private static void Matrix(ScalarPlan plan)
    {
        static object Price(int cost, int rides, byte[] items, bool eager)
        {
            try
            {
                int total = 0, rate = eager ? checked(cost / rides) : 0;
                foreach (int item in items)
                {
                    if (item == 255) break;
                    if (item == 0) continue;
                    total = checked(total + (eager ? rate : cost / rides) * item);
                }
                return total;
            }
            catch (DivideByZeroException) { return DivisionByZero; }
            catch (OverflowException) { return Overflow; }
        }

        int cases = 0, differences = 0;
        foreach (int cost in new[] { int.MinValue, -29, 0, 30, int.MaxValue })
        foreach (int rides in new[] { -1, 0, 1, 2, 3 })
        foreach (byte x in new byte[] { 0, 1, 2, 255 })
        foreach (byte y in new byte[] { 0, 1, 4, 255 })
        foreach (byte z in new byte[] { 0, 1, 254, 255 })
        {
            byte[] items = [x, y, z];
            var expected = Price(cost, rides, items, false);
            var input = Day(cost, rides, items);
            Check(Outcome(() => ScalarRunner.RunChecked(plan, input)).Equals(expected) &&
                Outcome(() => ScalarRunner.Run(plan, input)).Equals(expected),
                $"Matrix {cost}/{rides} [{x},{y},{z}] expected {expected}");
            if (!Price(cost, rides, items, true).Equals(expected)) differences++;
            cases++;
        }
        Check(cases == 1600 && differences == 132, "eager control lost sensitivity");
        Console.WriteLine($"PASS {cases} days checked and prepared, eager division changes {differences} outcomes");
    }

    private static void CheckLifetimes(ScalarPlan plan)
    {
        // Reuse the very same step definition at two different loop sites.
        var body = plan.Body.Steps.Select(s => s.Activity).ToList();
        var call = body[^1];
        Check(call.Inputs.Length == 4 && Iteration.StepName(call.Name) != null, "unexpected fare step");
        var other = call with { Id = call.Id + 1, Inputs = [call.Inputs[0], call.Inputs[1], call.Inputs[3], call.Inputs[2]] };
        body.Add(other);
        body.Add(new Activity(other.Id + 1, Form.Apply, "Add", "int", [call.Id, other.Id], [], []));
        var twice = new ScalarPlan(Plan.Create([.. body], body.Count),
            [new NamedPlan(Iteration.StepName(call.Name)!, plan.Functions.Values.Single())]);
        var day = Day(30, 3, 2, 4);
        var measure = new LoopMeasurement(false);
        var session = new IterationSession(default, null) { Loops = measure };
        Check((int)ScalarRunner.RunWithProof(twice, day, null, session) == 60, "two independent cursors");
        int division = plan.Functions.Values.Single().Steps.Single(s => s.Activity.Name == "Div").Activity.Id;
        Check(measure.ByCaller.Count == 2 && measure.ByCaller.Values.All(c =>
            c.Executions[division] == 1 && c.Hits[division] == 1), "cache crossed cursor boundary");

        int closed = 0;
        using var stop = new CancellationTokenSource();
        var options = new IterationOptions(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit && e.Visits == 2) stop.Cancel();
            if (e.Phase == IterationPhase.Close) closed++;
        });
        try { ScalarRunner.RunChecked(plan, day, stop.Token, options); throw new Exception("ignored stop"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
        try { ScalarRunner.Run(plan, day, default, new(1)); throw new Exception("ignored quota"); }
        catch (IterationLimitException) { }
        Check(closed == 1 && (int)ScalarRunner.RunChecked(plan, Day(30, 2, 2)) == 30, "cleanup");
        var invalid = day with { Fields = new Dictionary<string, object> { ["quantities"] = Array.Empty<byte>() } };
        Check(Outcome(() => ScalarRunner.RunChecked(plan, invalid)).Equals(InvalidValue), "missing input fields");
        Console.WriteLine("PASS two sites of one step, cancellation, quota, cleanup and input validation");
    }

    private static void Other()
    {
        var model = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText("""
            namespace Workshop;
            public record Job { int panels; long width; long height; }
            public long main(Job job) {
                var used = 0L;
                for (var i = 0; i < job.panels; i++) {
                    used = used + (job.width * job.height + Widen(i));
                }
                return used;
            }
            """, "Area.gv")));
        var area = model.Scalar ?? throw new Exception(string.Join(", ", model.Diagnostics));
        PublishedRecord Panels(long width) => new("Job", new Dictionary<string, object>
            { ["panels"] = 3, ["width"] = width, ["height"] = 5L });
        Compare("panel area", area, Panels(4), 63L, 3, "Mul", true, 1, 2);
        Compare("area overflow", area, Panels(long.MaxValue), Overflow, 1, "Mul", true, 1, 0);
    }
}
