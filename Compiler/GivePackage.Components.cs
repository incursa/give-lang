// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    private enum ComponentBinding { Typed, Data, LocatedData }

    internal sealed class ComponentSelection(string name)
    {
        internal string Name { get; } = name;
        internal ComponentType? Argument;
        internal ComponentType? Result;
    }

    /// <summary>Bind one public, pure function in an editable unit. Verified
    /// dependencies can be supplied as source or pinned modules. This is a
    /// source-level contract and does not extend the entry package format.</summary>
    [RequiresUnreferencedCode(ComponentMapping.Reflection)]
    public static GiveComponent<TInput, TOutput> BindComponent<TInput, TOutput>(
        string name, ImmutableArray<SourceText> sources, ImmutableArray<GiveModule> modules = default,
        GiveBuildBudget? budget = null) =>
        BindSelected<TInput, TOutput>(name, sources, modules, budget, ComponentBinding.Typed, out _);

    /// <summary>Bind data using the source declaration's own public types.
    /// Records use PublishedRecord with the full Give name. The first
    /// source file owns the selected operation and its saved cases.</summary>
    [RequiresUnreferencedCode(ComponentMapping.Reflection)]
    public static GiveComponent<object, object> BindDataComponent(
        string name, SourceText source, ImmutableArray<SourceText> helpers = default,
        ImmutableArray<GiveModule> modules = default, GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (helpers.IsDefault) helpers = [];
        return BindSelected<object, object>(name, [source, .. helpers], modules, budget, ComponentBinding.Data, out _);
    }

    /// <summary>Bind the same component and return exact public declaration
    /// locations for diagnostics. The executable keeps no source references.</summary>
    [RequiresUnreferencedCode(ComponentMapping.Reflection)]
    public static GiveComponent<object, object> BindDataComponent(
        string name, SourceText source, out GiveComponentSources declarations,
        ImmutableArray<SourceText> helpers = default, ImmutableArray<GiveModule> modules = default,
        GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (helpers.IsDefault) helpers = [];
        var result = BindSelected<object, object>(name, [source, .. helpers], modules, budget, ComponentBinding.LocatedData, out var locations);
        declarations = locations!;
        return result;
    }

    [RequiresUnreferencedCode(ComponentMapping.Reflection)]
    private static GiveComponent<TInput, TOutput> BindSelected<TInput, TOutput>(
        string name, ImmutableArray<SourceText> sources, ImmutableArray<GiveModule> modules,
        GiveBuildBudget? budget, ComponentBinding binding, out GiveComponentSources? locations)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        budget ??= new();
        var component = new ComponentSelection(name);
        var bound = new GivePackage(GiveTextMode.Inline, sources, null, null, modules, [name], budget, false,
            component: component);
        if (component.Argument is not { } argument || component.Result is not { } result)
            throw new InvalidDataException($"Expected a typed component '{name}'.");
        bool byName = binding != ComponentBinding.Typed;
        if (byName)
        {
            int dot = name.LastIndexOf('.');
            string member = name[(dot + 1)..];
            var owner = bound.units[name[..dot]];
            if (!owner.Syntax.Files.Any(f => ReferenceEquals(f.Source, sources[0]) && f.Public.Contains(member)
                && f.Root.Functions.Any(fn => fn.Name.Text == member)))
                throw new InvalidDataException($"Select the source file declaring '{name}'.");
        }
        foreach (var part in argument.Types().Concat(result.Types()))
        {
            if (part.Scalar || part.Element != null) continue;
            int split = part.Name.LastIndexOf('.');
            if (!bound.units.TryGetValue(part.Name[..split], out var unit) ||
                !unit.Syntax.Public.Contains(part.Name[(split + 1)..]))
                throw new InvalidDataException($"Expected public record '{part.Name}'.");
        }
        var validators = argument.Types().SelectMany(t => t.Validators).Distinct(StringComparer.Ordinal);
        var plans = SelectPlans(bound.units.Values.SelectMany(u => u.Plans), [name, .. validators], null, null, out _);
        budget.Cancellation.ThrowIfCancellationRequested();
        locations = binding == ComponentBinding.LocatedData
            ? bound.LocateComponent(name, sources[0], argument, result, budget.Cancellation) : null;
        return new(name, new EntryRegistry(plans), argument, result, byName);
    }
}

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Keep the exact binder's identity and layout even when a helper
        // spelling shadows a primitive or a pin owns an array element.
        internal void DescribeComponent(GivePackage.ComponentSelection selection, GivePackage.Export target)
        {
            var fn = target.Signature;
            if (target.HasEffects || fn.MutParameter != null || fn.ConstantKeyword != null ||
                fn.ParameterTypes is not [var parameter] || fn.ReturnType == null)
                throw new InvalidDataException("A typed component requires one ordinary, pure parameter.");
            var known = new Dictionary<string, ComponentType>(StringComparer.Ordinal);
            selection.Argument = Shape(parameter.Text, 0);
            selection.Result = Shape(fn.ReturnType.Text, 0);

            ComponentType Shape(string type, int depth)
            {
                if (known.TryGetValue(type, out var existing)) return existing;
                if (depth > RecordLayout.MaxDepth) throw ComponentType.NestingLimit();
                var port = buildPort!(type);
                if (arrays.TryGetValue(type, out var layout))
                {
                    var child = Shape(layout.Element, depth + 1);
                    if (!arrayOwners.ContainsKey(layout.Element) || layout.Independent == child.Scalar ||
                        !layout.Columns.Select(Name).SequenceEqual(child.Leaves))
                        throw new InvalidDataException("Expected a public array with checked element identity.");
                    return known[type] = new(port, child.Name + "[]", element: child, gates: layout.NestedGates);
                }
                if (!records.TryGetValue(type, out var record)) return known[type] = new(port);
                if (!buildRecordOwners!.TryGetValue(type, out string? owner) ||
                    record.Kind != DeclarationKind.Record || (!record.IsUnion && record.Fields.Any(f => f.IsPrivate)) ||
                    record.BaseType != null || !record.Interfaces.IsEmpty)
                    throw new InvalidDataException($"Expected a public concrete record with public fields for '{type}'.");
                return known[type] = new(port, owner + "." + type,
                    [.. record.Fields.Select(f => (f.Name.Text, Shape(f.Type.Text, depth + 1)))],
                    [.. validators[type].Select(check => buildExternal!.TryGetValue(check, out var external)
                        ? external.Name["call.".Length..] : owner + "." + check.Syntax.BodyName)],
                    alternatives: !record.IsUnion ? default :
                        [.. record.Cases.Select(c => (c.Name.Text, c.Parameters.Select(p => p.Name.Text).ToImmutableArray()))]);
            }
        }
    }
}
