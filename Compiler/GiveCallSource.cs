// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Compiler.SafetyIntervals;

namespace Monad.Compiler;

/// <summary>One owning call or the introducing operation in an immutable compiler file.
/// Span is local to Source, in UTF-16 code units. Paths are opaque file labels.</summary>
public sealed record CallSourceSite(string Method, int Slot, SourceText Source, TextSpan Span);

/// <summary>Source evidence belongs to one build. Discard it on any edit,
/// including changes in other files. Never use a path string as identity.</summary>
public sealed class CallSourceReport
{
    private readonly WeakReference<GivePackage> snapshot;
    private readonly ImmutableDictionary<int, ImmutableArray<CallSourceSite>> paths;
    public CallSafetyReport Report { get; }

    internal CallSourceReport(GivePackage package, CallSafetyReport report,
        ImmutableDictionary<int, ImmutableArray<CallSourceSite>>? locations = null)
    {
        snapshot = new(package);
        Report = report;
        paths = locations ?? ImmutableDictionary<int, ImmutableArray<CallSourceSite>>.Empty;
    }

    /// <summary>Retrieve only the checked escaping path of a witnessed partition,
    /// in order from outer call to producer. Pass the current build object.</summary>
    public bool TryGetPath(GivePackage current, int partition, out ImmutableArray<CallSourceSite> path)
    {
        path = [];
        if (!snapshot.TryGetTarget(out var original) || !ReferenceEquals(original, current) ||
            !paths.TryGetValue(partition, out var found)) return false;
        path = found;
        return true;
    }
}

public static partial class DataCompiler
{
    // Store coordinates only. Keeping a model alive must never retain a binder,
    // a package, source text or even another plan. A split changes slot numbering.
    internal sealed record CallCoordinates(TextSpan Declaration, ImmutableArray<(int Slot, TextSpan Span)> Sites);
    private static readonly ConditionalWeakTable<Plan, CallCoordinates> callCoordinates = new();
    internal static CallCoordinates? GetCallCoordinates(Plan plan) =>
        callCoordinates.TryGetValue(plan, out var found) ? found : null;

    private static ImmutableArray<NamedPlan> RecordCallSites(Definition fn, ImmutableArray<NamedPlan> emitted, TextSpan[]? expanded)
    {
        if (emitted is not [var body] || fn.IsLambda || fn.IsStep || fn.Syntax.ConstantKeyword != null ||
            fn.Syntax.DeclaringType != null || fn.Syntax.ClosedLabel != null) return emitted;
        ImmutableArray<(int, TextSpan)>.Builder? sites = null;
        for (int i = 0; i < (expanded?.Length ?? fn.Steps.Count); i++)
        {
            int slot = fn.Parameters.Length + i + 1;
            var operation = body.Plan.Steps[slot - 1].Activity.Name;
            if (operation is "Div" or "Add" or "Sub" or "Require" || operation.StartsWith("call.", StringComparison.Ordinal) ||
                operation.StartsWith("host.", StringComparison.Ordinal))
                (sites ??= ImmutableArray.CreateBuilder<(int, TextSpan)>()).Add((slot, expanded?[i] ?? fn.Steps[i].Span));
        }
        if (sites != null) callCoordinates.Add(body.Plan, new(fn.Syntax.Name.Span, sites.ToImmutable()));
        return emitted;
    }
}

public sealed partial class GivePackage
{
    internal IEnumerable<(GiveUnit Unit, bool Pinned, ImmutableArray<DataCompiler.DeferredBody> Bodies)> CallUnits()
    {
        foreach (var unit in units.Values) yield return (unit.Syntax, unit.Pinned, unit.Plans);
    }
}

