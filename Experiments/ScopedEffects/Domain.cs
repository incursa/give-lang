// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Computation;

// A checked upper bound for this study's unary integer service operations.
// Pin the exact expansion in reviewed metadata, independently of the provider list.
internal sealed record Reference(string Name, string Digest);

internal sealed class Domain
{
    private readonly ImmutableSortedDictionary<string, HostRequirement> members;
    public Reference Id { get; }

    public Domain(string name, ImmutableArray<HostRequirement> claims)
    {
        if (!EntryRegistry.Qualified(name) || claims.IsDefaultOrEmpty || claims.Length > 64)
            throw new InvalidDataException("Invalid domain.");
        var table = ImmutableSortedDictionary.CreateBuilder<string, HostRequirement>(StringComparer.Ordinal);
        foreach (var c in claims)
        {
            if (c == null || !EntryRegistry.Qualified(c.Name) || !c.Name.StartsWith("host.", StringComparison.Ordinal) ||
                c.Inputs.IsDefault || c.Inputs is not ["int"] || c.Output != "int" ||
                c.Effect is not (Effect.Read or Effect.Ordered) ||
                (c.Effect == Effect.Read ? c.Resource != null || !c.Groups.IsDefault : string.IsNullOrWhiteSpace(c.Resource)) ||
                !c.Groups.IsDefault && (c.Groups.Length is 0 or > 16 || c.Groups.Any(string.IsNullOrWhiteSpace) ||
                    c.Groups.Distinct(StringComparer.Ordinal).Count() != c.Groups.Length) || table.ContainsKey(c.Name))
                throw new InvalidDataException("Invalid domain member.");
            table.Add(c.Name, c);
        }
        members = table.ToImmutable();
        var canon = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, name,
            members = members.Values.Select(c => new
            {
                c.Name, c.Inputs, c.Output, effect = c.Effect.ToString(), c.Resource,
                groups = c.Groups.IsDefault ? null : c.Groups.Order(StringComparer.Ordinal).ToArray()
            })
        });
        Id = new(name, Convert.ToHexString(SHA256.HashData(canon)));
    }

    public ImmutableArray<string> Expand(Reference expected)
    {
        if (expected != Id) throw new InvalidDataException("Stale domain reference.");
        return [.. members.Keys];
    }

    public void Check(Reference expected, EntryPackage package, string entry)
    {
        _ = Expand(expected);
        foreach (var c in package.Analyze(entry).Requirements)
            if (!members.TryGetValue(c.Name, out var member) || c.Output != member.Output ||
                !c.Inputs.SequenceEqual(member.Inputs) || c.Effect != member.Effect ||
                c.Resource != member.Resource || c.Groups.IsDefault != member.Groups.IsDefault ||
                !c.Groups.IsDefault && !c.Groups.Order(StringComparer.Ordinal).SequenceEqual(member.Groups.Order(StringComparer.Ordinal)))
                throw new InvalidDataException($"Outside the domain: {c.Name}.");
    }
}
