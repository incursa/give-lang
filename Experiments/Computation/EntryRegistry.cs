// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;

namespace Monad.Computation;

/// <summary>One definition's open analysis, shared by all callers. Dependencies and host
/// requirements include dormant declarations. Slots are possible demand, never a schedule.</summary>
public sealed record EntrySummary(string Name, Plan Plan, ImmutableArray<string> Inputs, string Output,
    ImmutableArray<int> Slots, ImmutableArray<int> RequiredArguments,
    ImmutableArray<EntrySummary> Dependencies, ImmutableArray<HostRequirement> Requirements)
{
    // Derived for all dependencies, including dormant calls into a linked
    // scalar composition. A private step must not conceal nested iteration.
    internal bool ReachesIteration { get; init; }
    internal bool ReachesScalarFold { get; init; }
    // A closure can share a named step at arbitrarily many sites.
    internal ImmutableArray<string> FoldSteps { get; init; } = [];
    // Indexed by requested construction or leaf, then formal parameter. Zero means
    // unrelated. The analysis is recomputed from plans, never deserialized.
    internal ImmutableArray<ImmutableArray<BigInteger>> ProjectedArguments { get; init; }
}

/// <summary>Approved host declarations for one root. Invocation state belongs to the executor.</summary>
public sealed record LinkedEntry(EntrySummary Entry, ImmutableDictionary<string, HostBinding> Bindings)
{
    public ScalarComposition? Library { get; internal init; }
    // A public record can be copied with a different Entry. Publication is
    // valid only for the actual summary approved at link time.
    internal EntrySummary? ApprovedResult { get; init; }
    // Entries from one Link share a lifetime, never serialized as a resource.
    public object Application { get; internal init; } = new();
}

/// <summary>Ordinal, qualified names in one immutable definition snapshot. Analyze before
/// choosing application roots or host providers. No application-wide execution graph.</summary>
public sealed class EntryRegistry
{
    private readonly ImmutableDictionary<string, EntrySummary> summaries;

    internal ScalarComposition? Library { get; }
    internal bool UsesWideRecords { get; }
    internal bool UsesLocalProducts { get; }
    internal bool UsesCountedRanges { get; }
    internal bool UsesForeignFields { get; }
    internal bool HasTextConstants { get; }
    internal bool UsesLongFormat { get; }
    internal bool UsesIteration { get; }
    internal bool UsesCharacters { get; }
    internal bool UsesRecovery { get; }
    internal bool UsesPrimitives { get; }
    internal bool UsesBlocks { get; }
    internal bool UsesLocalViews { get; }
    internal int TextBytes { get; }
    internal int ConstantBytes { get; }
    internal bool HasByteConstants { get; }
    internal bool UsesRetainedFolds { get; }
    internal bool UsesArrayLengths { get; }
    internal bool UsesTextRanges { get; }
    internal bool UsesColumns { get; }
    internal bool HasLineConstants { get; }
    public EntryRegistry(ImmutableArray<NamedPlan> definitions, ScalarComposition? library = null)
        : this(definitions, null, library) { }

    /// <summary>Replace the definition set. Reuse a summary only if every body in
    /// its dependency closure is unchanged. Bindings are always linked separately.</summary>
    public EntryRegistry Update(ImmutableArray<NamedPlan> definitions) => new(definitions, this, Library);

