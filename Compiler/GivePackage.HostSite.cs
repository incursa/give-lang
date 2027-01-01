// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    /// <summary>Map a provider occurrence in this exact package to its editable
    /// source. A provider and slot without a unique enclosing body are unmapped.
    /// The caller must discard this evidence when any source or pin changes.</summary>
    public CallSourceSite? HostSite(string provider, int slot)
    {
        if (slot <= 0 || model == null || string.IsNullOrEmpty(provider) ||
            !provider.StartsWith("host.", StringComparison.Ordinal)) return null;
        NamedPlan? owner = null;
        foreach (var body in model.Definitions)
        {
            if (body.Plan.Steps.Length < slot || body.Plan.Steps[slot - 1].Activity.Name != provider) continue;
            if (owner != null) return null;
            owner = body;
        }
        if (owner == null) return null;

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CallSourceSite? result = null;
        foreach (var (unit, pinned, definitions) in CallUnits())
        {
            if (pinned) continue;
            foreach (var file in unit.Files)
                if (!paths.Add(file.Source.Path)) return null;
            foreach (var definition in definitions)
            {
                if (definition.Name != owner.Name) continue;
                if (result != null || !definition.Plans.IsValueCreated ||
                    definition.Plans.Value is not [var emitted] || emitted.Name != owner.Name ||
                    DataCompiler.GetCallCoordinates(emitted.Plan) is not { } coordinates) return null;
                // A warm bind can reuse a byte-identical body. Coordinates
                // must belong to this build, even when the model is shared.
                if (!ReferenceEquals(emitted.Plan, owner.Plan) &&
                    PlanDocument.WriteEntry(emitted) != PlanDocument.WriteEntry(owner)) return null;
                result = LocateInvocation(unit, owner.Name, provider, slot, coordinates);
                if (result == null) return null;
            }
        }
        return result;
    }

    // Compile-time evidence for one exported root only. It cannot identify
    // a run, activation or visit. Each returned slot is local to the original
    // declaration, before expansion, including the outermost call.
    internal ImmutableArray<CallSourceSite> HostPath(string entry, string provider, int slot) =>
        HostPaths(entry, provider, [slot]) is [var path] ? path : [];

    // Resolve one group of pending reads using the same expansion. The caller
    // supplies the actual generated slots in occurrence order, not lexical order.
    internal ImmutableArray<ImmutableArray<CallSourceSite>> HostPaths(string entry, string provider,
        IReadOnlyList<int> slots)
    {
        if (model == null || string.IsNullOrEmpty(entry) || !model.Exports.Contains(entry) || slots.Count == 0 ||
            string.IsNullOrEmpty(provider) || !provider.StartsWith("host.", StringComparison.Ordinal)) return [];
        var root = model.Definitions.FirstOrDefault(d => d.Name == entry);
        if (root == null || slots.Any(slot => slot <= 0 || slot > root.Plan.Steps.Length ||
            root.Plan.Steps[slot - 1].Activity.Name != provider)) return [];

        // Read only plans this package has already emitted. A pinned library
        // can supply an unrelated pure callee, never an editable location.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var editable = new Dictionary<string, GiveUnit>(StringComparer.Ordinal);
        var raw = new Dictionary<string, NamedPlan>(StringComparer.Ordinal);
        foreach (var (unit, pinned, definitions) in CallUnits())
        {
            if (!pinned)
                foreach (var file in unit.Files)
                    if (!files.Add(file.Source.Path)) return [];
            foreach (var definition in definitions)
            {
                if (!definition.Plans.IsValueCreated) continue;
                var parts = definition.Plans.Value;
                foreach (var body in parts)
                    if (!raw.TryAdd(body.Name, body)) return [];
                if (!pinned && parts is [var one] && one.Name == definition.Name)
                    editable.Add(one.Name, unit);
            }
        }

        // Replay the exact compiler pass on demand. A current wire plan can
        // outlive the text that first produced it. Never attach a file or
        // coordinates to a reused model, even on a byte-identical edit.
        var origins = new HostOrigins(provider);
        if (!raw.ContainsKey(entry)) return [];
        NamedPlan expanded;
        try { expanded = ExpandEffectful(raw, [entry], origins)[entry]; }
        catch (InvalidDataException)
        {
            // A partial set of editable plans cannot establish the expansion.
            // Leave the already linked request available for inspection.
            return [];
        }
        if (!ReferenceEquals(expanded.Plan, root.Plan) &&
            PlanDocument.WriteEntry(expanded) != PlanDocument.WriteEntry(root)) return [];

        var result = ImmutableArray.CreateBuilder<ImmutableArray<CallSourceSite>>(slots.Count);
        foreach (int slot in slots)
        {
            var path = Resolve(entry, slot);
            if (path.IsEmpty) return [];
            result.Add(path);
        }
        return result.MoveToImmutable();

        ImmutableArray<CallSourceSite> Resolve(string method, int slot)
        {
            var path = ImmutableArray.CreateBuilder<CallSourceSite>();
            while (editable.TryGetValue(method, out var unit))
            {
                var plan = raw[method].Plan;
                var (original, child) = origins.Lookup(method, slot);
                if (original <= 0 || original > plan.Steps.Length ||
                    DataCompiler.GetCallCoordinates(plan) is not { } coords) return [];
                var operation = plan.Steps[original - 1].Activity.Name;
                if (LocateInvocation(unit, method, operation, original, coords) is not { } site) return [];
                path.Add(site);
                if (child == 0) return operation == provider ? path.ToImmutable() : [];
                if (!operation.StartsWith("call.", StringComparison.Ordinal)) return [];
                method = operation[5..];
                slot = child;
            }
            return [];
        }
    }

    private sealed class HostOrigins(string provider)
    {
        // A copied host step belongs either to the original instruction
        // itself, or to one call and a slot in its expanded callee.
        private readonly Dictionary<(string, int), (int, int)> origins = [];

        internal void Record(string method, int slot, string operation, int original, int child)
        {
            if (operation == provider) origins.Add((method, slot), (original, child));
        }

        internal (int Original, int Child) Lookup(string method, int slot) =>
            origins.GetValueOrDefault((method, slot), (slot, 0));
    }

    private static CallSourceSite? LocateInvocation(GiveUnit unit, string method, string operation, int slot,
        DataCompiler.CallCoordinates coordinates)
    {
        var match = coordinates.Sites.FirstOrDefault(site => site.Slot == slot);
        if (match.Span.Length == 0 || coordinates.Sites.Any(other =>
            other.Slot != slot && other.Span == match.Span)) return null;
        int offset = 0;
        foreach (var file in unit.Files)
        {
            var source = file.Source;
            if (coordinates.Declaration.Start >= offset + source.Text.Length)
            {
                offset += source.Text.Length + 1;
                continue;
            }
            if (string.IsNullOrWhiteSpace(source.Path) || match.Span.Start < offset ||
                match.Span.End > offset + source.Text.Length) return null;
            var local = new TextSpan(match.Span.Start - offset, match.Span.Length);
            foreach (var fn in file.Root.Functions)
            {
                if (fn.Name.Span.Start + offset != coordinates.Declaration.Start ||
                    fn.Name.Span.Length != coordinates.Declaration.Length || unit.Name + "." + fn.Name.Text != method)
                    continue;
                foreach (var node in fn.DescendantNodes())
                    if (node is InvocationSyntax { IsMember: false } call && node.Span == local &&
                        (operation == "host." + unit.Name + "." + call.Name.Text ||
                         operation.StartsWith("call.", StringComparison.Ordinal) &&
                         operation.EndsWith("." + call.Name.Text, StringComparison.Ordinal)))
                        return new(method, slot, source, local);
            }
            return null;
        }
        return null;
    }
}
