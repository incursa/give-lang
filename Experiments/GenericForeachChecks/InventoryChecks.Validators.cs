// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private const string Wrapper = "private record Offcut { Inches length; int tag; }";
    private const string Forward =
        "private Offcut Pass(Offcut x){return x;} private Inches Forward(Offcut x){return x.length;}";
    private const string Outer = "private record Offcut { Inches length; int tag; requires Check; }" +
        "private bool Check(Inches length, int tag){return length.amount > 2;}";
    private static SourceText Offcut(string declarations, string body, bool serial = false) =>
        Caller("namespace Stock;\nimport Length;\n" + declarations + "\n" + LocalPredicate +
            "\npublic " + (serial ? "serial " : "") + "int main(int n){" + body + "}");

    // Use one local namespace for a demand reference. Rename only the imported
    // validator, so the caller keeps its own unrelated predicate of the same name.
    private static SourceText Local(SourceText client, SourceText supplier) =>
        Caller(client.Text.Replace("import Length;", supplier.Text
            .Replace("namespace Length;", "").Replace(" Valid", " OwnerValidator")));

    private async Task Validators()
    {
        var variants = new (string Name, string Declarations, string Body, bool Serial)[]
        {
            ("convert", Wrapper, "return ToTenths(Offcut(Inches(n),42).length);", false),
            ("amount", Wrapper, "return Offcut(Inches(n),42).length.amount;", false),
            ("tag", Wrapper, "return Offcut(Inches(n),42).tag;", false),
            ("serial tag", Wrapper, "return Offcut(Inches(n),42).tag;", true),
            ("guard", Wrapper, "return if(n>0){Offcut(Inches(n),42).length.amount}else{77};", false),
            ("forward", Wrapper + Forward, "var cut=Pass(Offcut(Inches(n),17));return Forward(cut).amount;", false),
            ("fallback", Wrapper, "return Recover(Offcut(Inches(n),42),Offcut(Inches(24),22)).length.amount;", false),
            ("sibling", Wrapper, "return Offcut(Inches(n),1/0).length.amount;", false),
            ("serial sibling", Wrapper, "return Offcut(Inches(n),1/0).length.amount;", true),
            ("recover sibling", Wrapper, "return Recover(Offcut(Inches(n),1/0),Offcut(Inches(20),2)).length.amount;", false),
            ("error", Wrapper, "var a=Attempt(Offcut(Inches(n),42));return a.error;", false),
            ("value", Wrapper, "var a=Attempt(Offcut(Inches(n),42));return a.value.length.amount;", false),
            ("outer validator", Outer, "return Offcut(Inches(n),42).tag;", false)
        };
        foreach (var variant in variants)
        {
            var client = Offcut(variant.Declarations, variant.Body, variant.Serial);
            GivePackage? previous = null;
            var accepted = Rule("amount>0");
            foreach (int? limit in new int?[] { null, 0, 10 })
            {
                var unit = limit == null ? length : limit == 0 ? accepted : Rule("amount>10");
                var local = new GivePackage([Local(client, unit)], entries: [Entry]).Model;
                var reference = new EntryRunner(local.Link([Entry], [])[Entry], (_, _) => throw new Exception("Host."));
                var source = new GivePackage([client, unit], previous, entries: [Entry]);
                previous = source;
                var sealedUnit = new GivePackage([client], modules: [Pin("Length", unit)], entries: [Entry]);
                Check(source.Model.Write().SequenceEqual(sealedUnit.Model.Write()), "Stale " + variant.Name);
                object Expected(int n)
                {
                    object answer;
                    try { answer = reference.RunChecked([n]); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { answer = failure.ToString(); }
                    if (variant.Name == "amount")
                        Check(answer.Equals(limit is int k && n <= k ? (object)"Contract" : n),
                            "Constructor check was confused with the conversion precondition.");
                    if (variant.Name == "tag") Check(answer.Equals(42), "Forced sibling.");
                    if (variant.Name == "outer validator" && n <= 2)
                        Check(answer.Equals("Contract"), "Skipped outer validator.");
                    return answer;
                }
                await Exercise(variant.Name, source.Model, [int.MinValue, -1, 0, 1, 2, 8, 10, 11, 12, 8454660, 8454661],
                    Expected);
            }
            if (variant.Name == "amount")
            {
                var earlier = new GivePackage([client], previous, modules: [Pin("Length", accepted)], entries: [Entry]);
                await Exercise("original predicate", earlier.Model, [0, 8], n => n == 0 ? "Contract" : 8);
            }
        }
    }

    private async Task Constants()
    {
        var unit = Rule("amount>0");
        var module = Pin("Length", unit);
        var client = Offcut(Wrapper + "private const Offcut Pre=Offcut(Inches(8), 7);",
            "return ToTenths(Pre.length)+n+Pre.tag;");
        var selected = new GivePackage([client, unit], entries: [Entry]);
        var pinned = new GivePackage([client], selected, modules: [module], entries: [Entry]);
        Check(selected.Model.Write().SequenceEqual(pinned.Model.Write()) &&
            pinned.Model.Definitions.All(d => d.Name is not ("Length.Valid" or "Stock.Valid")),
            "Validator remained in the frozen plan.");
        await Exercise("private constant", pinned.Model, [0, 7], n => 2039 + n);

        void Match(GiveLinkedBuild a, GiveLinkedBuild b)
        {
            Check(a.Events.SequenceEqual(b.Events) && a.Diagnostic == b.Diagnostic &&
                a.DiagnosticSite == b.DiagnosticSite && a.Truncated == b.Truncated && a.Success == b.Success,
                "Source and pinned compiler evaluations diverged.");
        }
        var tag = Caller(client.Text.Replace("ToTenths(Pre.length)+n+Pre.tag", "Pre.tag"));
        var stricter = Rule("amount>10");
        foreach (var (text, owner, success) in new[]
        {
            (client, unit, true), (tag, unit, true), (tag, stricter, false),
            (Caller(client.Text.Replace("Inches(8)", "Inches(0)")), unit, false),
            (Caller(client.Text.Replace(", 7)", ", 1/0)")), unit, false)
        })
        {
            var sealedOwner = Pin("Length", owner);
            var full = GivePackage.TraceBuild(text, owner);
            Match(full, GivePackage.TraceBuild(text, sealedOwner));
            Check(full.Success == success && full.Events.Count(v => v.Event.Operation == "call.Length.Valid") == 1 &&
                full.Events.All(v => v.Event.Function != "main") &&
                full.Events.Count(v => v.Event is { Initializer: "Pre", Operation: "Freeze" }) == (success ? 1 : 0),
                "Private storage did not freeze exactly once on success.");
            if (!success)
                Check(full.Diagnostic?.Code == "GV2015" && full.DiagnosticSite is { Document: 0 } &&
                    full.Events[^1].Event.Operation == "Diagnostic", "Lost initializer diagnostic.");
            foreach (int cap in new[] { 1, full.Events.Length - 1, full.Events.Length })
            {
                var clipped = GivePackage.TraceBuild(text, owner, cap);
                Match(clipped, GivePackage.TraceBuild(text, sealedOwner, cap));
                Check(clipped.Events.SequenceEqual(full.Events.Take(cap)) && clipped.Diagnostic == full.Diagnostic &&
                    clipped.Truncated == (cap < full.Events.Length), "Recording limit affected evaluation.");
            }
        }
        Reject(() => new GivePackage([client, stricter], selected, entries: [Entry]), "GV2015");
        // Offcut holds two int leaves. The other four bytes belong to TenthsPerInch.
        var local = Local(client, unit);
        foreach (var limits in new[] { new GiveConstantLimits(Slots: 10), new(Slots: 11),
                     new(OutputBytes: 11), new(OutputBytes: 12) })
        {
            var budget = new GiveBuildBudget { Constants = limits };
            var report = GivePackage.TraceBuild(client, unit, budget: budget);
            Match(report, GivePackage.TraceBuild(client, module, budget: budget));
            bool fits = limits.Slots >= 11 && limits.OutputBytes >= 12;
            Check(report.Success == fits && (fits || report.Diagnostic?.Code == "GV2080"), "Work budget changed.");
            foreach (var sources in new[] { new[] { local }, new[] { client, unit } })
            {
                GivePackage Build() => new([.. sources], selected, entries: [Entry], budget: budget);
                if (fits) _ = Build();
                else Reject(() => Build(), "GV2080");
            }
        }
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try
        {
            _ = GivePackage.TraceBuild(client, unit, budget: new GiveBuildBudget { Cancellation = stop.Token });
            throw new Exception("Ignored canceled build.");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { checks++; }
    }
}