    private EntryRegistry(ImmutableArray<NamedPlan> definitions, EntryRegistry? previous, ScalarComposition? library)
    {
        Library = library;
        if (definitions.IsDefaultOrEmpty)
            throw new InvalidDataException("Expected at least one definition.");
        var plans = new Dictionary<string, Plan>(StringComparer.Ordinal);
        foreach (var item in definitions)
        {
            if (item?.Plan == null || !Qualified(item.Name) || !plans.TryAdd(item.Name, item.Plan))
                throw new InvalidDataException($"Invalid or duplicate definition '{item?.Name}'.");
            if (item.Plan.UninterpretedOperations)
                throw new InvalidDataException($"Generic operation names in '{item.Name}' cannot become entry intrinsics.");
        }

        // A linked scalar's private views were already legal. Only this
        // registry's own bodies need a different entry reader.
        UsesRetainedFolds = plans.Values.Any(p => p.Steps.Any(s => ScalarPlan.FoldName(s.Activity.Name) != null));
        UsesBlocks = library?.UsesBlocks == true || plans.Values.Any(Iteration.UsesBlocks);
        UsesIteration = library?.UsesIteration == true || plans.Values.Any(p => Iteration.Uses(p) || Iteration.IsStep(p));
        UsesLocalViews = plans.Values.Any(p => p.Steps.Any(s => s.Activity.Type == "view"));
        UsesLongFormat = library?.UsesLongFormat == true || plans.Values.Any(ScalarPlan.FormatsLong);
        HasByteConstants = library?.HasByteConstants == true || plans.Values.Any(p => p.HasByteConstants);
        UsesCountedRanges = library?.UsesCountedRanges == true || plans.Values.Any(Iteration.UsesRanges);
        UsesArrayLengths = library?.UsesArrayLengths == true || plans.Values.Any(p => p.UsesArrayLengths);
        UsesTextRanges = library?.UsesTextRanges == true || plans.Values.Any(p => p.UsesTextRanges);
        UsesColumns = library?.UsesColumns == true || plans.Values.Any(p => p.UsesColumns);
        HasLineConstants = library?.HasLineConstants == true || plans.Values.Any(p => p.HasLineConstants);
        HasTextConstants = library?.HasTextConstants == true || plans.Values.Any(p => p.HasTextConstants);
        TextBytes = TextConstants.Total((library?.TextBytes ?? 0) + plans.Values.Sum(p => (long)p.TextBytes));
        ConstantBytes = ByteConstant.Total((library?.ConstantBytes ?? 0) + plans.Values.Sum(p => (long)p.ConstantBytes));

        var records = new Dictionary<string, (RecordLayout Layout, string Origin)>(StringComparer.Ordinal);
        void IncludePort(string port)
        {
            if (records.ContainsKey(port)) return;
            foreach (var (key, layout, origin) in RecordLayout.Ports(port)) records[key] = (layout, origin);
        }
        if (library != null)
            foreach (var key in library.Entries.Keys)
            {
                if (library.InputPort(key) is { } input && input.StartsWith("record.", StringComparison.Ordinal))
                    IncludePort(input);
                var output = library.OutputPort(key);
                if (output.StartsWith("record.", StringComparison.Ordinal)) IncludePort(output);
            }

        // A local product is an invocation-private tuple of producers. Its
        // namespace suffix cannot be a SHA-256 origin or an unpinned scalar port.
        // Each nominal name has exactly one layout throughout the package.
        var local = new Dictionary<(string Owner, string Name), string>();
        foreach (var plan in plans.Values)
        foreach (var step in plan.Steps)
        {
            string port = step.Activity.Type;
            if (!port.StartsWith("record.", StringComparison.Ordinal) || records.ContainsKey(port)) continue;
            int split = port.IndexOf("@unit.", StringComparison.Ordinal);
            if (split < 0 || split != port.IndexOf('@') || !ScalarComposition.Qualified(port[(split + 6)..]))
                throw new InvalidDataException($"Unknown record port '{port}'.");
            foreach (var (key, layout, owner) in RecordLayout.Ports(port))
            {
                var identity = (owner, layout.Name);
                if (!local.TryAdd(identity, key) && local[identity] != key)
                    throw new InvalidDataException("Conflicting local record layouts.");
                records[key] = (layout, owner);
            }
        }
        UsesCharacters = library?.UsesCharacters == true || plans.Values.Any(Iteration.UsesCharacters);
        // Scalar parts already support recovery. Only an observation in a
        // retained definition needs this additional capability.
        UsesRecovery = plans.Values.Any(p => p.Steps.Any(s => IsObservation(s.Activity.Name)));
        UsesPrimitives = library?.UsesPrimitives == true || plans.Values.Any(Integral.Uses) ||
            records.Values.Any(p => p.Layout.Leaves.Any(Integral.Extended));
        UsesLocalProducts = local.Count != 0;
        UsesForeignFields = records.Values.Any(r => r.Layout.HasUnitOverrides);
        UsesWideRecords = library?.UsesWideRecords == true || records.Values.Any(r => r.Layout.Extended);

        var complete = ImmutableDictionary.CreateBuilder<string, EntrySummary>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);