public static partial class GiveCallSafety
{
    /// <summary>Analyze directly from a bound source snapshot. Proof, replay and
    /// mapping share one budget. Unavailable origins discard the entire source report.</summary>
    public static CallSourceReport AnalyzeSource(GivePackage snapshot, string entry,
        ImmutableArray<SafetyRange> domain, int budget = 50000)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        try
        {
            if (budget is < 0 or > 500000) throw new Unknown("Invalid analysis budget.");
            var model = snapshot.Model;
            return new Query(model, model.Analyze(entry), budget).Map(snapshot, domain);
        }
        catch (Exception e) when (e is InvalidDataException or Unknown)
        {
            return new(snapshot, new(entry, domain, SafetyVerdict.Unknown, [], [], e.Message));
        }
    }

    private sealed partial class Query
    {
        private Dictionary<int, ImmutableArray<EntryFaultSite>>? checkedPaths;

        public CallSourceReport Map(GivePackage snapshot, ImmutableArray<SafetyRange> domain)
        {
            checkedPaths = [];
            var report = Check(domain);
            if (checkedPaths.Count == 0) return new(snapshot, report);

            var wanted = checkedPaths.Values.SelectMany(path => path).ToHashSet();
            var found = new Dictionary<EntryFaultSite, CallSourceSite>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var methods = wanted.Select(site => site.Method).ToHashSet(StringComparer.Ordinal);
            foreach (var (unit, pinned, definitions) in snapshot.CallUnits())
            {
                Spend();
                // A sealed module has diagnostic labels only. They cannot
                // supply evidence or obscure an editable file with that label.
                if (pinned) continue;
                foreach (var file in unit.Files)
                {
                    Spend(1 + file.Source.Path.Length);
                    if (!names.Add(file.Source.Path)) throw new Unknown("Ambiguous source path.");
                }
                foreach (var definition in definitions)
                {
                    Spend();
                    if (!methods.Contains(definition.Name) || !definition.Plans.IsValueCreated ||
                        definition.Plans.Value is not [var emitted] || emitted.Name != definition.Name ||
                        DataCompiler.GetCallCoordinates(emitted.Plan) is not { } coords) continue;
                    // Emit can reuse an older, byte-equivalent model after an edit.
                    // Take spans from this build's materialized plan only.
                    var plan = bodies[emitted.Name].Plan;
                    Spend(costs[emitted.Name]);
                    if (!Equivalent(plan, emitted.Plan)) throw new Unknown("Mismatched source plan.");
                    Locate(unit, emitted, coords, wanted, found);
                }
            }

            var paths = ImmutableDictionary.CreateBuilder<int, ImmutableArray<CallSourceSite>>();
            for (int i = 0; i < report.Cover.Length; i++)
            {
                var leaf = report.Cover[i];
                if (leaf.Witness == null) continue;
                var path = checkedPaths[leaf.RootCase];
                Spend(path.Length);
                if (path.Any(s => !found.ContainsKey(s)))
                    throw new Unknown("Expected direct source evidence for every checked call and failure.");
                paths.Add(i, [.. path.Select(s => found[s])]);
            }
            return new(snapshot, report, paths.ToImmutable());
        }

        private static bool Equivalent(Plan x, Plan y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x.Result != y.Result || x.Steps.Length != y.Steps.Length ||
                !x.Roots.SequenceEqual(y.Roots)) return false;
            for (int i = 0; i < x.Steps.Length; i++)
            {
                var a = x.Steps[i].Activity;
                var b = y.Steps[i].Activity;
                if (!a.Inputs.SequenceEqual(b.Inputs) || !a.Guards.SequenceEqual(b.Guards) ||
                    !a.After.SequenceEqual(b.After) || (a with { Inputs = b.Inputs, Guards = b.Guards, After = b.After }) != b)
                    return false;
            }
            return true;
        }

        private void Locate(GiveUnit unit, NamedPlan body, DataCompiler.CallCoordinates coords,
            HashSet<EntryFaultSite> wanted, Dictionary<EntryFaultSite, CallSourceSite> found)
        {
            int offset = 0;
            foreach (var file in unit.Files)
            {
                Spend();
                var source = file.Source;
                if (coords.Declaration.Start >= offset + source.Text.Length)
                {
                    offset += source.Text.Length + 1;
                    continue;
                }
                if (coords.Declaration.Start < offset || coords.Declaration.End > offset + source.Text.Length ||
                    string.IsNullOrWhiteSpace(source.Path)) return;
                foreach (var fn in file.Root.Functions)
                {
                    Spend();
                    if (fn.Name.Span.Start + offset != coords.Declaration.Start ||
                        fn.Name.Span.Length != coords.Declaration.Length || unit.Name + "." + fn.Name.Text != body.Name)
                        continue;
                    var candidates = new Dictionary<TextSpan, EntryFaultSite>();
                    foreach (var (slot, span) in coords.Sites)
                    {
                        var key = new EntryFaultSite(body.Name, slot);
                        if (span.Length == 0 || span.Start < offset + fn.Span.Start || span.End > offset + fn.Span.End)
                            continue;
                        var local = new TextSpan(span.Start - offset, span.Length);
                        if (!candidates.TryAdd(local, key) && (wanted.Contains(key) || wanted.Contains(candidates[local])))
                            throw new Unknown("Ambiguous operation span.");
                    }
                    foreach (var node in fn.DescendantNodes())
                    {
                        Spend();
                        if (!candidates.TryGetValue(node.Span, out var key) || !wanted.Contains(key)) continue;
                        string operation = body.Plan.Steps[key.Slot - 1].Activity.Name;
                        if (Direct(fn, node, operation) && !found.TryAdd(key, new(body.Name, key.Slot, source, node.Span)))
                            throw new Unknown("Ambiguous source expression.");
                    }
                    return;
                }
                return;
            }
        }

        // A lowering span can also point at a synthetic gate or a declaration.
        // Demand a matching node in the original file, without reparsing text.
        private static bool Direct(FunctionSyntax fn, SyntaxNode node, string operation) => node switch
        {
            BinaryExpressionSyntax expr => (operation, expr.Operator.Kind) is
                ("Div", TokenKind.Slash) or ("Add", TokenKind.Plus) or ("Sub", TokenKind.Minus),
            UnaryExpressionSyntax expr => operation == "Sub" && expr.Operator.Kind == TokenKind.Minus,
            InvocationSyntax { IsMember: false } call => operation == "Require"
                ? call.Name.Text == "Require" : operation.StartsWith("call.", StringComparison.Ordinal)
                    && operation.EndsWith("." + call.Name.Text, StringComparison.Ordinal),
            ConditionSyntax condition => operation == "Require" &&
                (ReferenceEquals(fn.Requires, condition) || ReferenceEquals(fn.Ensures, condition)),
            _ => false
        };
    }
}
