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
    private static void Warehouse()
    {
        Console.WriteLine("Warehouse picks, separate queue limits on one saved program");
        static SourceText Load(string name) => new(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "warehouse", name)), name);
        var source = GiveModule.Create("Handling", [Load("Handling.gv")]);
        var bytes = source.Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        ScalarPlan Link(SourceText file)
        {
            var caller = SyntaxTree.ParseGiveText(file);
            string Wire(GiveModule module) => module.Link(caller).Plan().Scalar!.Write();
            string wire = Wire(pin);
            Check(Wire(source) == wire, file.Path + " source vs pin");
            return ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
        }
        var plan = Link(Load("Queues.gv"));
        string original = plan.Write();
        void Verify(byte[] local, byte[] remote, int left, int right, int setup, int unit,
            int minutes, object? answer = null, int? first = null) =>
            VerifyPicks(plan, local, remote, left, right, setup, unit, minutes, answer, first);

        byte[] a = [4, 0, 5, 2], b = [3, 7, 1];
        Verify(a, b, 4, 3, 2, 3, 90, 38, 0);
        Verify(a, b, 4, 7, 2, 3, 90, 61);
        Verify(a, b, 4, 7, 2, 3, 126, 61, 1);
        Verify(a, b, 4, 3, 2, 4, 90, 48);
        Verify(a, b, 4, 3, 2, 3, 30, 22);
        Verify([255], [1], 4, 3, 2, 10_000_000, 100_000_000, 10_000_002);
        Verify([255], [1], 255, 3, 2, 10_000_000, 100_000_000, Overflow);
        Verify([1], [1], 1, 1, int.MaxValue, 1, 100, Overflow);
        Verify(a, b, 4, 3, 2, 3, 90, 38, 1);
        // One eight-hour shift. Letting both queues spend independently
        // after raising the local cap would consume 488 of 480 minutes.
        byte[] local = Enumerable.Repeat(new byte[] { 4, 5, 5, 4 }, 8).SelectMany(row => row).ToArray();
        byte[] remote = Enumerable.Repeat((byte)3, 24).ToArray();
        Verify(local, remote, 4, 3, 1, 2, 480, 312, 0);
        Verify(local, remote, 5, 3, 1, 2, 480, 474);
        Verify(local, remote, 5, 3, 1, 2, 521, 488, 1);
        Verify(local, remote, 4, 3, 1, 2, 480, 312, 1);

        int cases = 0;
        foreach (int left in new[] { 0, 4, 5, 255 })
        foreach (int right in new[] { 0, 3, 7, int.MaxValue })
        foreach (int minutes in new[] { 0, 30, 89, 90, 125, 126, int.MaxValue })
        foreach (var (setup, unit) in new[] { (2, 3), (2, 4), (5, 0), (0, 1), (1, int.MaxValue) })
        {
            Verify(a, b, left, right, setup, unit, minutes);
            cases += 2;
        }
        Check(plan.Write() == original, "warehouse plan changed");
        Console.WriteLine($"    {cases} warehouse comparisons on reopened pin");
        var file = Load("Constrained.gv");
        Constraints(Link(file), file.Text, s => Link(new SourceText(s, file.Path)), local, remote);
        NamedLimits(Load, local, remote);
    }

    private static PublishedRecord Picks(byte[] local, byte[] remote, int left, int right, int setup,
        int unit, int minutes, int? safety)
    {
        var fields = new Dictionary<string, object>
        {
            ["remote"] = remote, ["local"] = local, ["minutes"] = minutes,
            ["maxRemote"] = right, ["maxLocal"] = left, ["setup"] = setup, ["perUnit"] = unit
        };
        if (safety.HasValue) fields.Add("safety", safety.Value);
        return new("Worklist", fields);
    }

    private static void VerifyPicks(ScalarPlan plan, byte[] local, byte[] remote, int left, int right,
        int setup, int unit, int minutes, object? answer = null, int? first = null, int? safety = null,
        bool either = false, bool selected = false)
    {
        // A separate sequential reference. Zero entries are placeholders.
        // Oversize picks are skipped, an unaffordable pick ends its queue.
        int prices = 0, accepted = 0;
        object Reference()
        {
            int remaining = minutes;
            foreach (var (queue, cap) in new[] { (local, left), (remote, right) })
            foreach (byte count in queue)
            {
                if (remaining <= 0) break;
                bool allowed = count <= cap;
                if (safety is int shared)
                    allowed = either ? allowed || count <= shared : allowed && count <= shared;
                if (count == 0 || !allowed) continue;
                prices++;
                int duration = checked(setup + unit * count);
                if (duration > remaining) break;
                remaining = checked(remaining - duration);
                accepted++;
            }
            return checked(minutes - remaining);
        }
        var expected = Outcome(Reference);
        var input = Picks(local, remote, left, right, setup, unit, minutes, safety);
        string context = $"queue caps {left}/{right}, setup {setup}, unit {unit}, minutes {minutes}";
        Check((answer == null || answer.Equals(expected)) &&
            Outcome(() => ScalarRunner.RunChecked(plan, input)).Equals(expected), context + " reference");
        // Independent bound for the nonnegative time model. A negative
        // threshold is deliberately left unrefined in this proof.
        static int Upper(int cap) => cap is >= 0 and <= 255 ? cap : 255;
        int Effective(int cap) => safety is not int shared ? Upper(cap) :
            selected ? Upper(Math.Min(shared, cap)) :
            either ? Math.Max(Upper(shared), Upper(cap)) : Math.Min(Upper(shared), Upper(cap));
        long PerPick(int cap) => setup + (long)unit * Effective(cap);
        long bound = local.Length * PerPick(left) + remote.Length * PerPick(right);
        if (safety is int sharedCap)
        {
            string Policy(int equipment) => sharedCap == equipment ? "tie" :
                (sharedCap < equipment) != either ? "safety" : "equipment";
            string rule = either ? "either allowed" : "both required";
            context = $"{rule}, safety {sharedCap}, {context}, " +
                $"effective {Effective(left)}/{Effective(right)} ({Policy(left)}/{Policy(right)})";
        }
        foreach (int workers in new[] { 1, 2 })
        {
            bool split = workers == 2 && local.Length != 0 && remote.Length != 0 &&
                bound < minutes && bound + minutes <= int.MaxValue;
            var seen = new PairEvidence();
            object actual = Outcome(() => ScalarRunner.RunPairChecked(plan, input, workers, seen));
            Check(expected.Equals(actual) && seen.StateEdge.HasValue && (seen.InlineReason == null) == split &&
                seen.DeltaBound == (split ? new DeltaLimit(bound, 1) : null), $"{context} got {actual} {seen.DeltaBound}");
            if (workers == 2 && minutes > 0 && PerPick(left) <= int.MaxValue && PerPick(right) <= int.MaxValue)
                Check(seen.Candidate is { } proof && proof.Left == new DeltaLimit(PerPick(left), 1) &&
                    proof.Right == new DeltaLimit(PerPick(right), 1) && proof.Total == new DeltaLimit(bound, 1),
                    $"{context} incorrect candidate {seen.Candidate}");
            int attempts = 0, updates = 0;
            foreach (var (site, counts) in seen.Lanes.SelectMany(l => l.ByCaller))
            {
                var step = Step(plan, site);
                int state = step.Steps.First().Activity.Id;
                foreach (var row in step.Steps)
                {
                    var op = row.Activity;
                    if (op.Name == "Mul") attempts += counts.Executions[op.Id];
                    if (op.Name == "Add" && op.Inputs[0] == state) updates += counts.Executions[op.Id];
                }
            }
            Check(prices == attempts && accepted == updates, context + " price or acceptance count");
            if (workers != 2 || answer == null) continue;
            string reason = seen.Candidate is { } candidate
                ? $"per pick {candidate.Left.Numerator}/{candidate.Right.Numerator}, bound {candidate.Total.Numerator}"
                : "unproven";
            string detail = $"{context}, {reason}, {attempts} priced, {updates} accepted";
            if (first != null)
            {
                Check(split, context + " overlap expected");
                Gated(detail, plan, input, workers, answer, rates: false, first: first, meet: 2);
            }
            else Console.WriteLine($"  {detail}, {(split ? "eligible" : "ordered")} -> {actual}");
        }
    }
}
