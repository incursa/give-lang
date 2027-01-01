// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Closed execution over one independently approved program and table.
/// Construction validates every window. Requests share only immutable data.</summary>
public sealed class FrozenQueryRunner
{
    private readonly EntryRunner runner;

    public FrozenQueryRunner(FrozenQuery query, FrozenTable table, string approvedPin,
        CancellationToken cancellation = default) : this(query, table, approvedPin, null, cancellation) { }

    /// <summary>Apply collection policy once during admission. Every subsequent
    /// invocation has a fresh optional budget shared by calls and lookups.</summary>
    public FrozenQueryRunner(FrozenQuery query, FrozenTable table, string approvedPin,
        FrozenCollectionLimits? limits, CancellationToken cancellation, int? callLimit = null)
    {
        if (callLimit < 0) throw new ArgumentOutOfRangeException(nameof(callLimit));
        runner = EntryRunner.BindFrozen(query, table, approvedPin, limits, cancellation, callLimit);
        cancellation.ThrowIfCancellationRequested();
    }

    public object Run(object[] inputs, CancellationToken token = default, IterationOptions? iterations = null) =>
        runner.Run(inputs, token, iterations);

    public object RunChecked(object[] inputs, CancellationToken token = default, IterationOptions? iterations = null) =>
        runner.RunChecked(inputs, token, iterations);
}

public sealed partial class EntryRunner
{
    // Only this constructor can classify a lookup as a checked value operation.
    // An ordinary HostBinding or public callback cannot opt into that behavior.
    private readonly bool frozenLookups;
    private EntryRunner(FrozenResolver resolver, int? callLimit)
        : this(resolver.Link, resolver.Invoke, null, 65536, callLimit) => frozenLookups = true;

    internal static EntryRunner BindFrozen(FrozenQuery query, FrozenTable table, string approvedPin,
        FrozenCollectionLimits? limits, CancellationToken cancellation, int? callLimit) =>
        new(new FrozenResolver(query, table, approvedPin, limits, cancellation), callLimit);

    private sealed class FrozenResolver
    {
        public LinkedEntry Link { get; }
        private readonly ImmutableDictionary<string, Func<object[], object>> operations;

        public FrozenResolver(FrozenQuery query, FrozenTable table, string approvedPin,
            FrozenCollectionLimits? limits, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(query);
            cancellation.ThrowIfCancellationRequested();
            // Open validates the pin and every slot, including unused slots,
            // before any approved requirement is linked to a concrete lookup.
            var slots = query.Open(table, approvedPin, limits, cancellation);
            var package = query.Package;
            var entry = query.Entry;
            var requirements = package.Analyze(entry).Requirements;
            var lookups = ImmutableDictionary.CreateBuilder<string, Func<object[], object>>(StringComparer.Ordinal);
            foreach (var requirement in requirements)
            {
                cancellation.ThrowIfCancellationRequested();
                lookups.Add(requirement.Name, Bind(requirement, slots));
            }
            operations = lookups.ToImmutable();
            Link = package.Link([entry], [.. requirements.Select(r => new HostBinding(r))])[entry];
            cancellation.ThrowIfCancellationRequested();
        }

        public object Invoke(HostBinding binding, object[] args) => operations[binding.Contract.Name](args);

        private static Func<object[], object> Bind(HostRequirement port, ImmutableArray<FrozenCollection> slots)
        {
            const string prefix = "host.Tables.C";
            InvalidDataException Invalid() => new($"Unsupported frozen lookup '{port.Name}'.");
            if (port.Effect != Effect.Pure || port.Resource != null || !port.Groups.IsDefault ||
                !port.Name.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
            string[] parts = port.Name[prefix.Length..].Split('.');
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot) ||
                (uint)slot >= slots.Length || parts[0] != slot.ToString(CultureInfo.InvariantCulture)) throw Invalid();

            var collection = slots[slot];
            var schema = collection.Schema;
            string[] path = parts[1..];
            if (path is ["Count"] && port.Inputs.IsEmpty && port.Output == "int") return _ => collection.Count;
            bool array = schema.Kind == FrozenKind.Array;
            if (port.Inputs is not [var key] || key != (array ? "int" : schema.ElementOrKey.Port)) throw Invalid();
            if (path is ["Contains"] && !array && port.Output == "bool") return args => collection.Contains(args[0]);
            if (path is not ["Get", ..] || schema.Kind == FrozenKind.Set) throw Invalid();
            var shape = schema.MapValue ?? schema.ElementOrKey;
            for (int i = 1; i < path.Length; i++) shape = shape.Field(path[i]);
            if (shape.Port != port.Output) throw Invalid();
            return args =>
            {
                object value;
                if (array) value = collection.At((int)args[0]);
                else if (collection.TryGet(args[0], out var found)) value = found;
                else throw new ArgumentOutOfRangeException("key", "Missing frozen map key.");
                for (int i = 1; i < path.Length; i++) value = ((FrozenRow)value)[path[i]];
                return value;
            };
        }
    }
}
