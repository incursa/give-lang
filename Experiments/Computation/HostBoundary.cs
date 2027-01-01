// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Computation;

/// <summary>Required signature and authority at one named host operation.</summary>
public sealed record HostRequirement(string Name, ImmutableArray<string> Inputs, string Output,
    Effect Effect, string? Resource = null, ImmutableArray<string> Groups = default)
{
    internal bool Matches(HostRequirement other) => Name == other.Name && Output == other.Output &&
        Effect == other.Effect && Resource == other.Resource && Inputs.SequenceEqual(other.Inputs) &&
        Groups.IsDefault == other.Groups.IsDefault && (Groups.IsDefault ||
            Groups.Order(StringComparer.Ordinal).SequenceEqual(other.Groups.Order(StringComparer.Ordinal)));
}

/// <summary>Scope is the host's application-wide identity for the actual ordered receiver.
/// Hosts must use one arbitration scope for every access to that shared receiver.</summary>
public sealed record HostBinding(HostRequirement Contract, string? Scope = null);

internal static class HostBoundary
{
    internal static ImmutableDictionary<string, LinkedEntry> Link(EntryRegistry registry,
        ImmutableArray<string> entries, ImmutableArray<HostBinding> bindings,
        ImmutableDictionary<string, EntryRecordResult>? results = null)
    {
        if (entries.IsDefaultOrEmpty || bindings.IsDefault)
            throw new InvalidDataException("Expected public entry names and explicit host bindings.");
        var providers = new Dictionary<string, HostBinding>(StringComparer.Ordinal);
        var receivers = new Dictionary<string, (string Scope, bool Grouped)>(StringComparer.Ordinal);
        var scopes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (binding?.Contract is not { } c || !EntryRegistry.Qualified(c.Name) ||
                !c.Name.StartsWith("host.", StringComparison.Ordinal) || !providers.TryAdd(c.Name, binding) ||
                c.Inputs.IsDefault || !c.Inputs.All(EntryRegistry.ValueType) ||
                !EntryRegistry.ValueType(c.Output) || !Enum.IsDefined(c.Effect))
                throw new InvalidDataException("Invalid or duplicate host contract.");
            if (c.Effect != Effect.Ordered)
            {
                if (c.Resource != null || !c.Groups.IsDefault || binding.Scope != null)
                    throw new InvalidDataException($"Unexpected receiver for '{c.Name}'.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(c.Resource) || string.IsNullOrWhiteSpace(binding.Scope) ||
                !c.Groups.IsDefault && (c.Groups.Length is < 1 or > 16 || c.Groups.Any(string.IsNullOrWhiteSpace) ||
                    c.Groups.Distinct(StringComparer.Ordinal).Count() != c.Groups.Length))
                throw new InvalidDataException($"Invalid receiver for '{c.Name}'.");
            var identity = (binding.Scope, !c.Groups.IsDefault);
            if (receivers.TryGetValue(c.Resource, out var prior) && prior != identity ||
                scopes.TryGetValue(binding.Scope, out var alias) && alias != c.Resource)
                throw new InvalidDataException($"Inconsistent host resource identity for '{c.Name}'.");
            receivers[c.Resource] = identity;
            scopes[binding.Scope] = c.Resource;
        }

        var linked = ImmutableDictionary.CreateBuilder<string, LinkedEntry>(StringComparer.Ordinal);
        var application = new object();
        foreach (var name in entries)
        {
            if (name == null) throw new InvalidDataException("Missing entry name.");
            var contract = results?.GetValueOrDefault(name);
            var summary = registry.Root(name, contract);
            var allowed = ImmutableDictionary.CreateBuilder<string, HostBinding>(StringComparer.Ordinal);
            foreach (var requirement in summary.Requirements)
            {
                if (!providers.TryGetValue(requirement.Name, out var binding) ||
                    !requirement.Matches(binding.Contract))
                    throw new InvalidDataException($"Missing or incompatible '{requirement.Name}' for '{name}'.");
                allowed.Add(requirement.Name, binding);
            }
            if (!linked.TryAdd(name, new(summary, allowed.ToImmutable()) {
                Application = application, Library = registry.Library,
                ApprovedResult = contract == null ? null : summary
            }))
                throw new InvalidDataException($"Duplicate entry '{name}'.");
        }
        return linked.ToImmutable();
    }
}
