// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class GiveSpecialization
{
    private sealed record Shape(string Type, int Width, Dictionary<int, int> Offsets);

    // A field's identity is its original projection in the full nominal port,
    // including its owner. A retained use in any caller keeps the field for
    // every constructor. Public, foreign and locked layouts stay intact.
    private static EntryPackage Slim(EntryPackage package, HashSet<string> locked)
    {
        var unused = EntryDemand.UnusedLeaves(package);
        var fixedPorts = new HashSet<string>(StringComparer.Ordinal);
        var records = new Dictionary<string, (RecordLayout Layout, string Origin)>(StringComparer.Ordinal);
        void Register(string type, bool keep)
        {
            if (unused.IsEmpty || !type.StartsWith("record.", StringComparison.Ordinal)) return;
            if (keep ? fixedPorts.Contains(type) : records.ContainsKey(type)) return;
            foreach (var (port, layout, origin) in RecordLayout.Ports(type))
            {
                records.TryAdd(port, (layout, origin));
                if (keep) fixedPorts.Add(port);
            }
        }
        foreach (string name in package.Exports)
        {
            var root = package.Analyze(name);
            Register(root.Output, true);
            foreach (string input in root.Inputs) Register(input, true);
        }
        foreach (var (name, plan) in package.Definitions)
            foreach (var step in plan.Steps)
                Register(step.Activity.Type, locked.Contains(name));

        var shapes = new Dictionary<string, Shape>(StringComparer.Ordinal);
        Shape Shrink(string type)
        {
            if (shapes.TryGetValue(type, out var cached)) return cached;
            var (layout, origin) = records[type];
            var offsets = new Dictionary<int, int>();
            int width = 0;
            var descriptor = new StringBuilder("record.").Append(layout.Name);
            foreach (var f in layout.Fields)
            {
                int span = f.Child?.Leaves.Length ?? 1;
                if (!fixedPorts.Contains(type) &&
                    Enumerable.Range(f.Offset, span).All(i => unused.Contains((type, i)))) continue;
                offsets.Add(f.Offset, width);
                descriptor.Append('.').Append(f.Name).Append('.');
                if (f.Child != null)
                {
                    var child = Shrink(f.Port);
                    descriptor.Append(RecordLayout.NestedField(child.Type, origin));
                    width += child.Width;
                }
                else
                {
                    descriptor.Append(f.Type);
                    width++;
                }
            }
            // Products must remain nonempty, even if an entire producer can
            // be discarded by compaction in the enclosing product.
            if (width == 0) throw new InvalidDataException("An observed record must have a retained field.");
            return shapes[type] = new(descriptor.Append(origin).ToString(), width, offsets);
        }

        foreach (string type in records.Keys) Shrink(type);
        return PruneInputs(package, locked, shapes, records);
    }

    // Capturing a product in a loop can introduce one projection per leaf
    // in the caller, even when the step reads only some of them. Rewrite
    // callees before callers so the old projections and their actuals can
    // disappear together. State and item belong to the loop, never to us.
    private static EntryPackage PruneInputs(EntryPackage package, HashSet<string> locked,
        Dictionary<string, Shape> shapes,
        Dictionary<string, (RecordLayout Layout, string Origin)> records)
    {
        var fixedInputs = package.Exports.ToHashSet(StringComparer.Ordinal);
        // A fold can share an ordinary definition with a direct call. Its
        // state and item remain in the signature even if the step ignores one.
        if (package.UsesRetainedFolds)
            foreach (var definition in package.Definitions)
            foreach (var step in definition.Plan.Steps)
                if (ScalarPlan.FoldName(step.Activity.Name) is { } fold) fixedInputs.Add(fold);
        var ranges = new HashSet<string>(StringComparer.Ordinal);
        if (package.UsesCountedRanges)
            foreach (var definition in package.Definitions)
            foreach (var step in definition.Plan.Steps)
                if (Iteration.IsRange(step.Activity.Name)) ranges.Add(Iteration.StepName(step.Activity.Name)!);
        var parameters = new Dictionary<string, bool[]>(StringComparer.Ordinal);
        var rewritten = new Dictionary<string, Plan>(StringComparer.Ordinal);
        // Each verified summary contains its distinct transitive dependencies.
        // A child necessarily has fewer than its parent in the acyclic graph.
        var bodies = package.Exports.Select(package.Analyze).SelectMany(s => s.Dependencies.Append(s))
            .DistinctBy(s => s.Name).OrderBy(s => s.Dependencies.Length);
        foreach (var body in bodies)
        {
            if (locked.Contains(body.Name)) continue;
            var plan = body.Plan;
            var activities = new Activity[plan.Steps.Length];
            bool changed = false;
            List<int>? obsolete = null;
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                string? target = EntryRegistry.DefinitionTarget(a.Name);
                if (target != null && parameters.TryGetValue(target, out var mask))
                    a = a with { Inputs = [.. a.Inputs.Where((_, i) => mask[i + 1])] };
                if (shapes.Count != 0 && a.Name.StartsWith("Field.", StringComparison.Ordinal))
                {
                    string port = plan.Steps[a.Inputs[0] - 1].Activity.Type;
                    int offset = int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                    if (!shapes[port].Offsets.TryGetValue(offset, out int index))
                        (obsolete ??= []).Add(a.Id);
                    else if (offset != index)
                        a = a with { Name = "Field." + index.ToString(CultureInfo.InvariantCulture) };
                }
                if (shapes.TryGetValue(a.Type, out var shape) && shape.Type != a.Type)
                {
                    var fields = records[a.Type].Layout.Fields;
                    if (a.Name == "Record")
                        a = a with { Inputs = [.. a.Inputs.Where((_, i) => shape.Offsets.ContainsKey(fields[i].Offset))] };
                    a = a with { Type = shape.Type };
                }
                changed |= !ReferenceEquals(a, step.Activity);
                activities[a.Id - 1] = a;
            }

            int keep = fixedInputs.Contains(body.Name) ? body.Inputs.Length :
                ranges.Contains(body.Name) ? 3 :
                activities[plan.Result - 1].Name is "IterationResult" or "BlockResult" ? 2 : 0;
            var live = Live(activities, plan.Result, null, keep);
            // Never let an old offset silently address a new field. A still
            // referenced projection vetoes this layout change.
            if (obsolete != null && obsolete.Any(id => live[id])) return package;
            if (live.AsSpan(1, body.Inputs.Length).Contains(false)) parameters.Add(body.Name, live);
            if (changed || live.AsSpan(1).Contains(false))
                rewritten.Add(body.Name, Compact(activities, plan.Result, live: live));
        }
        return rewritten.Count == 0 ? package :
            Rebuild(package, (name, plan) => rewritten.GetValueOrDefault(name, plan));
    }
}
