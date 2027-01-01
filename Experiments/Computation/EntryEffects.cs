// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Monad.Computation;

/// <summary>One retained host declaration. Signed guard IDs belong to Body.
/// Possible describes conservative demand from this export across all paths.</summary>
public sealed record EntryEffectSite(string Body, int Slot, ImmutableArray<int> Guards, bool Possible);

/// <summary>Every site requires the same checked signature, including dormant sites.</summary>
public sealed record EntryEffectOperation(HostRequirement Requirement, ImmutableArray<EntryEffectSite> Sites)
{
    public bool Possible => Sites.Any(site => site.Possible);
}

/// <summary>Read-only concrete contract and separately pinned implementation evidence.
/// This analysis neither links providers nor authorizes execution.</summary>
public sealed class EntryEffects
{
    public string Export { get; }
    public ImmutableArray<string> Inputs { get; }
    public string Output { get; }
    public ImmutableArray<EntryEffectOperation> Operations { get; }
    public string ContractSha256 { get; }
    public string PackageSha256 { get; }

    private readonly byte[] contract;

    private EntryEffects(EntrySummary root, ImmutableArray<EntryEffectOperation> operations, string packageSha256)
    {
        Export = root.Name;
        Inputs = root.Inputs;
        Output = root.Output;
        Operations = operations;
        PackageSha256 = packageSha256;
        contract = CanonicalContract();
        ContractSha256 = Convert.ToHexString(SHA256.HashData(contract));
    }

    /// <summary>Infer from the package's own verified summary. A supplied ceiling
    /// must cover every operation, even pure hosts or unreachable declarations.</summary>
    public static EntryEffects Infer(EntryPackage package, string export,
        ImmutableArray<HostRequirement>? ceiling = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        var result = Infer(package.Analyze(export), Digest(package));
        if (ceiling is { } allowed) result.CheckCeiling(allowed);
        return result;
    }

    // Compute the evidence pin once per link. All summaries and the digest
    // must come from the same package, never from a previous review.
    internal static IEnumerable<EntryEffects> InferMany(EntryPackage package, ImmutableArray<string> exports)
    {
        string digest = Digest(package);
        foreach (string export in exports)
            yield return Infer(package.Analyze(export), digest);
    }

    private static string Digest(EntryPackage package) => Convert.ToHexString(SHA256.HashData(package.Write()));

    private static EntryEffects Infer(EntrySummary root, string digest)
    {
        var definitions = root.Dependencies.Append(root).ToDictionary(d => d.Name, StringComparer.Ordinal);
        var possible = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<EntrySummary>();
        pending.Push(root);
        while (pending.TryPop(out var body))
        {
            if (!possible.Add(body.Name)) continue;
            foreach (int slot in body.Slots)
            {
                string op = body.Plan.Steps[slot - 1].Activity.Name;
                string? child = EntryRegistry.DefinitionTarget(op);
                if (child != null) pending.Push(definitions[child]);
            }
        }

        // Dependencies is already transitive. Scan each definition once,
        // without expanding call paths or counting a loop's summary as a host.
        var claims = root.Requirements.ToDictionary(r => r.Name,
            r => (Requirement: r, Sites: ImmutableArray.CreateBuilder<EntryEffectSite>()), StringComparer.Ordinal);
        foreach (var body in definitions.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            bool active = possible.Contains(body.Name);
            foreach (var step in body.Plan.Steps)
            {
                var a = step.Activity;
                if (!a.Name.StartsWith("host.", StringComparison.Ordinal)) continue;
                if (!claims.TryGetValue(a.Name, out var claim) || !claim.Requirement.Matches(new(a.Name,
                    [.. a.Inputs.Select(i => body.Plan.Steps[i - 1].Activity.Type)], a.Type, a.Effect, a.Resource, a.Groups)))
                    throw new InvalidDataException($"Unmatched host '{a.Name}' at {body.Name} slot {a.Id}.");
                claim.Sites.Add(new(body.Name, a.Id, a.Guards, active && body.Slots.BinarySearch(a.Id) >= 0));
            }
        }
        var operations = ImmutableArray.CreateBuilder<EntryEffectOperation>(claims.Count);
        foreach (var (requirement, sites) in claims.Values.OrderBy(c => c.Requirement.Name, StringComparer.Ordinal))
        {
            if (sites.Count == 0) throw new InvalidDataException($"Missing site for '{requirement.Name}'.");
            var normalized = requirement.Groups.IsDefault ? requirement :
                requirement with { Groups = [.. requirement.Groups.Order(StringComparer.Ordinal)] };
            operations.Add(new(normalized, sites.ToImmutable()));
        }
        return new EntryEffects(root, operations.MoveToImmutable(), digest);
    }