        if (previous != null)
        {
            // Reuse by immutable plan identity. Replaying an equivalent but freshly
            // constructed Plan is safe and deliberately conservative.
            bool Same(EntrySummary old) => plans.GetValueOrDefault(old.Name) == old.Plan;
            foreach (var old in previous.summaries.Values)
                if (Same(old) && old.Dependencies.All(Same))
                {
                    complete.Add(old.Name, old);

                }
        }
        // Visit an untrusted call DAG without native recursion. The number
        // of distinct definitions already bounds every acyclic path.
        var pending = new Stack<(string Name, int Next)>();
        foreach (var root in plans.Keys)
        {
            if (complete.ContainsKey(root)) continue;
            pending.Push((root, 0));
            while (pending.TryPop(out var frame))
            {
                if (!plans.TryGetValue(frame.Name, out var plan))
                    throw new InvalidDataException($"Missing definition '{frame.Name}'.");
                if (frame.Next == 0 && !active.Add(frame.Name))
                    throw new InvalidDataException($"Cycle at '{frame.Name}'.");
                int i = frame.Next;
                for (; i < plan.Steps.Length; ++i)
                {
                    var op = plan.Steps[i].Activity.Name;
                    string? target = DefinitionTarget(op);
                    if (target == null || complete.ContainsKey(target)) continue;
                    pending.Push((frame.Name, i + 1));
                    pending.Push((target, 0));
                    break;
                }
                if (i == plan.Steps.Length) Visit(frame.Name);
            }
        }
        summaries = complete.ToImmutable();

