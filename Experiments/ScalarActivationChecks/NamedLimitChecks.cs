// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static Func<string, string, ScalarPlan> HandlingLink(params SourceText[] files)
    {
        var source = GiveModule.Create("Handling", [.. files]);
        var bytes = source.Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        ScalarPlan Link(string text, string file)
        {
            var caller = SyntaxTree.ParseGiveText(new SourceText(text, file));
            string Wire(GiveModule module) => module.Link(caller).Plan().Scalar!.Write();
            string wire = Wire(pin);
            Check(Wire(source) == wire, file + " source vs pin");
            return ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
        }
        return Link;
    }

    private static void NamedLimits(Func<string, SourceText> load, byte[] local, byte[] remote)
    {
        var Link = HandlingLink(load("Handling.gv"), load("Limits.gv"));
        var mixed = Picks(local, remote, 5, 3, 1, 2, 480, 4);
        foreach (string name in new[] { "NamedLimits.gv", "HelperLimits.gv" })
        {
            string text = load(name).Text;
            var plan = Link(text, name);
            string wire = plan.Write();
            Console.WriteLine($"Stable selections in {name}");
            VerifyPicks(plan, local, remote, 5, 3, 1, 2, 480, 312, 0, 4, selected: true);
            VerifyPicks(plan, local, remote, 5, 3, 1, 2, 480, 474, safety: 5, selected: true);
            VerifyPicks(plan, local, remote, 5, 3, 1, 2, 480, 312, 1, 4, selected: true);
            int cases = 0;
            foreach (int safety in new[] { int.MinValue, -1, 0, 3, 4, 5, 6, int.MaxValue })
            foreach (var (left, right) in new[] { (5, 3), (3, 5), (4, 4), (int.MinValue, int.MaxValue) })
            foreach (int minutes in new[] { 0, 30, 456, 457, 480, 520, 521, int.MaxValue - 456 })
            {
                VerifyPicks(plan, local, remote, left, right, 1, 2, minutes, safety: safety, selected: true);
                cases += 2;
            }
            SpendingObserver(plan, mixed, 312, [32, 24]);
            var seen = Gated("named limit reuse", plan, mixed, 2, 312, rates: false, inspect: (lane, e) =>
            {
                if (e.Phase == IterationPhase.Visit && e.Visits == 1)
                    Check(Comparisons(plan, lane) == 0, "early limit execution");
            });
            CheckLimits(plan, seen, 54);
            var none = OrderedFilter(plan, Picks([], [], 5, 3, 1, 2, 480, 4), 0);
            Check(Comparisons(plan, none.Lanes[0]) == 0, "empty queue read limit");
            Check(plan.Write() == wire, "named limits changed wire");
            Console.WriteLine($"    {cases} comparisons, two executed selectors, 54 capture hits, empty queues zero selectors");
        }

        string named = load("NamedLimits.gv").Text;
        const string remoteExpr = "if (jobs.safety < jobs.maxRemote) { jobs.safety } else { jobs.maxRemote }";
        ScalarPlan Remote(string expr) => Link(named.Replace(remoteExpr, expr), "NamedLimits.gv");
        var conditional = Remote("if (jobs.safety >= jobs.maxRemote) { jobs.maxRemote } else { 1 / (jobs.setup - 1) }");
        Gated("dormant bad arm", conditional, mixed, 2, 312, rates: false, first: 1);
        OrderedFilter(conditional, Picks(local, remote, 5, 6, 1, 2, 480, 4), DivisionByZero);
        var exhausted = OrderedFilter(conditional, Picks(local, remote, 5, 6, 1, 2, 9, 4), 9, 1);
        Check(Comparisons(conditional, exhausted.Lanes[0]) == 1, "exhaustion demanded second selector");
        OrderedFilter(conditional, Picks(local, remote, 5, 6, 1, int.MaxValue, 480, 4), Overflow, 1);
        OrderedFilter(Remote("if (used < jobs.minutes) { jobs.maxRemote } else { jobs.safety }"), mixed, 312);
        // Use the larger field, not a hard-coded minimum or the test operand.
        OrderedFilter(Remote("if (jobs.safety > jobs.maxRemote) { jobs.safety } else { jobs.maxRemote }"), mixed, 312);
        MiddleLoop(load("WithDelays.gv").Text, s => Link(s, "WithDelays.gv"),
            Link(load("Report.gv").Text, "Report.gv"), mixed);
        PrerequisiteChecks(load("Adjusted.gv").Text, s => Link(s, "Adjusted.gv"), local, remote);
        Workshop(load("Workshop.gv").Text, s => Link(s, "Workshop.gv"), local, remote);
        SpareChecks(load("Spare.gv").Text, s => Link(s, "Spare.gv"), local, remote);
        MinimumChecks(load("Minimum.gv").Text, s => Link(s, "Minimum.gv"), local, remote);
        AllowanceChecks(load, local, remote);
    }

    private static int[] LimitSelections(ScalarPlan plan) =>
        plan.Body.Steps.Select(s => s.Activity)
            .Where(a => a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal))
            .SelectMany(a => a.Inputs.Skip(2))
            .Where(i => plan.Body.Steps[i - 1].Activity.Form == Form.Select).ToArray();

    private static int Comparisons(ScalarPlan plan, LoopMeasurement lane) =>
        LimitSelections(plan).Sum(id => lane.Parent!.Executions[plan.Body.Steps[id - 1].Activity.Inputs[0]]);

    private static void CheckLimits(ScalarPlan plan, PairEvidence seen, int hits)
    {
        var selects = LimitSelections(plan);
        Check(selects.Length == 2 && seen.Lanes.All(l => Comparisons(plan, l) == 1) &&
            seen.Lanes.Sum(l => selects.Sum(id => l.Parent!.Hits[id])) == hits, "selection execution or reuse");
    }
}