    /// <summary>Additional allowances neither create obligations nor grant access.
    /// Group order is immaterial. Argument order, mode and receiver are exact.</summary>
    public void CheckCeiling(ImmutableArray<HostRequirement> allowed) =>
        CheckCoverage(ValidateCeiling(allowed));

    internal static IReadOnlyDictionary<string, HostRequirement> ValidateCeiling(ImmutableArray<HostRequirement> allowed)
    {
        if (allowed.IsDefault)
            throw new InvalidDataException("Expected a list of allowed host operations.");
        var table = new Dictionary<string, HostRequirement>(StringComparer.Ordinal);
        var grouped = new Dictionary<string, bool>(StringComparer.Ordinal);
        var utf8 = new UTF8Encoding(false, true);
        foreach (var op in allowed)
        {
            if (op == null || !EntryRegistry.Qualified(op.Name) || !op.Name.StartsWith("host.", StringComparison.Ordinal) ||
                !table.TryAdd(op.Name, op) || op.Inputs.IsDefault ||
                !op.Inputs.All(EntryRegistry.ValueType) || !EntryRegistry.ValueType(op.Output) || !Enum.IsDefined(op.Effect))
                throw new InvalidDataException("Invalid or duplicate ceiling operation.");
            if (op.Effect != Effect.Ordered)
            {
                if (op.Resource != null || !op.Groups.IsDefault)
                    throw new InvalidDataException($"Unexpected receiver for '{op.Name}'.");
                continue;
            }
            bool shared = !op.Groups.IsDefault;
            if (string.IsNullOrWhiteSpace(op.Resource) ||
                grouped.TryGetValue(op.Resource, out bool prior) && prior != shared ||
                shared && (!Identifier(op.Resource) || op.Groups.Length is < 1 or > 16 ||
                    !op.Groups.All(Identifier) || op.Groups.Distinct(StringComparer.Ordinal).Count() != op.Groups.Length))
                throw new InvalidDataException($"Invalid ordered receiver for '{op.Name}'.");
            try { _ = utf8.GetByteCount(op.Resource); }
            catch (EncoderFallbackException e) { throw new InvalidDataException($"Invalid receiver for '{op.Name}'.", e); }
            grouped[op.Resource] = shared;
        }
        return table;

        static bool Identifier(string s) => ScalarComposition.Qualified(s) && !s.Contains('.');
    }

    internal void CheckCoverage(IReadOnlyDictionary<string, HostRequirement> table)
    {
        foreach (var op in Operations)
        {
            var required = op.Requirement;
            if (!table.TryGetValue(required.Name, out var member) || !required.Matches(member))
                throw new InvalidDataException($"Outside ceiling for '{Export}': '{required.Name}' at " +
                    $"{op.Sites[0].Body} slot {op.Sites[0].Slot}.");
        }
    }

    /// <summary>Canonical UTF-8 without a BOM or trailing newline. Evidence,
    /// package identity and any supplied ceiling stay outside these bytes.</summary>
    public byte[] Write() => (byte[])contract.Clone();

    private byte[] CanonicalContract() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = "give.effects.v1",
        export = Export,
        inputs = Inputs,
        output = Output,
        operations = Operations.Select(operation =>
        {
            var r = operation.Requirement;
            return new
            {
                name = r.Name, inputs = r.Inputs, output = r.Output,
                effect = r.Effect switch
                {
                    Effect.Pure => "pure", Effect.Read => "read", Effect.Ordered => "ordered",
                    _ => throw new InvalidDataException("Unknown host effect.")
                },
                resource = r.Resource,
                groups = r.Groups.IsDefault ? null : r.Groups.ToArray(),
                possible = operation.Possible
            };
        })
    });
}