        EntrySummary Visit(string name)
        {
            if (complete.TryGetValue(name, out var existing)) return existing;
            if (!plans.TryGetValue(name, out var plan)) throw new InvalidDataException($"Missing definition '{name}'.");
            var dependencies = new Dictionary<string, EntrySummary>(StringComparer.Ordinal);
            var requirements = new Dictionary<string, HostRequirement>(StringComparer.Ordinal);
            var calls = new Dictionary<int, EntrySummary>();
            bool reachesIteration = Iteration.Uses(plan);
            bool reachesScalarFold = false;
            HashSet<string>? folds = null;
            string Type(int id) => plan.Steps[id - 1].Activity.Type;

            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                void Require(bool valid)
                {
                    if (!valid) throw new InvalidDataException($"Invalid operation '{a.Name}' at {name} slot {a.Id}.");
                }
                // A borrow belongs to this frame, never to a port. Check even
                // dormant definitions and unused parameters before linking.
                if (a.Type == "view" && (a.Form == Form.Argument || a.Id == plan.Result))
                    throw new InvalidDataException($"A borrowed view cannot cross '{name}'. Return Retain(view) for owned bytes.");
                if (a.Name is "IterationResult" or "BlockResult")
                {
                    Require(Iteration.ValidResult(plan, a, [.. a.Inputs.Select(Type)]));
                    Require(a.Name == "BlockResult" || !reachesIteration);
                    _ = Iteration.Effects(plan);
                    continue;
                }
                bool state = Iteration.Locals(a.Type);
                Require(!state || a.Id != plan.Result && (a.Name == "BlockState" || Iteration.StepName(a.Name) != null ||
                    a.Id == 1 && a.Form == Form.Argument && Iteration.IsBlock(plan)));
                Require((state || LocalType(a.Type) || records.ContainsKey(a.Type)) &&
                    a.Guards.All(g => Type(Math.Abs(g)) == "int"));
                ImmutableArray<string> inputs = [.. a.Inputs.Select(Type)];
                switch (a.Form)
                {
                    case Form.Argument: Require(a.Name == "Parameter"); break;
                    case Form.Constant: Require(Integral.ValidConstant(a)); break;
                    case Form.Select: Require(a.Name == "Select" && inputs[0] == "int"); break;
                    case Form.Apply when a.Name == "BlockState" || a.Name.StartsWith("BlockField.", StringComparison.Ordinal):
                        Require(Iteration.StateOperation(a, inputs.AsSpan()));
                        break;
                    case Form.Apply when a.Name == "RecordReady":
                        Require(a.Effect == Effect.Pure && a.Type == "int" && inputs is [var item] && records.ContainsKey(item));
                        break;
                    case Form.Apply when a.Name == "Record":
                        Require(a.Effect == Effect.Pure && records.TryGetValue(a.Type, out var product) &&
                            product.Origin.StartsWith("@unit.", StringComparison.Ordinal) &&
                            inputs.SequenceEqual(product.Layout.Fields.Select(field => field.Port)));
                        break;
                    case Form.Apply when DefinitionTarget(a.Name) is { } target:
                        var child = complete[target];
                        reachesIteration |= child.ReachesIteration;
                        reachesScalarFold |= child.ReachesScalarFold;
                        foreach (string nested in child.FoldSteps) IncludeFold(nested);
                        if (ScalarPlan.FoldName(a.Name) != null)
                        {
                            // Validate the whole step closure, even behind a
                            // false guard. No host authority or nested loop
                            // may hide in a helper or a linked scalar route.
                            Require(a.Effect == Effect.Pure && a.Groups.IsDefault && a.Resource == null &&
                                inputs is [var foldSource, var seed] && seed == a.Type &&
                                foldSource == (a.Name.StartsWith("Fold.", StringComparison.Ordinal) ? "int" : "bytes") &&
                                child.Inputs is [var stateType, "int"] && stateType == seed && child.Output == seed &&
                                child.Requirements.IsEmpty && !child.ReachesIteration && !child.ReachesScalarFold &&
                                child.FoldSteps.IsEmpty && (ValueType(seed) && seed != "lines" ||
                                    records.TryGetValue(seed, out var row) && row.Origin.StartsWith("@unit.", StringComparison.Ordinal) &&
                                    row.Layout.Fields.Length is >= 1 and <= 64 && row.Layout.Fields.All(f => f.Child == null)));
                            IncludeFold(target);
                            reachesIteration = true;
                        }
                        else if (Iteration.StepName(a.Name) != null)
                        {
                            Require(Iteration.Matches(a, inputs.AsSpan(), child.Plan));
                            Require(a.Groups.IsDefault && (a.Effect, a.Resource) == Iteration.Effects(child.Plan));
                        }
                        else
                        {
                            Require(a.Effect == Effect.Pure && child.Output == a.Type && inputs.SequenceEqual(child.Inputs)
                                && child.Requirements.All(r => r.Effect == Effect.Pure));
                            // Only ordinary calls forward argument demand. A
                            // fold needs both source and full initial state.
                            calls.Add(a.Id, child);
                        }
                        if (dependencies.TryAdd(child.Name, child))
                        {
                            foreach (var d in child.Dependencies) dependencies.TryAdd(d.Name, d);
                            foreach (var r in child.Requirements) Include(r);
                        }
                        break;
                    case Form.Apply when a.Name.StartsWith("scalar.", StringComparison.Ordinal):
                        Require(a.Effect == Effect.Pure && library != null);
                        string route = a.Name[7..];
                        Require(library!.OutputPort(route) == a.Type && (library.InputPort(route) is { } input
                            ? inputs is [var source] && input == source : inputs.IsEmpty));
                        var parts = library.Entry(route).Calls;
                        reachesIteration |= parts.Any(part => library.Parts[part].UsesIteration);
                        reachesScalarFold |= parts.Any(part => library.Parts[part].HasFoldSteps);
                        break;
                    case Form.Apply when a.Name.StartsWith("host.", StringComparison.Ordinal):
                        Require(Qualified(a.Name) && ValueType(a.Type) && inputs.All(ValueType));
                        Include(new(a.Name, inputs, a.Type, a.Effect, a.Resource, a.Groups));
                        break;
                    default:
                        Require(a.Effect == Effect.Pure && (inputs.All(LocalType)
                            ? Intrinsic(a.Name, a.Type, inputs)
                            : inputs is [var descriptor] && (a.Name == "Copy" && descriptor == a.Type ||
                                records.TryGetValue(descriptor, out var record) && RecordProjection(a.Name, a.Type, record))));
                        break;
                }
            }
            ImmutableArray<string> parameters = [.. plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument)
                .Select(s => s.Activity.Type)];
            var projections = default(ImmutableArray<ImmutableArray<BigInteger>>);
            var slots = UsesLocalProducts && plan.Steps.Any(s => s.Activity.Type.Contains("@unit.", StringComparison.Ordinal))
                ? ProductDemand.Analyze(plan, calls, parameters.Length, records, out projections)
                : Closure(plan, calls);
            var summary = new EntrySummary(name, plan, parameters, Type(plan.Result), slots,
                [.. slots.Where(i => i <= parameters.Length).Select(i => i - 1)],
                [.. dependencies.Values.OrderBy(d => d.Name, StringComparer.Ordinal)],
                [.. requirements.Values.OrderBy(r => r.Name, StringComparer.Ordinal)])
            {
                ProjectedArguments = projections, ReachesIteration = reachesIteration,
                ReachesScalarFold = reachesScalarFold,
                FoldSteps = folds == null ? [] : [.. folds.Order(StringComparer.Ordinal)]
            };
            active.Remove(name);

            complete.Add(name, summary);
            return summary;

            void IncludeFold(string target)
            {
                folds ??= new(StringComparer.Ordinal);
                if (folds.Add(target) && folds.Count > ScalarPlan.MaxFoldSteps)
                    throw new InvalidDataException($"Expected up to {ScalarPlan.MaxFoldSteps} distinct fold steps from '{name}'.");
            }

            void Include(HostRequirement requirement)
            {
                if (!requirements.TryAdd(requirement.Name, requirement) &&
                    !requirements[requirement.Name].Matches(requirement))
                    throw new InvalidDataException($"Inconsistent requirement '{requirement.Name}' at '{name}'.");
            }
        }
    }

    internal EntrySummary Root(string name, EntryRecordResult? contract = null)
    {
        var summary = Analyze(name);
        if (!summary.Inputs.All(ValueType) || contract == null && !ValueType(summary.Output))
            throw new InvalidDataException("Package record ports are internal to validated calls.");
        if (contract != null && (contract.Name != name || contract.Inputs.IsDefault ||
            !contract.Inputs.SequenceEqual(summary.Inputs) || contract.Output != summary.Output ||
            !RecordLayout.PublicResult(summary.Output, name)))
            throw new InvalidDataException($"Stale or invalid public record result signature for '{name}'.");
        return summary;
    }

    public EntryProof Prove(string name) => new(Analyze(name), Library);
    public EntryProof Prove(string name, int specializationSlots) => new(Analyze(name), Library, specializationSlots);

    public EntrySummary Analyze(string name) =>
        name != null && summaries.TryGetValue(name, out var summary) ? summary :
            throw new InvalidDataException($"Unknown entry '{name}'.");

    public ImmutableDictionary<string, LinkedEntry> Link(ImmutableArray<string> entries,
        ImmutableArray<HostBinding> bindings) => HostBoundary.Link(this, entries, bindings);

    /// <summary>Recheck a public link against the supplied plan closure. An
    /// approved record export cannot be copied onto a different body.</summary>
    public static LinkedEntry Revalidate(LinkedEntry link, out EntryRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.Entry is not { } root || root.Dependencies.IsDefault ||
            root.Dependencies.Any(d => d == null) || link.Bindings == null ||
            link.Bindings.Any(pair => pair.Key != pair.Value?.Contract?.Name))
            throw new InvalidDataException("Malformed linked entry.");
        if (link.ApprovedResult != null && !ReferenceEquals(link.ApprovedResult, root))
            throw new InvalidDataException("Record result approval belongs to a different entry.");
        var contracts = link.ApprovedResult == null ? null :
            ImmutableDictionary<string, EntryRecordResult>.Empty.Add(root.Name, new(root.Name, root.Inputs, root.Output));
        registry = new([new(root.Name, root.Plan),
            .. root.Dependencies.Select(d => new NamedPlan(d.Name, d.Plan))], link.Library);
        var result = HostBoundary.Link(registry, [root.Name], [.. link.Bindings.Values], contracts)[root.Name];
        if (result.Entry.Dependencies.Length != root.Dependencies.Length || result.Bindings.Count != link.Bindings.Count)
            throw new InvalidDataException("Unexpected dependency or host authority.");
        return result with { Application = link.Application };
    }

    private static ImmutableArray<int> Closure(Plan plan, Dictionary<int, EntrySummary> calls) =>
        plan.ReachableSlots(a => calls.TryGetValue(a.Id, out var child)
            ? [.. child.RequiredArguments.Select(index => a.Inputs[index])] : a.Inputs);

    // Both pinned handoffs and local products use leaf offsets for projections.
    private static bool RecordProjection(string name, string type, (RecordLayout Layout, string Origin) record)
    {
        if (!name.StartsWith("Field.", StringComparison.Ordinal) ||
            !int.TryParse(name.AsSpan(6), out int index) || (uint)index >= (uint)record.Layout.Leaves.Length || name != "Field." + index)
            return false;
        return record.Layout.Fields.Any(f => f.Offset == index && f.Port == type);
    }

    private static bool LocalType(string type) => ValueType(type) || type == "view";

    /// <summary>Resolve the named definition edge of a retained operation.
    /// Host and scalar routes have their own validation and link rules.</summary>
    public static string? DefinitionTarget(string operation) =>
        operation.StartsWith("call.", StringComparison.Ordinal) ? operation[5..] :
        Iteration.StepName(operation) ?? ScalarPlan.FoldName(operation);

    public static bool IsObservation(string name) =>
        name is "FailureCode" or "ValueOrDefault" or "Recover" or "OptionalValue";

    // Observations require owned scalars. They cannot extend a borrow or
    // bypass the gates on a private product.
    private static bool Intrinsic(string name, string output, ImmutableArray<string> inputs) =>
        (!IsObservation(name) || ValueType(output) && inputs.All(ValueType)) &&
        ScalarPlan.Valid(name, output, [.. inputs]);

    internal static bool ValueType(string type) => ScalarPlan.IsScalar(type);
    /// <summary>Check the syntax of a qualified route or definition name. This grants no access.</summary>
    public static bool Qualified(string? name) => name != null && name.Contains('.') &&
        ScalarComposition.Qualified(name);
}
