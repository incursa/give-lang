// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace TranslationChecks;

// A caller can quote the time for a route and separately validate
// an individual bin. The compiler cannot simplify away a validator.
internal static class RouteCases
{
    private const string Quote = """
        namespace Dispatch;
        import Locations;

        private int Check(int number) { return BinId(number).number; }
        public int Confirm(int number) { return Check(number); }

        private const int[] Slots = Append(Append(Append(Append(Append(int[](),0),1),2),3),4);
        public int Minutes(int stops) {
            return if (stops >= 0 && stops < Count(Slots)) { Slots[stops] * 15 } else { -1 };
        }
        """;

    private static SourceText Read(string path)
    {
        using var stream = typeof(RouteCases).Assembly.GetManifestResourceStream("Route." + path)
            ?? throw new Exception($"Missing route fixture {path}");
        using var reader = new StreamReader(stream);
        return new(reader.ReadToEnd(), path);
    }

    private static GiveModule Pin(SourceText source)
    {
        var wire = GiveModule.Create(source).Write();
        return GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    }

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        var picking = Read("Picking.gv");
        var sets = Read("Set.gv");
        var locations = Read("Locations.gv");
        var ordinal = new GiveTheorems([Read("Ordinals.gv")]).Model;
        string[] roots = ["Picking.main", "Dispatch.Confirm", "Dispatch.Minutes"];

        EntryPackage Build(SourceText owner, string quote = Quote)
        {
            var jobs = new SourceText(quote, "Dispatch.gv");
            var model = new GivePackage([picking, jobs, owner, sets], entries: [.. roots]).Model;
            var pinned = new GivePackage([picking, jobs], modules: [Pin(sets), Pin(owner)], entries: [.. roots]).Model;
            if (!model.Write().SequenceEqual(pinned.Write())) throw new Exception("Route pin mismatch");
            return GiveSpecialization.Apply(EntryPackage.Read(model.Write()));
        }

        Report Check(string name, EntryPackage a, EntryPackage b, Verdict expected,
            int first = 3, int fuel = 65536, int bytes = 2 << 20)
        {
            var left = a.Write();
            var right = b.Write();
            var result = Validation.Check(left, right, fuel, bytes, first);
            emit("route-" + name, left, right, result);
            if (result.Verdict != expected || result.Reason.Contains("contradicted", StringComparison.Ordinal) ||
                result.InconclusivePairs != 0 || (expected == Verdict.Proved) != (result.UnchangedCompletionRoots != null))
                throw new Exception($"Unexpected route verdict for {name}: {result}");
            return result;
        }

        var before = Build(locations);
        var after = EntryPackage.Read(GiveSpecialization.Apply(before, ordinal).Write());
        var proof = Check("time", before, after, Verdict.Proved);
        if (proof.IdentityReads is not [{ Entry: "Dispatch.Minutes", Count: 5, Low: 0, High: 4, Operation: "Copy" }] ||
            !proof.UnchangedCompletionRoots!.Order(StringComparer.Ordinal).SequenceEqual(["Dispatch.Confirm", "Picking.main"]) ||
            proof.DifferentialPairs != 3 * 39)
            throw new Exception("Expected one eliminated read and two unchanged route closures.");

        // Exercise the same two calls that an application composes. The graph
        // argument for Minutes also covers all inputs outside this example.
        foreach (var package in new[] { before, after })
        {
            var entries = package.Link([.. roots], []);
            EntryRunner Runner(string name) => new(entries[name], (_, _) => throw new Exception("Unexpected provider"));
            var stops = Runner("Picking.main");
            var minutes = Runner("Dispatch.Minutes");
            foreach (int next in new[] { 7, 8, 12, 12345 })
            {
                int expected = next is 7 or 12 ? 45 : 60;
                if ((int)minutes.RunChecked([stops.RunChecked([next])]) != expected)
                    throw new Exception("Wrong route duration");
            }
        }

        // The two clients share a private validator. No default probe uses
        // this number. An unchanged caller alone is insufficient evidence.
        var changed = new SourceText(locations.Text.Replace("number > 0", "number > 0 && number != 12345",
            StringComparison.Ordinal), locations.Path);
        var revised = GiveSpecialization.Apply(Build(changed), ordinal);
        static string Body(EntryPackage package, string name) =>
            PlanDocument.Write([package.Definitions.Single(d => d.Name == name)]);
        if (roots.Any(name => Body(after, name) != Body(revised, name)) ||
            Body(after, "Locations.Valid") == Body(revised, "Locations.Valid"))
            throw new Exception("Expected a changed validator under unchanged callers");
        var missed = Check("rare-validator", before, revised, Verdict.Unknown);
        if (missed.DifferentialPairs != proof.DifferentialPairs || !missed.Reason.Contains("completion closure", StringComparison.Ordinal))
            throw new Exception("An untested validator change must block the closure proof.");
        if (Check("bad-validator", before, revised, Verdict.Counterexample, first: 12345).Witness is not
            { Input: 12345, After.Outcome: "Contract" })
            throw new Exception("Expected a checked validator witness");

        // Position four is not sampled either. Require every row to satisfy
        // the theorem before replacing any access, even on a sibling export.
        var wrong = Build(locations, Quote.Replace(",4);", ",44);", StringComparison.Ordinal));
        if (!GiveSpecialization.Apply(wrong, ordinal).Write().SequenceEqual(wrong.Write()))
            throw new Exception("A nonordinal column was rewritten");
        Check("rare-slot", wrong, after, Verdict.Unknown);
        if (Check("bad-slot", wrong, after, Verdict.Counterexample, first: 4).Witness is not
            { Entry: "Dispatch.Minutes", Input: 4, Before.Outcome: "value 660", After.Outcome: "value 60" })
            throw new Exception("Expected a checked price witness");
        // The same first-fault samples cannot establish nominal provenance
        // or the order of two prerequisites that happen to succeed here.
        EntryPackage Alter(Func<Activity, Activity> edit)
        {
            var model = new EntryPackage([.. after.Definitions.Select(d => new NamedPlan(d.Name,
                Plan.Create([.. d.Plan.Steps.Select(s => edit(s.Activity))], d.Plan.Result)))], after.Exports);
            if (model.Write().SequenceEqual(after.Write())) throw new Exception("Ineffective closure edit");
            return model;
        }
        var owner = Alter(a => a with { Type = a.Type.Replace("@unit.Locations", "@unit.Zones", StringComparison.Ordinal) });
        Check("owner", before, owner, Verdict.Unknown);
        var reordered = Alter(a => a.Name == "CountAppend" && a.After.Length > 1
            ? a with { After = [.. a.After.Reverse()] } : a);
        Check("prerequisites", before, reordered, Verdict.Unknown);
        if (Check("fuel", before, after, Verdict.Unknown, fuel: 1).Reason != "completion scan budget" ||
            Check("literal", before, after, Verdict.Unknown, bytes: 1).Reason != "completion closure changed or exceeded budget")
            throw new Exception("Missing completion budget debit");
    }
}
