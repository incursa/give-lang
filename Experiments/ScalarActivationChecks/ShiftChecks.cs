// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static PublishedRecord Input(int cost = 30, int rides = 3, byte[]? am = null, byte[]? pm = null) =>
        new("Shifts", new Dictionary<string, object>
        {
            ["cost"] = cost, ["rides"] = rides, ["morning"] = am ?? new byte[] { 2, 4 },
            ["evening"] = pm ?? new byte[] { 3, 5 }
        });

    private static object Outcome(Func<object> run)
    {
        try { return run(); }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure) { return failure; }
    }

    internal static void Run()
    {
        string Load(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fares", name));
        var source = GiveModule.Create("Transit", [new SourceText(Load("Tariff.gv"), "Tariff.gv")]);
        var bytes = source.Write();
        var pinned = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        string shifts = Load("Shifts.gv");
        ScalarPlan Link(string text, GiveModule? module = null, string file = "Shifts.gv")
        {
            var syntax = SyntaxTree.ParseGiveText(new SourceText(text, file));
            var model = (module ?? pinned).Link(syntax).Plan();
            return model.Scalar ?? throw new Exception(string.Join(", ", model.Diagnostics));
        }
        var direct = Link(shifts, source);
        var saved = Link(shifts).Write();
        Check(direct.Write() == saved, "source versus pin");
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(saved));
        const string fare = "Fare(day.cost, day.rides, quantity)";
        string Body(string left, string right) => shifts.Replace("early + " + fare, "early + " + left)
            .Replace("late + " + fare, "late + " + right);
        var rightFault = Link(Body(fare, "100 / (quantity - 5)"));
        var difference = Link(Body("quantity * 2", "(quantity + 1)").Replace("return early +", "return early -"));
        using var budget = CpuExecution.Limit(2);
        Console.WriteLine("One saved program, two independently demanded loops");
        SeparateLoops(plan);
        Gated("source", direct, Input(), 1, 140, first: 0);
        Gated("pin", plan, Input(), 2, 140);
        Gated("morning first", plan, Input(), 2, 140, first: 0);
        Gated("evening first", plan, Input(), 2, 140, first: 1);
        Gated("right fault", rightFault, Input(), 2, DivisionByZero, rates: false);
        Gated("join fault", plan, Input(4_200_000, 1, [255, 255], [255, 255]), 2, Overflow);
        Gated("canceled", plan, Input(), 2, 140, cancel: true);
        Gated("difference", difference, Input(), 2, 2, rates: false);

        // Same ordered expression at different local slots, with a different consumer.
        var moved = Link(Body(fare, "((quantity + 1) * (day.cost / day.rides))"));
        Check(moved.Functions.Values.Select(p => p.Steps.Single(s => s.Activity.Name == "Div").Activity.Id)
            .Distinct().Count() == 2, "expected unequal division slots");
        Gated("moved division", moved, Input(), 2, 160, first: 1);

        const string area = "(((day.cost - 2) * day.rides) + quantity)";
        var other = Link(Body(area, area));
        var observed = Gated("adjusted product", other, Input(), 2, 350, rates: false, first: 0);
        Shared(other, observed, "Sub", 2, 0);
        Shared(other, observed, "Mul", 2, 0);
        Console.WriteLine("  adjusted product: shared subtraction and multiplication, four demands each");

        string twice = $"({fare} + {fare})";
        var repeated = Link(Body(twice, twice));
        var repeatedProbe = Gated("two sites per loop", repeated, Input(), 2, 280, rates: false, first: 1);
        for (int i = 0; i < 2; i++)
        {
            var (site, counts) = repeatedProbe.Lanes[i].ByCaller.Single();
            var divisions = Step(repeated, site).Steps.Where(s => s.Activity.Name == "Div").ToArray();
            Check(divisions.Length == 2 && divisions.All(s => counts.Executions[s.Activity.Id] == i &&
                counts.PairHits[s.Activity.Id] == 1 - i), "merged sites inside one loop");
        }
        FirstDemand(plan, Link(Body(fare, $"((100 / (quantity - 3)) + {fare})")));

        void Inline(string label, ScalarPlan p, PublishedRecord input, object expected, int? opened = null, int? divisions = null)
        {
            var probe = new PairEvidence();
            var actual = Outcome(() => ScalarRunner.RunPairChecked(p, input, 2, probe));
            Check(probe.InlineReason != null && actual.Equals(expected) &&
                Outcome(() => ScalarRunner.RunChecked(p, input)).Equals(expected) &&
                probe.Lanes[1].ByCaller.Count == 0 && probe.Lanes[0].ByCaller.Values.All(c => c.PairHits.Sum() == 0) &&
                (opened == null || probe.Lanes[0].ByCaller.Count == opened),
                $"{label}: {actual}, inline {probe.InlineReason}, loops {probe.Lanes[0].ByCaller.Count}");
            if (divisions != null)
            {
                int id = p.Body.Steps.Single(s => s.Activity.Name == "Div").Activity.Id;
                Check(probe.Lanes[0].Parent!.Executions[id] == divisions, label + " parent division count");
            }
            Console.WriteLine($"  inline {label}: {actual}, {probe.Lanes[0].ByCaller.Count} loops opened");
        }

        Inline("empty", plan, Input(30, 0, [], []), 0, 2);
        Inline("left before right", Link(Body(fare, "(2147483647 + quantity)")), Input(30, 0), DivisionByZero, 1);
        Inline("reversed join", Link(Body("(2147483647 + quantity)", fare)
            .Replace("return early + late;", "return late - early;")), Input(30, 0), DivisionByZero, 1);
        Inline("recovery", Link(Body(fare, "quantity").Replace("return early +", "return Recover(early, 9) +")),
            Input(30, 0), 17, 2);
        Inline("empty right", plan, Input(pm: []), 60, 2);
        Inline("minimum / -1", rightFault, Input(int.MinValue, -1), Overflow, 1);
        Inline("term overflow", rightFault, Input(int.MaxValue, 1), Overflow, 1);
        Inline("running overflow", rightFault, Input(5_000_000, 1, [255, 255]), Overflow, 1);
        Inline("loose bound", plan, Input(int.MaxValue, 1, [0], [0]), 0, 2);
        Inline("validation", Link(Body("Require(quantity < 4, " + fare + ")", "quantity")), Input(), Contract, 1);
        var labeled = Input();
        labeled = labeled with { Fields = new Dictionary<string, object>(labeled.Fields) { ["label"] = "AM" } };
        Inline("extra text field", Link(shifts.Replace("bytes evening;", "bytes evening; text label;")), labeled, 140, 2);
        Inline("dependent", Link(Body(fare, "Fare(day.cost, early, quantity)")), Input(), 60, 2);
        Console.WriteLine("One rate above both loops");
        const string definition = "var rate = day.cost / day.rides;";
        const string namedFile = "NamedShifts.gv";
        var shared = Load(namedFile);
        Check(shared.ReplaceLineEndings("\n") == Body("rate * quantity", "rate * quantity")
            .ReplaceLineEndings("\n").Replace("var early", definition + "\n    var early"), "named rate refactoring");
        var local = Link(shared, source, namedFile);
        string linked = Link(shared, file: namedFile).Write();
        var named = ScalarPlan.Read(Encoding.UTF8.GetBytes(linked));
        Check(local.Write() == linked && named.Body.Steps.Count(s => s.Activity.Name == "Div") == 1 &&
            named.Functions.Values.All(p => p.Steps.All(s => s.Activity.Name != "Div")), "one parent division");
        Gated("named source", local, Input(), 1, 140, first: 0, parent: "Div");
        Gated("named morning first", named, Input(), 2, 140, first: 0, parent: "Div");
        Gated("named evening first", named, Input(), 2, 140, first: 1, parent: "Div");
        Gated("named join fault", named, Input(4_200_000, 1, [255, 255], [255, 255]), 2, Overflow, parent: "Div");
        Gated("named canceled", named, Input(), 2, 140, cancel: true, parent: "Div");
        FirstDemand(named, Link(shared.Replace("late + rate * quantity",
            "late + ((100 / (quantity - 3)) + rate * quantity)")), parent: true);
        Gated("named fresh", named, Input(30, 2), 2, 210, parent: "Div");
        var adjusted = Link(shared.Replace(definition, "var offset = day.cost - 2; var factor = offset * day.rides;")
            .Replace("rate * quantity", "factor * quantity"));
        var product = Gated("outer product", adjusted, Input(), 2, 1176, first: 1, parent: "Mul");
        Ancestor(adjusted, product, "Sub", 1);
        var derived = Link(shared.Replace(definition, definition + " var baseFee = rate + 1; var premium = rate + 2;")
            .Replace("early + rate", "early + baseFee").Replace("late + rate", "late + premium"));
        Ancestor(derived, Gated("outer dependency", derived, Input(), 2, 162, rates: false, first: 0), "Div", 0);

        Inline("undemanded local", named, Input(30, 0, [], []), 0, 2, 0);
        Inline("undemanded overflow", named, Input(int.MinValue, -1, [], []), 0, 2, 0);
        Inline("morning only", named, Input(pm: []), 60, 2, 1);
        Inline("evening only", named, Input(am: []), 80, 2, 1);
        Inline("faulting local", named, Input(30, 0), DivisionByZero, 1, 1);
        Inline("evening fault", named, Input(30, 0, am: []), DivisionByZero, 2, 1);
        Inline("parent overflow", named, Input(int.MinValue, -1), Overflow, 1, 1);
        Inline("named product overflow", named, Input(int.MaxValue, 1), Overflow, 1, 1);
        Inline("earlier visitor fault", Link(shared.Replace("early + rate * quantity",
            "early + ((100 / (quantity - 2)) + rate * quantity)")), Input(int.MinValue, -1), DivisionByZero, 1, 0);
        Inline("uncertain divisor", Link(shared.Replace("day.cost / day.rides", "day.cost / (day.rides - 1)")),
            Input(), 210, 2, 1);
        Inline("indirect dependency", Link(shared.Replace("var late", "var factor = early + 1; var late")
            .Replace("late + rate", "late + factor")), Input(), 548, 2, 1);
        var serial = Link(shared.Replace("public int main", "public serial int main"));
        Inline("named serial", serial, Input(), 140, 2, 1);
        Inline("serial initializer", serial, Input(30, 0, [], []), DivisionByZero, 0, 1);
        var seeded = Link(shared.Replace("var early = 0;", "var early = rate;"));
        Inline("demanded seed", seeded, Input(30, 0, [], []), DivisionByZero, 0, 1);
        Gated("outer seed", seeded, Input(), 2, 150, rates: false);
        Inline("named guard", Link(shared.Replace("return early + late;",
            "return if (day.cost == 0) { 7 } else { early + late };")), Input(0, 0), 7, 0, 0);
        Check(ScalarRunner.TraceChecked(named, Input()).Events.Count(e => e is { Function: "main", Operation: "Div" }) == 1 &&
            !ScalarRunner.TraceChecked(named, Input(30, 0, [], [])).Events.Any(e => e.Operation == "Div"),
            "named parent must remain lazy");
        Inline("serial", Link(shifts.Replace("public int main", "public serial int main")), Input(), 140, 2);
        Inline("guarded right", Link(Body("quantity", fare).Replace("return early + late;",
            "return if (day.rides == 0) { early } else { early + late };")), Input(30, 0), 6, 1);
        var guarded = Link(shifts.Replace("early = early +", "if (quantity == 2) { continue; } early = early +"));
        var skipped = Gated("guarded visit", guarded, Input(), 2, 120, rates: false);
        Charges(guarded, skipped, [2, 2], [1, 2]);
        var once = Link(shifts.Replace("early = early +", "if (early > 0) { continue; } early = early +"));
        Charges(once, Gated("state-dependent guard", once, Input(), 2, 100, rates: false), [2, 2], [1, 2]);
        Inline("derived subtotal", Link(shifts.Replace("early = early +",
            "if (early + 1 > 1) { continue; } early = early +")), Input(), 100, 2);
        Inline("same loop twice", Link(shifts.Replace("return early + late;", "return early + early;")), Input(), 120, 1);
        Inline("nested", Link(Body("quantity", "quantity").Replace("early = early + quantity;",
            "for (var i = 0; i < quantity; i++) { early = early + 1; }")), Input(), 14);
        Inline("varying denominator", Link(Body("day.cost / quantity", fare)), Input(am: [2, 0]), DivisionByZero, 1);
        void Distinct(string label, ScalarPlan p, PublishedRecord input, int expected)
        {
            var observation = Gated(label, p, input, 2, expected, rates: false);
            Check(observation.Lanes.All(l => l.ByCaller.Single().Value.PairHits.Sum() == 0),
                label + " conflated independent calculations");
        }
        var alternate = Link(Body(fare, "Fare(day.cost, day.other, quantity)")
            .Replace("int rides;", "int rides; int other;"));
        PublishedRecord WithOther(int rides)
        {
            var input = Input();
            return input with { Fields = new Dictionary<string, object>(input.Fields) { ["other"] = rides } };
        }
        var separate = Link(shared.Replace("int rides;", "int rides; int other;")
            .Replace(definition, definition + " var second = day.cost / day.other;").Replace("late + rate", "late + second"));
        foreach (int otherRides in new[] { 3, 2 })
        {
            var observation = Gated("separate outer rates", separate, WithOther(otherRides), 2,
                otherRides == 3 ? 140 : 180, rates: false);
            var slots = separate.Body.Steps.Where(s => s.Activity.Name == "Div").Select(s => s.Activity.Id).ToArray();
            Check(slots.Length == 2 && slots.All(id => observation.Lanes.Sum(l => l.Parent!.Executions[id]) == 1) &&
                observation.Lanes.All(l => l.Parent!.PairHits.Sum() == 0), "independent parent occurrences");
        }
        Distinct("separate fields equal", alternate, WithOther(3), 140);
        Distinct("separate fields changed", alternate, WithOther(2), 180);
        Distinct("reversed inputs", Link(Body(fare, "Fare(day.rides, day.cost, quantity)")), Input(), 60);
        Distinct("literal vs capture", Link(Body(fare, "Fare(day.cost, 3, quantity)")), Input(), 140);
        Distinct("different literals", Link(Body("quantity * (day.cost - 1)", "quantity * (day.cost - 2)")), Input(), 398);
        Distinct("different operators", Link(Body("quantity * (day.cost - day.rides)",
            "quantity * (day.cost + day.rides)")), Input(), 426);
        Distinct("varying input", Link(Body(fare, "Fare(day.cost, quantity, quantity)")), Input(), 120);
        Boundaries(plan);
        Boundaries(named, parent: true);
        Ungated(plan, rightFault, named);
        Gated("fresh", plan, Input(30, 2), 2, 210);
        Console.WriteLine("Conditional trips, zero skips and 255 stops");
        foreach (string file in new[] { "ConditionalShifts.gv", "ConditionalFares.gv" })
        {
            string text = Load(file);
            var editable = Link(text, source, file);
            string wire = Link(text, pinned, file).Write();
            Check(editable.Write() == wire, file + " source vs pin");
            var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
            Conditional(text, editable, reopened, variant => Link(variant, pinned, file));
            Inline("conditional serial", Link(text.Replace("public int main", "public serial int main")),
                Input(am: [0, 2, 255, 8], pm: [3, 255]), 50, 2);
            Inline("condition may fail", Link(text.Replace("quantity == 255", "10 / quantity == 255")),
                Input(am: [0], pm: [1]), DivisionByZero, 1);
            // The alternative delta is much larger than the normal one.
            // Prove safety for both arms even if today's items skip it.
            var largeArm = Link(text.Replace("early = early +",
                "if (quantity == 7) { early = early - 2147483647; continue; } early = early +"));
            Inline("large arm unselected", largeArm, Input(), 140, 2);
            Inline("large arm selected twice", largeArm, Input(am: [7, 7]), Overflow, 1);
            Inline("ordered failure", Link(text.Replace("foreach (var quantity in day.evening) {",
                "foreach (var quantity in day.evening) { if (100 / (quantity - 3) == 1) { break; }")),
                Input(int.MaxValue, 1), Overflow, 1);
            Boundaries(reopened, parent: reopened.Body.Steps.Any(s => s.Activity.Name == "Div"));
        }
        Console.WriteLine("Pre-charge limit per shift");
        foreach (string file in new[] { "LimitedShifts.gv", "LimitedFares.gv" })
        {
            string text = Load(file);
            var editable = Link(text, source, file);
            string wire = Link(text, pinned, file).Write();
            Check(editable.Write() == wire, file + " source vs pin");
            var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
            Spending(editable, reopened);
            var ordinary = Limited(50, [0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]);
            ScalarPlan Variant(string before, string after) => Link(text.Replace(before, after), pinned, file);
            var strict = Link(text.Replace("early >= day.spendingLimit", "day.spendingLimit < early")
                .Replace("late >= day.spendingLimit", "day.spendingLimit < late"), pinned, file);
            Charges(strict, Gated("strict limit", strict, ordinary, 2, 200, rates: false), [5, 5], [2, 3]);
            Inline("cross-loop threshold", Variant("late >= day.spendingLimit", "late >= early"), ordinary, 200, 2);
            Inline("serial threshold", Variant("public int main", "public serial int main"), ordinary, 110, 2);
            Inline("computed state comparison", Variant("early >=", "early + 1 >="), ordinary, 110, 2);
            Inline("limit zero with 30/0", reopened, Limited(0, [3], [4], 30, 0), 0, 2);
            Inline("would overflow after limit", reopened, Limited(1, [1, 254], [0], 10_000_000, 1), 10_000_000, 2);
            Inline("overflow on crossing", reopened, Limited(10_000_001, [1, 254], [0], 10_000_000, 1), Overflow, 1);
            Inline("subtotal overflow before right fault", Variant("late >= day.spendingLimit",
                "late >= 1 / (quantity - 3)"), Limited(int.MaxValue, [1, 1], [3], 1_100_000_000, 1), Overflow, 1);
        }
        Console.WriteLine("Hard budget per shift");
        foreach (string file in new[] { "BudgetShifts.gv", "BudgetFares.gv" })
        {
            string text = Load(file);
            var editable = Link(text, source, file);
            string wire = Link(text, pinned, file).Write();
            Check(editable.Write() == wire, file + " source vs pin");
            var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
            Budget(editable, reopened);
            var ordinary = Limited(50, [0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]);
            ScalarPlan Variant(string before, string after) => Link(text.Replace(before, after), pinned, file);
            var cushion = Variant("day.spendingLimit - ", "(day.spendingLimit - 1) - ");
            Charges(cushion, Gated("adjusted allowance", cushion, ordinary, 2, 50, rates: false, meet: 3),
                [4, 3], [2, 2], [1, 1]);
            Inline("cross-loop remainder", Variant("day.spendingLimit - late", "early - late"), ordinary, 50, 2);
            Inline("serial budget", Variant("public int main", "public serial int main"), ordinary, 80, 2);
            Inline("derived subtotal in remainder", Variant(" - early", " - (early + 1)"), ordinary, 80, 2);
            Inline("derived remainder", Variant("day.spendingLimit - early", "(day.spendingLimit - early) + 1"),
                ordinary, 80, 2);
            Inline("exhausted before expensive trip", reopened, Limited(10_000_000, [1, 254], [0], 10_000_000, 1),
                10_000_000, 2);
            Inline("proposed price overflows", reopened, Limited(10_000_001, [1, 254], [0], 10_000_000, 1), Overflow, 1);
            Inline("negative subtotal before right fault", Variant("late >= day.spendingLimit",
                "late >= 1 / (quantity - 3)"), Limited(int.MaxValue, [1, 1], [3], -1, 1), Overflow, 1);
        }
        Console.WriteLine("One shared budget, morning has priority");
        foreach (string file in new[] { "SharedShifts.gv", "SharedFares.gv" })
        {
            string text = Load(file);
            var editable = Link(text, source, file);
            string wire = Link(text, pinned, file).Write();
            Check(editable.Write() == wire, file + " source vs pin");
            var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
            SharedDay(file, text, editable, reopened, variant => Link(variant, pinned, file));
            var ordered = Link(text.Replace("public int main", "public serial int main"), pinned, file);
            Inline("serial shared budget", ordered, Limited(50, [3, 3], [2]), 50, 2);
            if (file == "SharedShifts.gv")
                Inline("serial shared initializer", ordered, Limited(0, [], [], 30, 0), DivisionByZero, 0, 1);
        }
        Console.WriteLine("One shared budget with a guarded quantity");
        foreach (var (file, fixedCap) in new (string, int?)[]
            { ("FilteredShifts.gv", 5), ("FilteredFares.gv", 5), ("RuntimeShifts.gv", null), ("RuntimeFares.gv", null) })
        {
            string text = Load(file);
            var editable = Link(text, source, file);
            string wire = Link(text, pinned, file).Write();
            Check(editable.Write() == wire, file + " source vs pin");
            var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
            SharedDay(file, text, editable, reopened, variant => Link(variant, pinned, file), fixedCap);
            Check(reopened.Write() == wire, file + " plan changed");
            var input = Limited(601, [0, 3, 0, 3, 8, 7], [0, 2, 3, 9, 8, 7]);
            Inline(file + " serial", Link(text.Replace("public int main", "public serial int main"), pinned, file),
                fixedCap.HasValue ? input : WithCap(input, 5), 110, 2);
        }
        Warehouse();
        Console.WriteLine("PASS checked loop pairs, conservative fallback, observer order, quota, stop and drain");
    }

    private static void SeparateLoops(ScalarPlan program)
    {
        var measurement = new LoopMeasurement(false);
        var session = new IterationSession(default, null) { Loops = measurement };
        Check((int)ScalarRunner.RunWithProof(program, Input(), null, session) == 140 &&
            measurement.ByCaller.Count == 2, "normal checked run");
        foreach (var (site, counts) in measurement.ByCaller)
        {
            int id = Division(program, site);
            Check(counts.Executions[id] == 1 && counts.Hits[id] == 1 && counts.PairHits[id] == 0,
                "ordinary loop cache changed");
        }
        Console.WriteLine("  ordinary checked: 2 divisions, 2 local hits -> 140");
    }

    private static Plan Step(ScalarPlan program, int site) =>
        program.Functions[Iteration.StepName(program.Body.Steps[site - 1].Activity.Name)!];

    private static int Division(ScalarPlan program, int site) =>
        Step(program, site).Steps.Single(s => s.Activity.Name == "Div").Activity.Id;

    // A common ancestor of two captures is requested once per frame.
    // Repeated direct capture hits do not walk back down its dependency graph.
    private static void Ancestor(ScalarPlan program, PairEvidence probe, string operation, int owner)
    {
        int id = program.Body.Steps.Single(s => s.Activity.Name == operation).Activity.Id;
        for (int i = 0; i < 2; i++)
        {
            var parent = probe.Lanes[i].Parent!;
            int hit = i == owner ? 0 : 1;
            Check(parent.Executions[id] == 1 - hit && parent.PairHits[id] == hit && parent.Hits[id] == hit,
                operation + " parent dependency");
        }
    }

    private static string Shared(ScalarPlan program, PairEvidence probe, string operation, int demands, int? first,
        bool parent = false)
    {
        int executions = 0, local = 0, sibling = 0, owner = -1;
        for (int i = 0; i < probe.Lanes.Length; i++)
        {
            var (site, loop) = probe.Lanes[i].ByCaller.Single();
            var counts = parent ? probe.Lanes[i].Parent! : loop;
            int id = (parent ? program.Body : Step(program, site)).Steps.Single(s => s.Activity.Name == operation).Activity.Id;
            Check((parent || loop.Eligible(id)) && counts.Executions[id] + counts.Hits[id] == demands &&
                counts.Executions[id] + counts.PairHits[id] == 1, operation + " per-loop accounting");
            if (counts.Executions[id] == 1) owner = i;
            executions += counts.Executions[id];
            sibling += counts.PairHits[id];
            local += counts.Hits[id] - counts.PairHits[id];
        }
        Check(executions == 1 && sibling == 1 && local == 2 * (demands - 1) &&
            (first == null || first == owner), operation + " shared execution or owner");
        return $", {(parent ? "parent " : "")}{operation} {executions} by loop {owner}, {sibling} sibling hit, {local} local hits";
    }

    // Compare each occurrence with the ordinary per-loop cache. A sibling
    // hit can replace an attempt but cannot create or erase a demand.
    private static void Accounting(ScalarPlan program, PublishedRecord input, PairEvidence probe, int expected = 2)
    {
        var ordinary = new LoopMeasurement(false);
        var session = new IterationSession(default, null) { Loops = ordinary };
        Outcome(() => ScalarRunner.RunWithProof(program, input, null, session));
        Check(ordinary.ByCaller.Count == expected && probe.Lanes[1].ByCaller.Count == 1 &&
            probe.Lanes[0].ByCaller.Count == expected - 1, "ordinary demand");
        foreach (var (site, counts) in probe.Lanes.SelectMany(lane => lane.ByCaller))
            CompareCounts(site, ordinary.ByCaller[site], counts);
    }

    private static void CompareCounts(int site, LoopCounts before, LoopCounts counts)
    {
        Check(counts.Visits == before.Visits, "visit count changed");
        for (int i = 1; i < counts.Executions.Length; i++)
            Check(before.Executions[i] == counts.Executions[i] + counts.PairHits[i] &&
                before.Hits[i] + counts.PairHits[i] == counts.Hits[i] &&
                (counts.PairHits[i] == 0 || counts.Eligible(i)), $"accounting at loop {site}, slot {i}");
    }

    private static void FirstDemand(ScalarPlan plan, ScalarPlan fault, bool parent = false)
    {
        var timeout = TimeSpan.FromSeconds(12);
        using var stop = new CancellationTokenSource();
        using var entered = new CountdownEvent(2);
        int closed = 0;
        var earlyStop = new PairEvidence((_, e) =>
        {
            if (e.Phase == IterationPhase.Close) Interlocked.Increment(ref closed);
            if (e.Phase != IterationPhase.Visit) return;
            entered.Signal();
            Check(entered.Wait(timeout), "first visit rendezvous");
            stop.Cancel();
        });
        try { ScalarRunner.RunPairChecked(plan, Input(), 2, earlyStop, stop.Token); throw new Exception("stop lost"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
        Check(closed == 2 && earlyStop.Lanes.All(lane => lane.ByCaller.Single().Value.Executions.Sum() == 0 &&
            lane.Parent!.Executions.Sum() == 0 && lane.Parent.PairHits.Sum() == 0),
            "eager computation before the first charge");

        // The second loop fails before it needs its copy of the matched
        // division. It must not cause execution or wait for the first loop.
        using var failed = new ManualResetEventSlim();
        var dormant = new PairEvidence((i, e) =>
        {
            if (i == 0 && e.Phase == IterationPhase.Open) Check(failed.Wait(timeout), "dormant rate waited");
            if (i == 1 && e.Phase == IterationPhase.Close) failed.Set();
        });
        var input = Input();
        Check(Outcome(() => ScalarRunner.RunPairChecked(fault, input, 2, dormant)).Equals(DivisionByZero),
            "earlier failure in second loop");
        Accounting(fault, input, dormant);
        var (site, loop) = dormant.Lanes[1].ByCaller.Single();
        var counts = parent ? dormant.Lanes[1].Parent! : loop;
        int rate = (parent ? fault.Body : Step(fault, site)).Steps.Single(s =>
            s.Activity.Name == "Div" && (parent || loop.Eligible(s.Activity.Id))).Activity.Id;
        if (parent) Check(dormant.Lanes[0].Parent!.Executions[rate] == 1, "mandatory division never ran");
        Check(counts.Executions[rate] == 0 && counts.Hits[rate] == 0, "dormant division ran");
        Console.WriteLine("  first demand: canceled before either charge, earlier fault left matched operation dormant");
    }

    private static PairEvidence Gated(string label, ScalarPlan plan, PublishedRecord input, int workers, object expected,
        bool rates = true, bool cancel = false, int? first = null, string? parent = null, int meet = 2,
        Action<LoopMeasurement, IterationEvent>? inspect = null, string[]? suffix = null, int closeFirst = 1)
    {
        Check(Outcome(() => ScalarRunner.RunChecked(plan, input)).Equals(expected), label + " reference");
        using var stop = new CancellationTokenSource();
        using var both = new CountdownEvent(workers);
        using var firstComplete = new ManualResetEventSlim();
        using var leaderClosed = new ManualResetEventSlim();
        var closed = new ConcurrentQueue<int>();
        var threads = new int[2];
        int active = 0, peak = 0, caller = Environment.CurrentManagedThreadId;
        var sync = new Lock();
        var timeout = TimeSpan.FromSeconds(12);
        PairEvidence? probe = null;
        probe = new PairEvidence((i, e) =>
        {
            if (suffix?.Contains(e.Step) == true)
            {
                Check(!cancel && i == 0 && closed.Count == 2 && active == 0, "suffix before pair drained");
                return;
            }
            inspect?.Invoke(probe!.Lanes[i], e);
            if (e.Phase == IterationPhase.Open)
            {
                if (parent != null)
                {
                    var counts = probe!.Lanes[i].Parent!;
                    Check(counts.Executions.Sum() == 0 && counts.Hits.Sum() == 0, label + " eager parent work");
                }
                lock (sync) peak = Math.Max(peak, ++active);
            }
            if (e.Phase == IterationPhase.Close)
            {
                lock (sync) active--;
                closed.Enqueue(i);
                if (i == closeFirst) leaderClosed.Set();
            }
            if (e.Phase != IterationPhase.Visit) return;
            // Only the test gates a visit. Mixed trips rendezvous at visit
            // three, after a continue and the first successful charge.
            if (e.Visits == 1 && first != null && i != first)
                Check(firstComplete.Wait(timeout), label + " first charge never completed");
            if (e.Visits != meet) return;
            if (i == first) firstComplete.Set();
            threads[i] = Environment.CurrentManagedThreadId;
            if (i >= workers) return;
            both.Signal();
            Check(both.Wait(timeout), label + " missed visit " + meet);
            if (cancel) stop.Cancel();
            if (i != closeFirst && workers == 2) Check(leaderClosed.Wait(timeout), label + " incomplete drain");
        });
        object result;
        try { result = Outcome(() => ScalarRunner.RunPairChecked(plan, input, workers, probe, stop.Token)); }
        catch (OperationCanceledException e) when (cancel && e.CancellationToken == stop.Token) { result = "stopped"; }
        Check(result.Equals(cancel ? "stopped" : expected) && probe.InlineReason == null &&
            active == 0 && peak == workers && threads[0] == caller && threads.Distinct().Count() == workers &&
            closed.SequenceEqual(workers == 1 ? new[] { 0, 1 } : [closeFirst, 1 - closeFirst]), $"{label} expected {expected}, got {result}, peak {peak}, inline {probe.InlineReason}");
        if (!cancel) Accounting(plan, input, probe, 2 + (suffix?.Length ?? 0));
        string work = parent != null ? Shared(plan, probe, parent, cancel ? 1 : 2, first, true) :
            rates ? Shared(plan, probe, "Div", cancel ? 1 : 2, first) : "";
        Console.WriteLine($"  {label}: limit {workers}, peak {peak}, closed [{string.Join(",", closed)}]{work} -> {result}");
        return probe;
    }

    private static void Ungated(ScalarPlan plan, ScalarPlan rightFault, ScalarPlan named)
    {
        // At two visits the largest safe nonnegative cost under the loose
        // input-independent byte bound is floor(int.MaxValue / (2 * 255)).
        int limit = int.MaxValue / 510;
        int cases = 0;
        foreach (int workers in new[] { 1, 2 })
        foreach (int cost in new[] { -limit - 1, -limit, -1, 0, limit, limit + 1 })
        foreach (int rides in new[] { -1, 0, 1 })
        foreach (var p in new[] { plan, rightFault, named })
        {
            var input = Input(cost, rides, [255, 255], [3, 5]);
            object expected = Outcome(() => ScalarRunner.RunChecked(p, input));
            var probe = new PairEvidence();
            object actual = Outcome(() => ScalarRunner.RunPairChecked(p, input, workers, probe));
            bool eligible = rides != 0 && Math.Abs(cost) <= limit;
            Check(expected.Equals(actual) && (probe.InlineReason == null) == eligible,
                $"ungated {workers}, {cost}/{rides}, {actual} vs {expected}, {probe.InlineReason}");
            if (!eligible) Check(probe.Lanes[0].ByCaller.Count == 1, "failed first loop started sibling");
            else if (p != rightFault) Shared(p, probe, "Div", 2, workers == 1 ? 0 : null, p == named);
            cases++;
        }
        Console.WriteLine($"  {cases} ungated comparisons around the admission bound");
    }

    private static void Boundaries(ScalarPlan plan, bool parent = false)
    {
        var events = new List<IterationEvent>();
        var evidence = new PairEvidence();
        try
        {
            ScalarRunner.RunPairChecked(plan, Input(), 2, evidence, options: new(2, events.Add));
            throw new Exception("lost visit budget");
        }
        catch (IterationLimitException e) when (e.Limit == 2) { }
        Check(evidence.InlineReason != null && events.Count(e => e.Phase == IterationPhase.Visit) == 2 &&
              events.Count(e => e.Phase == IterationPhase.Close) == 2, "quota cleanup");

        var error = new DivideByZeroException();
        evidence = new PairEvidence();
        try
        {
            ScalarRunner.RunPairChecked(plan, Input(), 2, evidence, options: new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) throw error;
            }));
            throw new Exception("observer failure lost");
        }
        catch (Exception e) when (ReferenceEquals(e, error)) { }
        Check(evidence.InlineReason != null && evidence.Lanes[0].ByCaller.Count == 1, "observer admitted sibling");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        evidence = new PairEvidence();
        try { ScalarRunner.RunPairChecked(plan, Input(), 2, evidence, stop.Token); throw new Exception("stop lost"); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
        Check(evidence.Lanes.All(lane => lane.ByCaller.Count == 0), "work after cancellation");
        try { ScalarRunner.RunPairChecked(plan, Input(), 4, new()); throw new Exception("bad limit"); }
        catch (ArgumentOutOfRangeException) { }

        evidence = new PairEvidence();
        Check(Outcome(() => ScalarRunner.RunPairChecked(plan, Input() with { Type = "Other" }, 2, evidence))
            .Equals(InvalidValue) && evidence.Lanes.All(l => l.ByCaller.Count == 0), "invalid input admitted");
        using var single = CpuExecution.Limit(1);
        int caller = Environment.CurrentManagedThreadId;
        byte[] am = [2, 4], pm = [3, 5];
        var observed = new PairEvidence((_, _) =>
        {
            Check(Environment.CurrentManagedThreadId == caller, "ambient ceiling ignored");
            am[0] = pm[0] = 0;
        });
        Check((int)ScalarRunner.RunPairChecked(plan, Input(am: am, pm: pm), 2, observed) == 140 &&
            observed.InlineReason == null && am[0] == 0, "snapshot or ambient limit");
        Shared(plan, observed, "Div", 2, 0, parent);
    }
}
