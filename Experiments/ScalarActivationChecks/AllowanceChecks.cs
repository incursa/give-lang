// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;
using static Monad.MapExecution.ScalarFailure;

internal static partial class ShiftChecks
{
    private static void AllowanceChecks(Func<string, SourceText> load, byte[] local, byte[] remote)
    {
        using var three = CpuExecution.Limit(3);
        var caller = load("Allowance.gv");
        var library = load("RepairPolicy.gv");
        var handling = load("Handling.gv");
        var limits = load("Limits.gv");
        var link = HandlingLink(handling, limits, library);
        ScalarPlan Link(string text) => link(text, "Allowance.gv");
        ScalarPlan Edit(string from, string to)
        {
            string edited = library.Text.Replace(from, to, StringComparison.Ordinal);
            Check(edited != library.Text, "missing policy edit");
            return HandlingLink(handling, limits, new SourceText(edited, "RepairPolicy.gv"))(caller.Text, "Allowance.gv");
        }
        var plan = Link(caller.Text);
        var swapped = Link(SwapMiddle(caller.Text));
        string wire = plan.Write();
        Check(wire != swapped.Write(), "missing order variant");
        PublishedRecord Day(int basis, int crew, int tools, int minutes = 600, int unit = 2)
        {
            var jobs = Worklist(local, remote, minutes, unit: unit);
            return jobs with { Fields = new Dictionary<string, object>(jobs.Fields)
                { ["baseMinutes"] = basis, ["crewAllowance"] = crew, ["toolAllowance"] = tools } };
        }

        Console.WriteLine("Repair policy: one linked program, changing base, crew and tools");
        foreach (var (basis, crew, tools) in new[]
        {
            (80, 16, 8), (80, 16, 17), (200, 40, 40), (200, 41, 40),
            (200, 41, 88), (201, 41, 88), (80, 8, 16)
        })
        {
            int minimum = checked(basis + Math.Max(crew, tools));
            bool repairs = minimum <= 288;
            var proof = VerifyWorkshop(plan, Day(basis, crew, tools), repairs ? 326 : 312,
                true, minimum <= 240, repairs ? 4 : 3, 3);
            Check(proof.EarlyEligible == (minimum <= 96) && proof.EntryBound == new DeltaLimit(504, 1) &&
                (proof.EarlyStarted || proof.ContinuationBound == new DeltaLimit(360, 1)), "policy bound");
            VerifyPolicyDemand(plan, proof, 1);
            Console.WriteLine($"  {basis} + max({crew}, {tools}) = {minimum}, " +
                (proof.EarlyEligible ? "eligible at entry" : proof.EligibleSibling != null ?
                    "eligible after local + delay" : repairs ? "repairs after remote" : "repairs skipped") +
                $" -> {(repairs ? 326 : 312)}");
        }

        var early = Day(80, 16, 8);
        var late = Day(200, 39, 40);
        foreach (bool swap in new[] { false, true })
        {
            var p = swap ? swapped : plan;
            foreach (int leader in new[] { 0, 1 })
            {
                ThreeGate(p, swap, leader == 0 ? early : Day(80, 8, 16), leader, expectedValue: 326, remoteVisits: 24);
                WorkshopGate(p, swap, late, leader, false, workers: 3, expected: 326, remoteVisits: 24, bound: 360);
            }
            SpendingObserver(p, early, 326, [32, 3, 24, 3], 3);
        }
        WorkshopGate(plan, false, Day(80, 17, 8), 0, false, expected: 326, remoteVisits: 24, bound: 360);
        ThreeGate(plan, false, early, 0, StopAt.All, 326);
        ThreeGate(plan, false, early, 1, StopAt.Remote, 326);
        VerifyWorkshop(Link(caller.Text.Replace("public int main", "public serial int main")), early,
            326, false, false, workers: 3);

        // Neither the comparison nor the sum is demanded on an earlier
        // return, a failed remote cutoff or a failing remaining-time test.
        var dormant = VerifyWorkshop(plan, Day(int.MaxValue, 1, 0, 144), 144, false, false, 1, 3);
        VerifyPolicyDemand(plan, dormant, 0);
        var bad = Day(int.MaxValue, 1, 0);
        var remoteFault = bad with { Fields = new Dictionary<string, object>(bad.Fields) { ["maxRemote"] = int.MinValue } };
        VerifyPolicyDemand(plan, VerifyWorkshop(plan, remoteFault, Overflow, true, false, 3, 3), 0);
        var remainingFault = bad with { Fields = new Dictionary<string, object>(bad.Fields)
        {
            ["local"] = new byte[] { 1 }, ["remote"] = new byte[] { 1 }, ["minutes"] = int.MaxValue - 1,
            ["setup"] = 0, ["perUnit"] = -1, ["safety"] = 1
        } };
        VerifyPolicyDemand(plan, VerifyWorkshop(plan, remainingFault, Overflow, true, false, 3, 3), 0);
        VerifyPolicyDemand(plan, VerifyWorkshop(plan, bad, Overflow, true, false, 3, 3), 1);
        VerifyWorkshop(plan, Day(int.MinValue, -2, -1), Overflow, true, false, 3, 3);
        VerifyWorkshop(plan, Day(int.MaxValue, int.MinValue, -1), 312, true, false, 3, 3);
        VerifyWorkshop(plan, Day(int.MinValue, int.MaxValue, 0), 326, true, false, workers: 3);

        const string charge = "PickMinutes(jobs.setup, jobs.perUnit, pieces)";
        var risky = Link(caller.Text.Replace(charge, "1 / (pieces - 2)"));
        ThreeGate(risky, false, early, 1, StopAt.ReportFault, remoteVisits: 24);
        VerifyWorkshop(risky, bad, Overflow, true, false, 3, 3);
        VerifyWorkshop(risky, Day(201, 41, 88), 312, true, false, 3, 3);

        // Same public function and executable caller. Only the library
        // changes. Never take a magnitude as a comparison selector.
        var edited = Edit("crew > tools", "crew < tools");
        Check(edited.Write() != wire, "unchanged edited policy");
        var split = Day(80, 16, 209);
        Check(VerifyWorkshop(edited, split, 326, true, true, workers: 3).EarlyEligible, "changed choice");
        VerifyWorkshop(plan, split, 312, true, false, 3, 3);
        var uncertain = Edit("crew > tools", "crew + 1 > tools");
        VerifyWorkshop(uncertain, early, 326, true, false, workers: 3);
        VerifyWorkshop(uncertain, Day(0, int.MaxValue, 0), Overflow, true, false, 3, 3);
        var lazy = Edit("else { tools }", "else { 1 / tools }");
        var skipFault = VerifyWorkshop(lazy, Day(80, 16, 0), 326, true, true, workers: 3);
        int div = lazy.Body.Steps.Single(s => s.Activity.Name == "Div").Activity.Id;
        Check(skipFault.EarlyEligible && skipFault.Lanes.Sum(l => l.Parent!.Executions[div]) == 0,
            "dormant policy fault executed");
        VerifyWorkshop(lazy, Day(80, 0, 0), DivisionByZero, true, false, 3, 3);
        VerifyWorkshop(lazy, Day(80, 0, 2), 326, true, false, workers: 3);
        var scaled = Edit("baseMinutes + allowance", "baseMinutes + allowance * 2");
        Check(VerifyWorkshop(scaled, Day(80, 8, 7), 326, true, true, workers: 3).EarlyEligible,
            "scaled policy at equality");
        VerifyWorkshop(scaled, Day(-1, 1_073_741_824, 8), Overflow, true, false, 3, 3);
        var hidden = Edit("baseMinutes + allowance", "(baseMinutes + allowance) * 0");
        VerifyWorkshop(hidden, bad, Overflow, true, false, 3, 3);
        Console.WriteLine("  changed library, dormant division, uncertain guard and first failure preserved");

        // Compare the two linked callers directly where a literal field
        // can represent the policy answer. A signed magnitude may prove
        // less than the original signed field even for the same answer.
        var direct = HandlingLink(handling, limits)(load("Minimum.gv").Text, "Minimum.gv");
        int cases = 0;
        foreach (int basis in new[] { int.MinValue, -100, 80, 200, int.MaxValue })
        foreach (int crew in new[] { int.MinValue, -4, 16, 41, int.MaxValue })
        foreach (int tools in new[] { int.MinValue, -8, 8, 88, 209 })
        {
            int winner = Math.Max(crew, tools);
            long sum = (long)basis + winner;
            long magnitude = Math.Abs((long)basis) + Math.Abs((long)winner);
            bool fits = sum is >= int.MinValue and <= int.MaxValue;
            bool includeRepairs = fits && sum <= 288;
            object expected = !fits ? Overflow : includeRepairs ? 326 : 312;
            if (fits)
                Check(ScalarRunner.RunChecked(direct, Worklist(local, remote, 600, minimum: (int)sum))
                    .Equals(expected), "downstream field control");
            var input = Day(basis, crew, tools);
            foreach (var p in new[] { plan, swapped })
            foreach (int workers in new[] { 1, 2, 3 })
            {
                var proof = VerifyWorkshop(p, input, expected, workers >= 2, workers >= 2 && magnitude <= 240,
                    includeRepairs ? 4 : 3, workers);
                Check(proof.EarlyEligible == (workers == 3 && magnitude <= 96), "signed policy boundary");
                VerifyPolicyDemand(p, proof, 1);
                cases++;
            }
        }
        Console.WriteLine($"  {cases} signed policy checks, both declarations, 1-3 workers");
        Check(wire == plan.Write(), "saved policy plan changed");
    }

    private static void VerifyPolicyDemand(ScalarPlan p, PairEvidence evidence, int expected)
    {
        var steps = p.Body.Steps.Select(s => s.Activity);
        int compare = steps.Single(a => a.Name == "Greater").Id;
        int sum = steps.First(a => a.Name == "Add").Id;
        foreach (int id in new[] { compare, sum })
            Check(evidence.Lanes.Sum(l => l.Parent!.Executions[id]) == expected, "policy execution count");
    }
}
