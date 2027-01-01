// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Advice is requested separately. Nothing here publishes diagnostics,
    // changes the selected profile or supplies constraints to the compiler.
    internal object ExplainDivisionSafety(string? expectedManifest)
    {
        if (Selection != "auto" || package != null || IsFrozen ||
            !Uri.TryCreate(uri, UriKind.Absolute, out var file) || !file.IsFile || file.IsUnc ||
            Path.GetExtension(file.LocalPath) is not (".gv" or ".give"))
            throw new RpcError(-32803, "Use an ordinary standalone Give source in Auto.");
        if (expectedManifest != Manifest)
            throw new RpcError(-32801, "Project changed. Retry with the current manifest.");

        object Unknown(string reason) => new { uri, version, unknownReason = reason, sites = Array.Empty<object>() };
        if (Manifest != null && !diagnostics.IsEmpty) return Unknown(diagnostics[0].Message);
        if (System.Text.Encoding.UTF8.GetByteCount(Source.Text) > 1 << 20)
            return Unknown("Expected source up to 1 MiB.");
        var tree = Manifest != null ? Tree : SyntaxTree.ParseGiveText(Source);
        if (tree.ImportsConsole) return Unknown("Expected a pure scalar main without console operations.");
        var main = DataCompiler.AnalyzeGive(tree);
        if (!main.Diagnostics.IsEmpty) return Unknown(main.Diagnostics[0].Message);
        if (main.Scalar is not { } plan || plan.InputLayout?.Nested == true)
            return Unknown("Expected a scalar main with a flat input.");
        var parameter = tree.Root.Functions.Single(f => f.Name.Text == "main").Parameters;
        string[] types = plan.InputLayout is { } layout ? [.. layout.Leaves] :
            plan.Input is { } type ? [type] : [];
        if (types.Any(t => t is not ("int" or "bool")))
            return Unknown("Only signed int and bool inputs are supported.");
        var report = GiveSafety.Divisions(main, [.. types.Select(t =>
            t == "bool" ? new SafetyRange(0, 1) : new SafetyRange(int.MinValue, int.MaxValue))]);
        if (report.UnknownReason != null) return Unknown(report.UnknownReason);

        object Input(string kind, int i)
        {
            string name = parameter[0].Text;
            if (plan.InputLayout is { } record) name += "." + record.Fields[i].Name;
            return new { name, kind, report.Domain[i].Low, report.Domain[i].High };
        }

        // Return only location-bound evidence. The full partition cover can
        // include many unrelated paths and repeated visits to other operations.
        static object Hazard(DivisionCondition hazard) => new
        {
            failure = hazard.Hazard.ToString(), verdict = hazard.Verdict.ToString(),
            inputs = hazard.Witness?.Inputs
        };
        // A contract or arithmetic failure at another slot must never
        // become a counterexample for the division that propagated it.
        var divisions = report.Sites.Select(s => s.Slot).ToHashSet();
        var earlier = report.Cover.Select(p => p.FirstFailure).OfType<SafetyWitness>()
            .Where(w => !divisions.Contains(w.Slot)).DistinctBy(w => (w.Slot, w.Failure))
            .Select(w => new { w.Slot, range = Range(w.Span), failure = w.Failure.ToString(), w.Inputs });
        var reached = report.Cover.SelectMany(p => p.Visits).CountBy(v => v.Slot).ToDictionary();
        object Site(DivisionSite site) => new
        {
            site.Slot, range = Range(site.Span), dividend = Range(site.DividendSpan), divisor = Range(site.DivisorSpan),
            site.Demanded, reached = reached.GetValueOrDefault(site.Slot),
            zero = site.Demanded ? Hazard(site.Zero) : null, overflow = site.Demanded ? Hazard(site.Overflow) : null
        };
        return new { uri, version, domain = types.Select(Input), partitions = report.Cover.Length, otherFailures = earlier,
            sites = report.Sites.OrderBy(s => s.Span.Start).ThenByDescending(s => s.Span.Length).Select(Site) };
    }
}
